using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The control plane's database: one SQLite file in write-ahead-log mode. It is the source of
/// truth for cameras, settings, users and sessions; the media core never opens it.
/// <para>
/// The schema has a version. Opening a database of an older version first copies it, whole, to
/// <c>control.sqlite.v&lt;old&gt;.bak</c> and then runs the migrations after it in one transaction:
/// all of them happen or none. A database of a newer version is refused before anything is
/// written to it: an older release must not guess. So is a file that is not a database; the
/// control database is never set aside and made anew, because nothing else holds what is in it.
/// </para>
/// <para>
/// Power cuts. The log makes a commit all-or-nothing. Every connection also runs at
/// <c>synchronous = FULL</c>, so a commit has reached the disk when it returns. With the cheaper
/// <c>NORMAL</c> a power cut could take back the last commits without damaging the file, and that
/// is not enough here: a configuration version that was handed to the media core, which keeps what
/// it applied, would be handed out a second time for a different configuration. Changes are a
/// person's clicks, a few a day, so the wait for the disk costs nothing that matters.
/// </para>
/// <para>
/// Threads. Every operation takes a connection of its own from a small pool
/// (<see cref="Connect"/>) and gives it back; a connection is never shared between threads. The
/// log lets any number of readers work beside the one writer, each seeing whole commits only.
/// Writers go one at a time: <see cref="Write{T}"/> holds a lock for the length of its
/// transaction, and a transaction that writes begins by taking the database's write lock, so
/// a writer that comes in by <see cref="Connect"/> alone, or from another process, waits for it
/// (up to the connection's thirty seconds) instead of failing half way.
/// </para>
/// <para>
/// The configuration version counts every change the media core has to hear of (a camera added
/// or removed, a login or a setting changed). It is taken inside the transaction that makes the
/// change, so a change that is rolled back takes no number.
/// </para>
/// </summary>
public sealed class ControlDatabase : IDisposable
{
    public const string FileName = "control.sqlite";
    public const int SchemaVersion = 1;

    private const string SchemaVersionKey = "schema_version";
    private const string ConfigVersionKey = "config_version";
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private readonly string _connectionString;
    private readonly Lock _writing = new();

    private ControlDatabase(string connectionString) => _connectionString = connectionString;

    /// <summary>
    /// One entry per schema version, applied in order. Never edit an entry that has shipped; add one
    /// and raise <see cref="SchemaVersion"/>. The <c>meta</c> table is made before the first entry.
    /// </summary>
    internal static IReadOnlyList<string> Migrations { get; } =
    [
        """
        CREATE TABLE cameras (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL,
            manufacturer TEXT NOT NULL,
            model TEXT NOT NULL,
            host TEXT NOT NULL COLLATE NOCASE,
            device_service TEXT,
            main_profile TEXT,
            sub_profile TEXT,
            secret BLOB NOT NULL,
            created_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE settings (
            scope TEXT PRIMARY KEY,
            json TEXT NOT NULL,
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE users (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            password_hash TEXT NOT NULL,
            role TEXT NOT NULL,
            created_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE sessions (
            token_hash BLOB PRIMARY KEY,
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            created_ms INTEGER NOT NULL,
            last_seen_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        """,
    ];

    public long ConfigVersion
    {
        get
        {
            using SqliteConnection connection = Connect();
            return ReadNumber(connection, null, ConfigVersionKey) ?? 0;
        }
    }

    /// <exception cref="InvalidDataException">
    /// The file is a database of a newer release, or not a database this release can read. It is left as it is.
    /// </exception>
    public static ControlDatabase Open(string path) => Open(path, Migrations);

    /// <summary>Opens with the given migrations as the whole history, so that tests can have a version after the last real one.</summary>
    internal static ControlDatabase Open(string path, IReadOnlyList<string> migrations)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(migrations);
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        int latest = migrations.Count;

        // What is there is looked at through a connection that cannot write, before anything else touches it.
        if (File.Exists(full) && new FileInfo(full).Length > 0)
        {
            RefuseNewer(full, LookAtSchemaVersion(full), latest);
        }

