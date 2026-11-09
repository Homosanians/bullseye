using System.Security.Cryptography;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A named list of identities: "Banned plates", "Family cars". <see cref="Cooldown"/> is the list's own wait
/// between two pushes about one identity on one camera; null follows <c>notifications.break_time</c>. <see cref="RuleId"/> is the
/// filter born with the list (Q1, 1f Task 14), deleted with it; null for a list made before Task 14.
/// </summary>
public sealed record IdentityList(string Id, string Module, string Name, string? RuleId, TimeSpan? Cooldown, DateTimeOffset Created);

/// <summary>One identity on a list.</summary>
public sealed record ListMember(string ListId, string IdentityId, string Module, DateTimeOffset Added, string AddedBy);

/// <summary>
/// The lists and their members: <c>lists</c> and <c>list_members</c> in <c>control.sqlite</c> (1f Task 10). One schema for every
/// module (Q2); every row carries its module, and a list holds only identities of its own module. A list's name is unique within its
/// module. Deleting a list deletes its members and cooldowns (ON DELETE CASCADE); the identities stay.
/// </summary>
public sealed class ListStore(ControlDatabase database, TimeProvider time)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string ListColumns = "id, module, name, rule_id, cooldown_s, created_ms";
    private const string MemberColumns = "list_id, identity_id, module, added_ms, added_by";

    /// <summary>
    /// Makes a list. Null when the module already has a list of that name. <paramref name="born"/>, when given, makes the list's filter in the
    /// same transaction (1f Q1) and returns its id, kept as the list's <see cref="IdentityList.RuleId"/>.
    /// </summary>
    public IdentityList? Create(string module, string name, TimeSpan? cooldown = null, Func<SqliteConnection, SqliteTransaction, IdentityList, string>? born = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ThrowIfNegative(cooldown);
        DateTimeOffset now = time.GetUtcNow();
        var list = new IdentityList(GlobalIds.New(now, Random), module, name, null, cooldown, now);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO lists ({ListColumns}) VALUES ($id, $module, $name, NULL, $cooldown, $at) ON CONFLICT (module, name) DO NOTHING;";
            command.Parameters.AddWithValue("$id", list.Id);
            command.Parameters.AddWithValue("$module", module);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$cooldown", Seconds(cooldown));
            command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
            if (command.ExecuteNonQuery() != 1)
            {
                return null;
            }

            if (born is null)
            {
                return list;
            }

            string ruleId = born(connection, transaction, list);
            using SqliteCommand rule = connection.CreateCommand();
            rule.Transaction = transaction;
            rule.CommandText = "UPDATE lists SET rule_id = $rule WHERE id = $id;";
            rule.Parameters.AddWithValue("$rule", ruleId);
            rule.Parameters.AddWithValue("$id", list.Id);
            rule.ExecuteNonQuery();
            return list with { RuleId = ruleId };
        });
    }

    public IdentityList? Get(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ListColumns} FROM lists WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return ReadLists(command).SingleOrDefault();
    }

    /// <summary>The module's lists by name.</summary>
    public IReadOnlyList<IdentityList> List(string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ListColumns} FROM lists WHERE module = $module ORDER BY name, id;";
        command.Parameters.AddWithValue("$module", module);
        return ReadLists(command);
    }

    /// <summary>
    /// Changes a list's name, cooldown and rule. False when there is no such list or the name is taken in its module. <paramref name="changed"/>,
    /// when given, runs in the same transaction after the change with the list as it was (1f Task 14: its filter's name follows it).
    /// </summary>
    public bool Update(string id, string name, TimeSpan? cooldown, string? ruleId, Action<SqliteConnection, SqliteTransaction, IdentityList>? changed = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ThrowIfNegative(cooldown);
        return database.Write((connection, transaction) =>
        {
            IdentityList? before = Get(connection, transaction, id);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE lists SET name = $name, cooldown_s = $cooldown, rule_id = $rule WHERE id = $id
                AND NOT EXISTS (SELECT 1 FROM lists other WHERE other.module = lists.module AND other.name = $name AND other.id <> $id);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$cooldown", Seconds(cooldown));
            command.Parameters.AddWithValue("$rule", (object?)ruleId ?? DBNull.Value);
            if (command.ExecuteNonQuery() != 1)
            {
                return false;
            }

            changed?.Invoke(connection, transaction, before!);
            return true;
        });
    }

    /// <summary>
    /// Deletes a list with its members and cooldowns; its identities stay. False when there was none. <paramref name="gone"/>, when given, runs
    /// in the same transaction with the list as it was (1f Task 14: its filter goes with it); a failure there keeps the list.
    /// </summary>
    public bool Delete(string id, Action<SqliteConnection, SqliteTransaction, IdentityList>? gone = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            IdentityList? before = Get(connection, transaction, id);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM lists WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() != 1)
            {
                return false;
            }

            gone?.Invoke(connection, transaction, before!);
            return true;
        });
    }

    private static IdentityList? Get(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ListColumns} FROM lists WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return ReadLists(command).SingleOrDefault();
    }

    /// <summary>
    /// Puts an identity on a list, both of <paramref name="module"/>. False when the list or the identity is missing or of another
    /// module; true when it is on the list after (already being there is fine).
    /// </summary>
    public bool AddMember(string module, string listId, string identityId, string addedBy)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(listId);
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(addedBy);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO list_members ({MemberColumns})
                SELECT lists.id, identities.id, lists.module, $at, $by FROM lists JOIN identities ON identities.module = lists.module
                WHERE lists.id = $list AND identities.id = $identity AND lists.module = $module
                ON CONFLICT (list_id, identity_id) DO NOTHING;
                SELECT count(*) FROM list_members WHERE list_id = $list AND identity_id = $identity AND module = $module;
                """;
            command.Parameters.AddWithValue("$list", listId);
            command.Parameters.AddWithValue("$identity", identityId);
            command.Parameters.AddWithValue("$module", module);
            command.Parameters.AddWithValue("$by", addedBy);
            command.Parameters.AddWithValue("$at", time.GetUtcNow().ToUnixTimeMilliseconds());
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
        });
    }

    /// <summary>Takes an identity off a list, with its cooldowns there. False when it was not on it.</summary>
    public bool RemoveMember(string listId, string identityId)
    {
        ArgumentNullException.ThrowIfNull(listId);
        ArgumentNullException.ThrowIfNull(identityId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM list_cooldowns WHERE list_id = $list AND identity_id = $identity;
                DELETE FROM list_members WHERE list_id = $list AND identity_id = $identity;
                SELECT changes();
                """;
            command.Parameters.AddWithValue("$list", listId);
            command.Parameters.AddWithValue("$identity", identityId);
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
        });
    }

    /// <summary>The members of a list, oldest first.</summary>
    public IReadOnlyList<ListMember> Members(string listId)
    {
        ArgumentNullException.ThrowIfNull(listId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {MemberColumns} FROM list_members WHERE list_id = $list ORDER BY added_ms, identity_id;";
        command.Parameters.AddWithValue("$list", listId);
        return ReadMembers(command);
    }

    /// <summary>The lists an identity is on, by name: the lists a read of it matches.</summary>
    public IReadOnlyList<IdentityList> ListsOf(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ListColumns} FROM lists WHERE id IN (SELECT list_id FROM list_members WHERE identity_id = $identity) ORDER BY name, id;";
        command.Parameters.AddWithValue("$identity", identityId);
        return ReadLists(command);
    }

    /// <summary>
    /// Every text an identity on one of the module's lists is known by, with its list (1f Task 14): what a read is matched against. By list,
    /// then by when the identity was put on it.
    /// </summary>
    public IReadOnlyList<ListEntry> Entries(string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.list_id, m.identity_id, i.value FROM list_members m
            JOIN identity_members i ON i.identity_id = m.identity_id AND i.module = m.module
            WHERE m.module = $module ORDER BY m.list_id, m.added_ms, m.identity_id, i.created_ms, i.id;
            """;
        command.Parameters.AddWithValue("$module", module);
        var entries = new List<ListEntry>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ListEntry(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return entries;
    }

    private static void ThrowIfNegative(TimeSpan? cooldown)
    {
        if (cooldown is { } value)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(cooldown));
        }
    }

    private static object Seconds(TimeSpan? cooldown) => cooldown is { } value ? (long)value.TotalSeconds : DBNull.Value;

    private static List<IdentityList> ReadLists(SqliteCommand command)
    {
        var rows = new List<IdentityList>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new IdentityList(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : TimeSpan.FromSeconds(reader.GetInt64(4)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5))));
        }

        return rows;
    }

    private static List<ListMember> ReadMembers(SqliteCommand command)
    {
        var rows = new List<ListMember>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ListMember(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                reader.GetString(4)));
        }

        return rows;
    }
}
