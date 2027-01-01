using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>There are as many added modules as there may be. Nothing was written.</summary>
public sealed class TooManyModulesException() : Exception($"There are {AddedModuleStore.Most} added modules already.");

/// <summary>Whoever asked is no active administrator at the moment the key is written. Nothing was written.</summary>
public sealed class NotAnAdministratorException() : Exception("Only an active administrator makes a module's key.");

/// <summary>
/// The modules people added, in <c>added_modules</c>, each with its key. The key says only which module asks: what the module may do is its
/// record's, so a new key changes nothing else. Nothing is cached: a key that ended is refused at the next request. What no longer reads in a
/// row is as if it were not there and opens nothing; the rest of that module, and every other one, goes on.
/// </summary>
public sealed class AddedModuleStore(ControlDatabase database, TimeProvider time, IAuditLog audit, ILogger? logger = null, Func<long>? numbers = null)
{
    /// <summary>The most modules there may be, counting those whose removal is not done, but not what remains of removed ones.</summary>
    public const int Most = 20;

    internal Func<long>? Numbers => numbers;

    private const string DeveloperModeKey = "developer_mode";
    private const string SwitchedOn = "on";
    private const string SwitchedOff = "off";

    private const string Columns = """
        number, manifest, asked, revision, refused_revision, old_kinds, rights, cameras, allowed, switched_on, ordinal, key_maker_id, key_maker_name, key_made_ms,
        key_first_used_ms, key_ended, created_ms, created_by_name, last_seen_ms, counted_day, counted_events, stage
        """;

    private const string DayForm = "yyyy-MM-dd";

    /// <summary>A last use is written again only after this long: a module that asks all the time would otherwise write to the disk each time.</summary>
    private static readonly TimeSpan StampInterval = TimeSpan.FromMinutes(1);

    /// <summary>The columns already told of in the log, so that a row that no longer reads is told once and not at each request.</summary>
    private readonly ConcurrentDictionary<(long Number, string Column), bool> _toldUnreadable = new();

    /// <summary>
    /// Raised after a change of a module, of a key or of developer mode is committed; on the server after a change of the cameras too, as one
    /// may have left a module's list. The use of a key is no change, though it is stored.
    /// </summary>
    public event Action? Changed;

    /// <summary>False until an administrator switches it on, and when what is stored is neither.</summary>
    public bool DeveloperMode
    {
        get
        {
            using SqliteConnection connection = database.Connect();
            return IsDeveloperMode(connection, null);
        }
    }

    /// <summary>
    /// Adds a module that may do nothing yet and reaches no camera, and answers it with its key: the one time the key is known outside the
    /// program it is given to.
    /// </summary>
    /// <exception cref="TooManyModulesException">There are <see cref="Most"/> already.</exception>
    /// <exception cref="NotAnAdministratorException"><paramref name="by"/> is no active administrator any more.</exception>
    public (AddedModule Module, string Key) Add(UserRecord by)
    {
        ArgumentNullException.ThrowIfNull(by);
        string key = TokenKey.New();
        DateTimeOffset now = time.GetUtcNow();
        AddedModule module = database.Write((connection, transaction) =>
        {
            RequireAdmin(connection, transaction, by);
            using (SqliteCommand count = Command(connection, transaction, "SELECT COUNT(*) FROM added_modules WHERE stage <> 'remains';"))
            {
                if ((long)count.ExecuteScalar()! >= Most)
                {
                    throw new TooManyModulesException();
                }
            }

            using SqliteCommand insert = Command(
                connection,
                transaction,
                """
                INSERT INTO added_modules (cameras, key_hash, key_maker_id, key_maker_name, key_made_ms, created_ms, created_by_name)
                VALUES ('[]', $hash, $by, $byName, $now, $now, $byName) RETURNING number;
                """,
                ("$hash", ModuleKeys.Stored(TokenKey.Hash(key))),
                ("$by", by.Id),
                ("$byName", by.Name),
                ("$now", now.ToUnixTimeMilliseconds()));
            return Find(connection, transaction, (long)insert.ExecuteScalar()!, now)!;
        });
        Record(by, module, $"{by.Name} added {Named(module)}.");
        Tell();
        return (module, key);
    }

