using System.Security.Cryptography;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A known someone or something: a known vehicle of the plates module, a person of the faces module.</summary>
public sealed record Identity(string Id, string Module, string Kind, string? Name, DateTimeOffset Created, string CreatedBy, DateTimeOffset Updated);

/// <summary>One thing an identity is known by: a plate text, a face. <see cref="SearchKey"/> is its folded form.</summary>
public sealed record IdentityMember(string Id, string IdentityId, string Module, string MemberKind, string Value, string? SearchKey, DateTimeOffset Created);

/// <summary>
/// The identities and their members: <c>identities</c> and <c>identity_members</c> in <c>control.sqlite</c>. One schema
/// for every module; every row carries its module, and a member takes its identity's. Identities are kept until deleted: the
/// events purge never touches them. Deleting an identity deletes its members and its list memberships (ON DELETE CASCADE).
/// </summary>
public sealed class IdentityStore(ControlDatabase database, TimeProvider time)
{
    /// <summary>The kinds of identity the data model knows.</summary>
    public static IReadOnlySet<string> Kinds { get; } = new HashSet<string>(StringComparer.Ordinal) { "person", "plate", "reid_cluster" };

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string IdentityColumns = "id, module, kind, name, created_ms, created_by, updated_ms";
    private const string MemberColumns = "id, identity_id, module, member_kind, value, search_key, created_ms";

    /// <summary>Makes an identity of <paramref name="kind"/>, one of <see cref="Kinds"/>.</summary>
    /// <exception cref="ArgumentException">The kind is not one of <see cref="Kinds"/>.</exception>
    public Identity Create(string module, string kind, string? name, string createdBy)
    {
        Identity identity = Unsaved(module, kind, name, createdBy);
        database.Write((connection, transaction) => Insert(connection, transaction, identity));
        return identity;
    }

    /// <summary>
    /// An identity of <paramref name="kind"/> made but not yet written, for a change that writes it with others in one transaction
    /// (<see cref="FaceSampleStore.Move"/>); <see cref="Create"/> otherwise.
    /// </summary>
    /// <exception cref="ArgumentException">The kind is not one of <see cref="Kinds"/>.</exception>
    internal Identity Unsaved(string module, string kind, string? name, string createdBy)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(createdBy);
        if (!Kinds.Contains(kind))
        {
            throw new ArgumentException($"An identity is a person, a plate or a reid_cluster, not {kind}.", nameof(kind));
        }