        var database = new ControlDatabase(new SqliteConnectionStringBuilder { DataSource = full, ForeignKeys = true, Pooling = true }.ToString());
        try
        {
            using SqliteConnection connection = database.Connect();

            // The journal mode is kept in the file; asking again for the mode it has changes nothing.
            if (ReadText(connection, "PRAGMA journal_mode = WAL;") is not "wal")
            {
                throw new IOException($"The database {full} could not be put into write-ahead-log mode. Keep the data directory on a local disk.");
            }

            int found = ReadSchemaVersion(connection, null, full);
            RefuseNewer(full, found, latest);
            if (found < latest)
            {
                if (found > 0)
                {
                    Backup(connection, full, found);
                }

                Migrate(connection, full, found, migrations);
            }

            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A new open connection, for the caller to dispose. Connections are pooled, so one per operation
    /// is cheap. Begin a transaction that writes with <c>BeginTransaction()</c> or
    /// <c>BeginTransaction(deferred: false)</c>, never deferred: it then waits for another writer
    /// at its start, where waiting works, and not at its first write, where it does not.
    /// </summary>
    public SqliteConnection Connect()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();

            // Not kept in the file: every connection has to be told.
            Execute(connection, null, "PRAGMA synchronous = FULL;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Makes one change: <paramref name="change"/> runs inside a transaction that is committed when
    /// it returns and undone when it throws. One change runs at a time in this process.
    /// </summary>
    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_writing)
        {
            using SqliteConnection connection = Connect();
            using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
            T result = change(connection, transaction);
            transaction.Commit();
            return result;
        }
    }

    /// <summary>Takes the next configuration version inside the caller's transaction.</summary>
    public long NextConfigVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        long next = (ReadNumber(connection, transaction, ConfigVersionKey) ?? 0) + 1;
        WriteNumber(connection, transaction, ConfigVersionKey, next);
        return next;
    }

    /// <summary>Closes this database's idle connections. Other databases in the process are not touched.</summary>
    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private static void RefuseNewer(string full, int found, int latest)
    {
        if (found > latest)
        {
            throw new InvalidDataException(
                $"The database {full} has schema version {found}; this release knows version {latest}. It was written by a newer release and is left as it is.");
        }
    }

    /// <summary>The schema version of the file, read without the means to change it.</summary>
    private static int LookAtSchemaVersion(string full)
    {
        string readOnly = new SqliteConnectionStringBuilder { DataSource = full, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        try
        {
            using var connection = new SqliteConnection(readOnly);
            connection.Open();
            return ReadSchemaVersion(connection, null, full);
        }
        catch (SqliteException error) when (error.SqliteErrorCode is SqliteNotADatabase or SqliteCorrupt)
        {
            throw new InvalidDataException(
                $"The file {full} is not a database this release can read (SQLite error {error.SqliteErrorCode}). It is left as it is; restore it from a backup, or move it away to start with an empty database.",
                error);
        }
    }

    /// <summary>Zero for a database that has no version yet: a new one.</summary>
    private static int ReadSchemaVersion(SqliteConnection connection, SqliteTransaction? transaction, string full)
    {
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'meta';";
            if (command.ExecuteScalar() is null)
            {
                return 0;
            }
        }

        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT COUNT(*) FROM meta WHERE key = $key;";
            command.Parameters.AddWithValue("$key", SchemaVersionKey);
            if (command.ExecuteScalar() is 0L)
            {
                return 0;
            }
        }

        // A version that cannot be read must not be taken for "none": that would run every migration again.
        return ReadNumber(connection, transaction, SchemaVersionKey) is long version and >= 0 and <= int.MaxValue
            ? (int)version
            : throw new InvalidDataException($"The database {full} has a schema version that is not a number. It is left as it is.");
    }

    /// <summary>
    /// A whole copy of the database as it is now, under the old version's name. SQLite writes the
    /// copy itself (<c>VACUUM INTO</c>), so it holds every commit whether or not the log has been
    /// folded into the main file, which a copy of the file alone would not. It is written under
    /// another name, flushed, and moved into place, so a file of the backup's name is always whole.
    /// </summary>
    private static void Backup(SqliteConnection connection, string full, int found)
    {
        string backup = string.Create(CultureInfo.InvariantCulture, $"{full}.v{found}.bak");
        string temporary = backup + ".tmp";
        File.Delete(temporary);
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "VACUUM INTO $path;";
            command.Parameters.AddWithValue("$path", temporary);
            command.ExecuteNonQuery();
        }

        using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            stream.Flush(flushToDisk: true);
        }

        // A copy left by an earlier try at this migration is older than this one.
        File.Move(temporary, backup, overwrite: true);
    }

    private static void Migrate(SqliteConnection connection, string full, int found, IReadOnlyList<string> migrations)
    {
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;");
        if (ReadSchemaVersion(connection, transaction, full) != found)
        {
            throw new IOException($"The database {full} was changed by another process while it was being opened. Run one control plane on a data directory.");
        }

        for (int version = found; version < migrations.Count; version++)
        {
            Execute(connection, transaction, migrations[version]);
        }

        WriteNumber(connection, transaction, SchemaVersionKey, migrations.Count);
        transaction.Commit();
    }

    /// <summary>Null when the key is not there or its value is not a number.</summary>
    private static long? ReadNumber(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is string text && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;
    }

    private static void WriteNumber(SqliteConnection connection, SqliteTransaction transaction, string key, long value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private static string? ReadText(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as string;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