    /// <summary>
    /// Gives a module a new key and answers it, once. The former one, ended or not, is let in no more from the same write on. All else of the
    /// module stays.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such module, or it is being removed.</exception>
    /// <exception cref="NotAnAdministratorException"><paramref name="by"/> is no active administrator any more.</exception>
    public string NewKey(long number, UserRecord by)
    {
        ArgumentNullException.ThrowIfNull(by);
        string key = TokenKey.New();
        DateTimeOffset now = time.GetUtcNow();
        AddedModule module = database.Write((connection, transaction) =>
        {
            RequireAdmin(connection, transaction, by);
            using SqliteCommand update = Command(
                connection,
                transaction,
                """
                UPDATE added_modules
                SET key_hash = $hash, key_maker_id = $by, key_maker_name = $byName, key_made_ms = $now, key_first_used_ms = NULL, key_ended = NULL
                WHERE number = $number AND stage = 'live';
                """,
                ("$hash", ModuleKeys.Stored(TokenKey.Hash(key))),
                ("$by", by.Id),
                ("$byName", by.Name),
                ("$now", now.ToUnixTimeMilliseconds()),
                ("$number", number));
            return update.ExecuteNonQuery() == 1 ? Find(connection, transaction, number, now)! : throw new KeyNotFoundException("There is no such module.");
        });
        Record(by, module, $"{by.Name} made a new key for {Named(module)}.");
        Tell();
        return key;
    }

    /// <summary>
    /// The module whose key this is; null when the key is no module's or has ended. Nothing is noted of it (<see cref="Use"/>): whether its maker
    /// is disabled is the caller's to ask, as with an access token, and a key that is refused for that has not been used.
    /// </summary>
    public AddedModule? FindByKey(string key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!TokenKey.LooksRight(key))
        {
            return null;
        }

        byte[] hash = TokenKey.Hash(key);
        string stored = ModuleKeys.Stored(hash);
        AddedModule? found;
        using (SqliteConnection connection = database.Connect())
        {
            // Asked by the hash again, as another key may take its place between the two.
            found = ModuleKeys.NumberOf(connection, hash) is { } number ? Find(connection, null, number, now, stored) : null;
        }

        if (found is null)
        {
            return null;
        }

        if (found.Key.EndedWhy is { } why)
        {
            if (why == ModuleKeys.Unused && WriteToKey(found.Number, stored, "key_ended = 'unused'", "key_first_used_ms IS NULL", now) is not null)
            {
                KeysEnded([found.Number], ModuleKeys.Unused);
            }

            return null;
        }

