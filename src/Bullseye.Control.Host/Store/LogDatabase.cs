using System.Globalization;
using Bullseye.Control.Host.Hosting;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The second database, <c>logs.sqlite</c>, beside <c>control.sqlite</c>: the event log and the audit
/// log. They go to a file of their own so that their writes never wait for the control database's
/// disk flush. It follows <see cref="ControlDatabase"/>'s pattern: a lock file held for as long as it
/// is open, a <c>meta</c> table with <c>schema_version</c>, one list of migrations, and one writer at a
/// time. It differs in three ways:
/// <list type="bullet">
/// <item>It runs at <c>synchronous = NORMAL</c>: a power cut may take back the last commits, never
/// damage the file. A log is not worth the wait.</item>
/// <item>A file that will not open as a database, or one written by a newer release, is not refused:
/// it is renamed to <c>logs.sqlite.unusable-&lt;unix ms&gt;</c> and a new one is made, with an Error line
/// in the log. The logs are not worth refusing to start over, and nothing is deleted.</item>
/// <item>Only the logs are in it: nothing the box needs to run.</item>
/// </list>
/// </summary>
public sealed class LogDatabase : IDisposable
{
    public const string FileName = "logs.sqlite";

    private const string SchemaVersionKey = "schema_version";
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _path;
    private readonly string _connectionString;
    private readonly FileStream _held;
    private readonly Lock _writing = new();

    private LogDatabase(string path, FileStream held)
    {
        _path = path;
        _held = held;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
    }

    /// <summary>
    /// One entry per schema version, applied in order. Never edit an entry that has shipped; add one.
    /// This list has one owner: the audit table is made here by the event log's task, and used by the audit's.
    /// </summary>
    internal static IReadOnlyList<string> Migrations { get; } =
    [
        """
        CREATE TABLE events (
            id TEXT PRIMARY KEY,
            source TEXT NOT NULL,
            kind TEXT NOT NULL,
            camera_id TEXT,
            severity TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            end_ms INTEGER,
            message TEXT NOT NULL,
            data TEXT NOT NULL DEFAULT '{}',
            updated_ms INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX events_open ON events (source, kind, camera_id) WHERE end_ms IS NULL;
        CREATE INDEX events_by_camera ON events (camera_id, id);
        CREATE TABLE audit (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            at_ms INTEGER NOT NULL,
            actor_kind TEXT NOT NULL,
            actor_id TEXT,
            actor_name TEXT,
            action TEXT NOT NULL,
            outcome TEXT NOT NULL,
            camera_id TEXT,
            target TEXT,
            description TEXT NOT NULL,
            count INTEGER NOT NULL DEFAULT 1,
            source_address TEXT
        );
        CREATE INDEX audit_by_time ON audit (at_ms);
        CREATE INDEX audit_by_action ON audit (action, at_ms);
        """,
        """
        CREATE INDEX audit_by_actor ON audit (actor_name COLLATE NOCASE);
        CREATE INDEX audit_by_actor_id ON audit (actor_id);
        """,

        // Camera events (Task 35): the list of kinds reads these three columns of every row, and only these.
        """
        CREATE INDEX events_kinds ON events (source, kind, camera_id);
        """,
    ];

    public static int SchemaVersion => Migrations.Count;

    /// <summary>The path of the file, for a test that looks beside it.</summary>
    public string FilePath => _path;

    /// <summary>
    /// Opens the log database at <paramref name="path"/>, making or migrating it. A file that is not a
    /// database this release can use is set aside and replaced (see the class remarks).
    /// </summary>
    /// <exception cref="IOException">The database is already open, here or in another process, or the directory cannot be written.</exception>
    public static LogDatabase Open(string path, TimeProvider time, ILogger logger) => Open(path, time, logger, Migrations);