        DateTimeOffset now = time.GetUtcNow();
        return new Identity(GlobalIds.New(now, Random), module, kind, name, now, createdBy, now);
    }

    /// <summary>Writes an identity <see cref="Unsaved"/> made, inside the caller's transaction of <c>control.sqlite</c>.</summary>
    internal static int Insert(SqliteConnection connection, SqliteTransaction transaction, Identity identity)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT INTO identities ({IdentityColumns}) VALUES ($id, $module, $kind, $name, $at, $by, $at);";
        command.Parameters.AddWithValue("$id", identity.Id);
        command.Parameters.AddWithValue("$module", identity.Module);
        command.Parameters.AddWithValue("$kind", identity.Kind);
        command.Parameters.AddWithValue("$name", (object?)identity.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("$at", identity.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$by", identity.CreatedBy);
        return command.ExecuteNonQuery();
    }

    /// <summary>The most identities <see cref="Cached"/> remembers; past it the cache starts again empty. Above the audit's largest page.</summary>
    internal const int CacheSize = 10_000;

    private readonly Lock _caching = new();
    private readonly Dictionary<string, Identity?> _cache = new(StringComparer.Ordinal);
    private long _generation;
    private long _lookups;

    /// <summary>How many times the identities were read from the database by id. A test hook.</summary>
    internal long Lookups => Interlocked.Read(ref _lookups);

    public Identity? Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Interlocked.Increment(ref _lookups);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {IdentityColumns} FROM identities WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return ReadIdentities(command).SingleOrDefault();
    }

    /// <summary>
    /// The identities of <paramref name="ids"/>, null for one that is not there (deleted, or never was), for reading many at once (the
    /// audit's page, <see cref="Audit.AuditRenderer"/>). Read through a cache in memory keyed by id: the ids it does not hold are read in
    /// one query, and none when it holds them all. A rename or a delete here, the delete of a person's samples
    /// (<see cref="FaceSampleStore.DeleteIdentity"/>, through <see cref="Forget"/>) and a module's data delete (<see cref="ForgetAll"/>)
    /// take what they change out of it. An id is never used again, so one found missing stays missing.
    /// </summary>
    public IReadOnlyDictionary<string, Identity?> Cached(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var found = new Dictionary<string, Identity?>(StringComparer.Ordinal);
        var missing = new List<string>();
        long generation;
        lock (_caching)
        {
            generation = _generation;
            foreach (string id in ids)
            {
                if (found.ContainsKey(id))
                {
                    continue;
                }

                if (_cache.TryGetValue(id, out Identity? identity))
                {
                    found[id] = identity;
                }
                else if (!missing.Contains(id, StringComparer.Ordinal))
                {
                    missing.Add(id);
                }
            }
        }

        if (missing.Count == 0)
        {
            return found;
        }

        Interlocked.Increment(ref _lookups);
        Dictionary<string, Identity> read;
        using (SqliteConnection connection = database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // One parameter per id (a page holds at most a few hundred, far below SQLite's limit).
            command.CommandText = $"SELECT {IdentityColumns} FROM identities WHERE id IN ({string.Join(", ", missing.Select((_, n) => "$id" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)))});";
            for (int n = 0; n < missing.Count; n++)
            {
                command.Parameters.AddWithValue("$id" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), missing[n]);
            }

            read = ReadIdentities(command).ToDictionary(identity => identity.Id, StringComparer.Ordinal);
        }

        lock (_caching)
        {
            // A rename or delete while the query ran may have read past it: what was read is answered but not kept.
            bool keep = generation == _generation;
            if (keep && _cache.Count + missing.Count > CacheSize)
            {
                _cache.Clear();
            }

            foreach (string id in missing)
            {
                Identity? identity = read.GetValueOrDefault(id);
                found[id] = identity;
                if (keep)
                {
                    _cache[id] = identity;
                }
            }
        }

        return found;
    }

    /// <summary>Takes one identity out of <see cref="Cached"/>'s cache, after it changed in the database.</summary>
    public void Forget(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        lock (_caching)
        {
            _generation++;
            _cache.Remove(id);
        }
    }

    /// <summary>Empties <see cref="Cached"/>'s cache, after many identities changed at once (a module's data deleted).</summary>
    public void ForgetAll()
    {
        lock (_caching)
        {
            _generation++;
            _cache.Clear();
        }
    }

    /// <summary>Names (or unnames, with null) an identity. False when there is no such identity.</summary>
    public bool Rename(string id, string? name)
    {
        ArgumentNullException.ThrowIfNull(id);
        bool renamed = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE identities SET name = $name, updated_ms = $at WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
            command.Parameters.AddWithValue("$at", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 1;
        });
        Forget(id);
        return renamed;
    }

    /// <summary>
    /// Deletes an identity with its members and list memberships. False when there was none. A person with face samples is refused
    /// (a <see cref="SqliteException"/>): their crop files go with them only through <see cref="FaceSampleStore.DeleteIdentity"/>.
    /// </summary>
    public bool Delete(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        try
        {
            return database.Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM identities WHERE id = $id;";
                command.Parameters.AddWithValue("$id", id);
                return command.ExecuteNonQuery() == 1;
            });
        }
        finally
        {
            Forget(id);
        }
    }

    /// <summary>Adds a member to an identity of <paramref name="module"/>. Null when there is no such identity of that module.</summary>
    public IdentityMember? AddMember(string module, string identityId, string memberKind, string value, string? searchKey)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentException.ThrowIfNullOrEmpty(memberKind);
        ArgumentNullException.ThrowIfNull(value);
        DateTimeOffset now = time.GetUtcNow();
        string id = GlobalIds.New(now, Random);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO identity_members ({MemberColumns})
                SELECT $id, id, module, $kind, $value, $key, $at FROM identities WHERE id = $identity AND module = $module
                RETURNING {MemberColumns};
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$identity", identityId);
            command.Parameters.AddWithValue("$module", module);
            command.Parameters.AddWithValue("$kind", memberKind);
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$key", (object?)searchKey ?? DBNull.Value);
            command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
            return ReadMembers(command).SingleOrDefault();
        });
    }

    /// <summary>
    /// Gives every member with a stored search key the key <paramref name="keyOf"/> makes of its value now, where it differs: an entry
    /// saved before the folds changed (2026-11-15: Cyrillic І, Ј, Ѕ and Greek capitals fold to their Latin twins) is found and refused as a
    /// duplicate by the same key a new entry gets. One transaction; idempotent. How many were changed.
    /// </summary>
    public int Rekey(Func<string, string> keyOf)
    {
        ArgumentNullException.ThrowIfNull(keyOf);
        return database.Write((connection, transaction) =>
        {
            var changes = new List<(string Id, string Key)>();
            using (SqliteCommand select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT id, value, search_key FROM identity_members WHERE search_key IS NOT NULL;";
                using SqliteDataReader reader = select.ExecuteReader();
                while (reader.Read())
                {
                    string key = keyOf(reader.GetString(1));
                    if (!string.Equals(key, reader.GetString(2), StringComparison.Ordinal))
                    {
                        changes.Add((reader.GetString(0), key));
                    }
                }
            }

            foreach ((string id, string key) in changes)
            {
                using SqliteCommand update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE identity_members SET search_key = $key WHERE id = $id;";
                update.Parameters.AddWithValue("$key", key);
                update.Parameters.AddWithValue("$id", id);
                update.ExecuteNonQuery();
            }

            return changes.Count;
        });
    }

    /// <summary>Removes one member. False when there was none.</summary>
    public bool RemoveMember(string memberId)
    {
        ArgumentNullException.ThrowIfNull(memberId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM identity_members WHERE id = $id;";
            command.Parameters.AddWithValue("$id", memberId);
            return command.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>The members of an identity, oldest first.</summary>
    public IReadOnlyList<IdentityMember> Members(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {MemberColumns} FROM identity_members WHERE identity_id = $identity ORDER BY created_ms, id;";
        command.Parameters.AddWithValue("$identity", identityId);
        return ReadMembers(command);
    }

    /// <summary>Every member of the module's identities, oldest first: what its reads are matched against.</summary>
    public IReadOnlyList<IdentityMember> MembersOf(string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {MemberColumns} FROM identity_members WHERE module = $module ORDER BY created_ms, id;";
        command.Parameters.AddWithValue("$module", module);
        return ReadMembers(command);
    }

    /// <summary>
    /// The texts the module's identities are known by (its manifest's <c>identities.member</c>), oldest first: the one order a read is asked
    /// whose it is in (<see cref="Domain.Tier2.ListMatcher.Whose"/>), by the ingest and by the page of reads alike.
    /// </summary>
    public IReadOnlyList<(string IdentityId, string Text)> TextsOf(Domain.Modules.ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.Identities is not { } known
            ? []
            : [.. MembersOf(module.Id).Where(member => member.MemberKind == known.Member).Select(member => (member.IdentityId, member.Value))];
    }

    /// <summary>
    /// The module's identities with a member whose folded form is <paramref name="searchKey"/> ("Add to list" finds the known vehicle
    /// a read belongs to), oldest first.
    /// </summary>
    public IReadOnlyList<Identity> FindByKey(string module, string searchKey)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(searchKey);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {IdentityColumns} FROM identities
            WHERE id IN (SELECT identity_id FROM identity_members WHERE module = $module AND search_key = $key)
            ORDER BY created_ms, id;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$key", searchKey);
        return ReadIdentities(command);
    }

    /// <summary>The module's identities, of one kind when <paramref name="kind"/> is given, oldest first.</summary>
    public IReadOnlyList<Identity> List(string module, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {IdentityColumns} FROM identities WHERE module = $module AND ($kind IS NULL OR kind = $kind) ORDER BY created_ms, id;";
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", (object?)kind ?? DBNull.Value);
        return ReadIdentities(command);
    }

    private static List<Identity> ReadIdentities(SqliteCommand command)
    {
        var rows = new List<Identity>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new Identity(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetString(5),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))));
        }

        return rows;
    }

    private static List<IdentityMember> ReadMembers(SqliteCommand command)
    {
        var rows = new List<IdentityMember>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new IdentityMember(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))));
        }

        return rows;
    }
}