        return found;
    }

    /// <summary>
    /// Notes a use of the key <paramref name="found"/> was found by (<see cref="FindByKey"/>), to the minute, and answers the module as it is then.
    /// Null when the key ended or another took its place in between: it is let in no more.
    /// </summary>
    public AddedModule? Use(AddedModule found, string key, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(key);
        string stored = ModuleKeys.Stored(TokenKey.Hash(key));

        // A last use in the future is a clock set back since: it is written over, or none would be until the clock caught up.
        bool isStampDue = found.Key.FirstUsed is null || found.LastSeen is not { } last || last > now || now - last >= StampInterval;
        if (!isStampDue)
        {
            using SqliteConnection connection = database.Connect();
            return Find(connection, null, found.Number, now, stored) is { Key.EndedWhy: null } still ? still : null;
        }

        return WriteToKey(found.Number, stored, "key_first_used_ms = IFNULL(key_first_used_ms, $now), last_seen_ms = $now", "1", now);
    }

    /// <summary>Writes to the module while it has that key and the key has not ended: the module as it is in that write, or null when nothing was written.</summary>
    private AddedModule? WriteToKey(long number, string storedHash, string what, string when, DateTimeOffset now) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = Command(
            connection,
            transaction,
            $"UPDATE added_modules SET {what} WHERE number = $number AND key_hash = $hash AND key_ended IS NULL AND {when};",
            ("$number", number),
            ("$hash", storedHash));
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery() == 1 ? Find(connection, transaction, number, now) : null;
    });

    /// <summary>Every module, the first added first, those being removed and what remains of removed ones too.</summary>
    public IReadOnlyList<AddedModule> List()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = Command(connection, null, $"SELECT {Columns} FROM added_modules ORDER BY number;");
        return ReadAll(command, time.GetUtcNow());
    }

    /// <summary>
    /// Changes a module in one write and answers it as it is then; null when there is no such module. <paramref name="change"/> is given the
    /// module as it is in that write. Only what it made different is written, so what no longer reads is not lost by a change of something else, but for rights that are none.
    /// A module that is no longer live has no key. <paramref name="with"/> writes what goes with the change, in the same transaction.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The number, the key's facts or who added it and when were changed; the rights are not closed or a camera id is not canonical; or a manifest
    /// is none the reader takes. Nothing was written.
    /// </exception>
    public AddedModule? Change(long number, Func<AddedModule, AddedModule> change, Action<SqliteConnection, SqliteTransaction, AddedModule>? with = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        DateTimeOffset now = time.GetUtcNow();
        (AddedModule? module, bool written) = database.Write<(AddedModule?, bool)>((connection, transaction) =>
        {
            if (Find(connection, transaction, number, now) is not { } before)
            {
                return (null, false);
            }

            AddedModule after = change(before);
            using SqliteCommand rights = Command(connection, transaction, "SELECT rights FROM added_modules WHERE number = $number;", ("$number", number));
            List<(string Column, object? Value)> changes = Differences(before, after, (TokenRights)(long)rights.ExecuteScalar()!);
            if (changes.Count > 0)
            {
                string sets = string.Join(", ", changes.Select(each => $"{each.Column} = ${each.Column}"));
                using SqliteCommand command = Command(connection, transaction, $"UPDATE added_modules SET {sets} WHERE number = $number;", ("$number", number));
                foreach ((string column, object? value) in changes)
                {
                    command.Parameters.AddWithValue($"${column}", value ?? DBNull.Value);
                }

                command.ExecuteNonQuery();
                after = Find(connection, transaction, number, now)!;
            }

            with?.Invoke(connection, transaction, after);
            return (after, changes.Count > 0 || with is not null);
        });
        if (written)
        {
            Tell();
        }

        return module;
    }

    public void SetDeveloperMode(bool on)
    {
        bool written = database.Write((connection, transaction) =>
        {
            if (IsDeveloperMode(connection, transaction) == on)
            {
                return false;
            }

            using SqliteCommand command = Command(
                connection,
                transaction,
                "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;",
                ("$key", DeveloperModeKey),
                ("$value", on ? SwitchedOn : SwitchedOff));
            command.ExecuteNonQuery();
            return true;
        });
        if (written)
        {
            Tell();
        }
    }

    /// <summary>
    /// Ends for good every key the user <paramref name="userId"/> made, in the caller's transaction (the account store's, as it deletes the user or
    /// takes their admin rights away, so the two are one change), and answers the numbers of the modules, which stay as they are. The caller tells
    /// of it after the commit (<see cref="AccountStore.ModuleKeysEnded"/>).
    /// </summary>
    internal static IReadOnlyList<long> EndKeysOf(SqliteConnection connection, SqliteTransaction transaction, string userId, string why)
    {
        using SqliteCommand command = Command(
            connection,
            transaction,
            "UPDATE added_modules SET key_ended = $why WHERE key_maker_id = $user AND key_hash IS NOT NULL AND key_ended IS NULL RETURNING number;",
            ("$why", why),
            ("$user", userId));
        using SqliteDataReader reader = command.ExecuteReader();
        var numbers = new List<long>();
        while (reader.Read())
        {
            numbers.Add(reader.GetInt64(0));
        }

        return numbers;
    }

    /// <summary>Takes a camera's id out of every module's list, in the caller's transaction (<see cref="CameraLists.Forget"/>).</summary>
    internal static void ForgetCamera(SqliteConnection connection, SqliteTransaction transaction, string cameraId) =>
        CameraLists.Forget(connection, transaction, "added_modules", "number", cameraId);

    /// <summary>Tells of keys that ended, once that is committed: for the account store, which ends them in its own transaction.</summary>
    internal void KeysEnded(IReadOnlyList<long> numbers, string why)
    {
        string because = why switch
        {
            ModuleKeys.MakerDeleted => "the administrator who made it was deleted",
            ModuleKeys.MakerDemoted => "the person who made it is no longer an administrator",
            _ => "no one used it within 24 hours",
        };
        try
        {
            foreach (AddedModule module in List().Where(module => numbers.Contains(module.Number)))
            {
                Record(null, module, $"The key of {Named(module)} ended: {because}.");
            }
        }
#pragma warning disable CA1031 // The keys have ended, and whoever holds a stream of theirs open has to hear it, log or no log.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (logger is not null)
            {
                ControlLog.ModuleKeyEndNotLogged(logger, error.GetType().Name);
            }
        }

        Tell();
    }

    /// <summary>
    /// Calls every listener, one that fails or not: the change is committed by then, and a new key is known nowhere else, so a failure that got
    /// out would lose it for good.
    /// </summary>
    internal void Tell()
    {
        foreach (Action listener in Delegate.EnumerateInvocationList(Changed))
        {
            try
            {
                listener();
            }
#pragma warning disable CA1031 // What was changed is changed: a listener's failure is its own, and is logged.
            catch (Exception error)
#pragma warning restore CA1031
            {
                if (logger is not null)
                {
                    ControlLog.ModuleListenerFailed(logger, error.GetType().Name);
                }
            }
        }
    }

    /// <summary>
    /// The one place that writes what happens to modules and their keys to the audit log. No one's name is put to what Bullseye did by itself. The
    /// key is never passed here.
    /// </summary>
    private void Record(UserRecord? by, AddedModule module, string description) =>
        audit.Write(new AuditEntry(AuditActions.SettingsChanged, "done", by is null ? "system" : "user", by?.Id, by?.Name, null, module.Source, description, null));

    private static string Named(AddedModule module) =>
        module.Manifest is null ? string.Create(CultureInfo.InvariantCulture, $"module {module.Number}") : $"the module {module.NameIn(null)}";

    private static void RequireAdmin(SqliteConnection connection, SqliteTransaction transaction, UserRecord by)
    {
        // Seen in the write: a request may be under way while its administrator is demoted, disabled or deleted, and the key would outlive their rights.
        if (!AccountStore.IsActiveAdmin(connection, transaction, by.Id))
        {
            throw new NotAnAdministratorException();
        }
    }

    private static bool IsDeveloperMode(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = Command(connection, transaction, "SELECT value FROM meta WHERE key = $key;", ("$key", DeveloperModeKey));
        return command.ExecuteScalar() is SwitchedOn;
    }

    /// <summary>The columns in which <paramref name="after"/> is not <paramref name="before"/>, with what to write in each.</summary>
    /// <param name="storedRights">
    /// The number that is stored: it may hold a right this version does not know, which <paramref name="before"/> shows as none. It is written over
    /// by any change, or the right would come back with the next version, against what the person saw and chose.
    /// </param>
    private static List<(string Column, object? Value)> Differences(AddedModule before, AddedModule after, TokenRights storedRights)
    {
        if ((before.Number, before.Key, before.CreatedAt, before.CreatedByName) != (after.Number, after.Key, after.CreatedAt, after.CreatedByName))
        {
            throw new ArgumentException("A module's number, its key and who added it are not changed this way.", nameof(after));
        }

        var changes = new List<(string, object?)>();
        void Compare<T>(string column, T was, T becomes, Func<T, object?> stored)
        {
            if (!EqualityComparer<T>.Default.Equals(was, becomes))
            {
                changes.Add((column, stored(becomes)));
            }
        }

        Compare("manifest", before.Manifest, after.Manifest, TextOf);
        Compare("asked", before.Asked, after.Asked, TextOf);
        Compare("revision", before.Revision, after.Revision, each => each);
        Compare("refused_revision", before.RefusedRevision, after.RefusedRevision, each => each);
        Compare("old_kinds", before.OldKinds, after.OldKinds, each => JsonSerializer.Serialize(each.ToDictionary(kind => kind.Key, kind => kind.Value.ByLanguage)));
        Compare("rights", storedRights, after.Rights, each =>
            ModuleRightRules.IsClosed(each) ? (int)each : throw new ArgumentException("Each right comes with the one it needs.", nameof(after)));
        Compare("cameras", before.Cameras, after.Cameras, each =>
            each is null ? null : each.All(CameraIds.IsCanonical) ? CameraLists.Write(each) : throw new ArgumentException("A camera id is not canonical.", nameof(after)));
        Compare("allowed", before.Allowed, after.Allowed, each => each);
        Compare("switched_on", before.On, after.On, each => each);
        Compare("ordinal", before.Ordinal, after.Ordinal, each => each);
        Compare("last_seen_ms", before.LastSeen, after.LastSeen, each => each?.ToUnixTimeMilliseconds());
        Compare("counted_day", before.CountedDay, after.CountedDay, each => each?.ToString(DayForm, CultureInfo.InvariantCulture));
        Compare("counted_events", before.CountedEvents, after.CountedEvents, each => each);
        if (before.Stage != after.Stage)
        {
            changes.Add(("stage", StageText(after.Stage)));
            if (after.Stage != ModuleStage.Live)
            {
                changes.Add(("key_hash", null));
            }
        }

        return changes;
    }

    /// <summary>A manifest as it is stored. One that could not be read back is refused here, where it is known who made it.</summary>
    private static string? TextOf(PackageManifest? manifest)
    {
        if (manifest is null)
        {
            return null;
        }

        string text = PackageManifestWriter.Write(manifest);
        return manifest.Equals(PackageManifestReader.ReadWritten(text)) ? text : throw new ArgumentException("This manifest would not be read back.", nameof(manifest));
    }

    private static string StageText(ModuleStage stage) => stage switch
    {
        ModuleStage.Live => "live",
        ModuleStage.Removing => "removing",
        ModuleStage.Remains => "remains",
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    /// <summary>The module of that number, and with <paramref name="hash"/> only while its key has that hash.</summary>
    private AddedModule? Find(SqliteConnection connection, SqliteTransaction? transaction, long number, DateTimeOffset now, string? hash = null)
    {
        using SqliteCommand command = Command(
            connection,
            transaction,
            $"SELECT {Columns} FROM added_modules WHERE number = $number AND ($hash IS NULL OR key_hash = $hash);",
            ("$number", number),
            ("$hash", (object?)hash ?? DBNull.Value));
        return ReadAll(command, now).FirstOrDefault();
    }

    private List<AddedModule> ReadAll(SqliteCommand command, DateTimeOffset now)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        var modules = new List<AddedModule>();
        while (reader.Read())
        {
            modules.Add(Read(reader, now));
        }

        return modules;
    }

    private AddedModule Read(SqliteDataReader reader, DateTimeOffset now)
    {
        long number = reader.GetInt64(0);
        ModuleStage stage = reader.GetString(21) switch
        {
            "live" => ModuleStage.Live,
            "removing" => ModuleStage.Removing,
            _ => ModuleStage.Remains,
        };
        DateTimeOffset madeAt = At(reader.GetInt64(13));
        DateTimeOffset? firstUsed = reader.IsDBNull(14) ? null : At(reader.GetInt64(14));
        string? ended = reader.IsDBNull(15) ? null : reader.GetString(15);
        if (ended is null && stage == ModuleStage.Live && ModuleKeys.IsAstray(madeAt, firstUsed, now))
        {
            ended = ModuleKeys.Unused;
        }

        return new AddedModule(
            number,
            Stored(1, PackageManifestReader.ReadWritten),
            Stored(2, PackageManifestReader.ReadWritten),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetInt32(4),
            Stored(5, ReadKinds) ?? new Dictionary<string, ModuleWords>(),
            (TokenRights)reader.GetInt32(6) is var rights && ModuleRightRules.IsClosed(rights) ? rights : Unreadable(6, TokenRights.None),
            reader.IsDBNull(7) ? null : Stored(7, text => CameraLists.TryRead(text, out string[] cameras) ? cameras : null) ?? [],
            reader.GetBoolean(8),
            reader.GetBoolean(9),
            reader.IsDBNull(10) ? null : reader.GetInt32(10),
            new ModuleKeyFacts(reader.GetString(11), reader.GetString(12), madeAt, firstUsed, ended),
            At(reader.GetInt64(16)),
            reader.GetString(17),
            reader.IsDBNull(18) ? null : At(reader.GetInt64(18)),
            reader.IsDBNull(19) ? null
                : DateOnly.TryParseExact(reader.GetString(19), DayForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day
                : Unreadable<DateOnly?>(19, null),
            reader.GetInt32(20),
            stage);

        // What a column of text holds; nothing for one that no longer reads.
        T? Stored<T>(int column, Func<string, T?> read)
            where T : class
        {
            if (reader.IsDBNull(column))
            {
                return null;
            }

            return read(reader.GetString(column)) ?? Unreadable<T?>(column, null);
        }

        // Told once, and then what the module goes on with.
        T Unreadable<T>(int column, T instead)
        {
            if (logger is not null && _toldUnreadable.TryAdd((number, reader.GetName(column)), true))
            {
                ControlLog.AddedModuleUnreadable(logger, number, reader.GetName(column));
            }

            return instead;
        }
    }

    /// <summary>The words of the kinds a module no longer sends; null for what is not that. Words without English would fail whoever shows them.</summary>
    private static IReadOnlyDictionary<string, ModuleWords>? ReadKinds(string text)
    {
        try
        {
            Dictionary<string, Dictionary<string, string?>?>? kinds = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string?>?>>(text);
            return kinds is null || !kinds.Values.All(words => words is not null && words.ContainsKey("en") && !words.ContainsValue(null))
                ? null
                : kinds.ToDictionary(kind => kind.Key, kind => new ModuleWords(kind.Value!.ToDictionary(each => each.Key, each => each.Value!)));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A moment as it is stored; one that no calendar holds is the nearest that it does, so that a damaged row stops nothing.</summary>
    private static DateTimeOffset At(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(unixMs, DateTimeOffset.MinValue.ToUnixTimeMilliseconds(), DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()));

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params ReadOnlySpan<(string Name, object Value)> parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