    internal static LogDatabase Open(string path, TimeProvider time, ILogger logger, IReadOnlyList<string> migrations)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(migrations);
        string full = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        FileStream held = TakeLock(full);
        LogDatabase? database = null;
        try
        {
            database = new LogDatabase(full, held);
            string? problem = database.TryPrepare(migrations);
            if (problem is not null)
            {
                using (var pooled = new SqliteConnection(database._connectionString)) { SqliteConnection.ClearPool(pooled); }
                string setAside = SetAside(full, time);
                ControlLog.LogsSetAside(logger, full, setAside, problem);
                database.TryPrepare(migrations);
            }

            return database;
        }
        catch
        {
            if (database is null)
            {
                held.Dispose();
            }
            else
            {
                database.Dispose();
            }

            throw;
        }
    }

    /// <summary>A new open connection, for the caller to dispose.</summary>
    public SqliteConnection Connect()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();

            // Not kept in the file: every connection has to be told.
            Execute(connection, null, "PRAGMA synchronous = NORMAL;");
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Makes one change: <paramref name="change"/> runs in a transaction that commits when it returns and is undone when it throws. One at a time.</summary>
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

    public void Dispose()
    {
        using (var connection = new SqliteConnection(_connectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _held.Dispose();
    }

    /// <summary>Null when the file is ready; otherwise why it cannot be used.</summary>
    private string? TryPrepare(IReadOnlyList<string> migrations)
    {
        try
        {
            if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
            {
                OpenOwnerOnly(_path, FileMode.OpenOrCreate).Dispose();
            }

            using SqliteConnection connection = Connect();

            // Kept in the file; asking again for the mode it has changes nothing.
            if (ReadText(connection, "PRAGMA journal_mode = WAL;") is not "wal")
            {
                throw new IOException($"The database {_path} could not be put into write-ahead-log mode. Keep the data directory on a local disk.");
            }

            int found = ReadSchemaVersion(connection);
            if (found > migrations.Count)
            {
                return string.Create(CultureInfo.InvariantCulture, $"it has schema version {found} and this release knows {migrations.Count}");
            }

            if (found < migrations.Count)
            {
                Migrate(connection, found, migrations);
            }

            return null;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is SqliteNotADatabase or SqliteCorrupt)
        {
            return string.Create(CultureInfo.InvariantCulture, $"it is not a database this release can read (SQLite error {error.SqliteErrorCode})");
        }
        catch (InvalidDataException error)
        {
            return error.Message;
        }
    }

    private static void Migrate(SqliteConnection connection, int found, IReadOnlyList<string> migrations)
    {
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;");
        for (int version = found; version < migrations.Count; version++)
        {
            Execute(connection, transaction, migrations[version]);
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", SchemaVersionKey);
        command.Parameters.AddWithValue("$value", migrations.Count.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>Zero for a database that has no version yet: a new one.</summary>
    private static int ReadSchemaVersion(SqliteConnection connection)
    {
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'meta';";
            if (command.ExecuteScalar() is null)
            {
                return 0;
            }
        }

        using SqliteCommand read = connection.CreateCommand();
        read.CommandText = "SELECT value FROM meta WHERE key = $key;";
        read.Parameters.AddWithValue("$key", SchemaVersionKey);
        return read.ExecuteScalar() switch
        {
            null => 0,
            string text when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int version) => version,
            _ => throw new InvalidDataException("its schema version is not a whole number"),
        };
    }

    /// <summary>Renames the file, and the log and index files beside it, out of the way. Returns the new name of the database file.</summary>
    private static string SetAside(string full, TimeProvider time)
    {
        string setAside = string.Create(CultureInfo.InvariantCulture, $"{full}.unusable-{time.GetUtcNow().ToUnixTimeMilliseconds()}");
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            if (File.Exists(full + suffix))
            {
                File.Move(full + suffix, setAside + suffix, overwrite: true);
            }
        }

        return setAside;
    }

    private static FileStream TakeLock(string full)
    {
        string lockPath = full + ".lock";
        try
        {
            return OpenOwnerOnly(lockPath, FileMode.OpenOrCreate);
        }
        catch (IOException error)
        {
            throw new IOException(
                $"The database {full} is already open, or its lock file {lockPath} cannot be opened: {error.Message} Run one control plane on a data directory.",
                error);
        }
    }

    private static FileStream OpenOwnerOnly(string path, FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return new FileStream(path, options);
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
