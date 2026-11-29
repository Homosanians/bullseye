using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Media.Storage;

/// <summary>What <see cref="SegmentIndexSchema.Inspect"/> found at the index's path.</summary>
internal enum IndexFileState
{
    /// <summary>No file.</summary>
    Missing,

    /// <summary>A file with no table in it: zero bytes, or a database that was made and never got its schema.</summary>
    Empty,

    /// <summary>An index of this release's schema version that passed the integrity check.</summary>
    Usable,

    /// <summary>Not a database, or a database whose pages do not hold together.</summary>
    Damaged,
}

/// <summary>
/// The tables of the segment index and their version. A later version adds a migration here.
/// <para>
/// Times, one representation each and none of them local: a segment's and a drop's start and end are
/// Unix milliseconds in UTC (<c>start_ms</c>, <c>end_ms</c>), which is exactly what a segment's file name
/// carries; a segment's length is in the product's 90 kHz ticks (<c>duration_ticks</c>). A segment
/// covers [start_ms, start_ms + duration_ticks / 90). <c>stream</c> is 0 for main and 1 for sub.
/// </para>
/// <para>
/// <c>segments</c> is kept narrow (about 40 bytes a row) because retention reads all of it: the keyframe
/// offsets of a segment, some hundreds of bytes, are in <c>keyframes</c> under the same key. <c>totals</c>
/// is one row that the triggers keep equal to the count and the byte sum of <c>segments</c>, inside the
/// transaction of every change, so that the totals are never a walk over millions of rows.
/// </para>
/// <para>
/// Two more orders are kept beside the primary keys, both part of version 1 because a file of an
/// unknown version is refused and an index could not be added later without a migration:
/// <c>segments_by_start</c> (oldest first across all cameras, which is the order retention frees space
/// in) and <c>drops_by_end</c> (so that old drops are forgotten without walking the table).
/// A drop is never longer than <see cref="SegmentIndex.MaxDropMs"/> in one row; a longer one is several rows.
/// A drop carries its cause (<see cref="DropCause"/>, stored as its number); drops with the same start but another cause are other drops.
/// </para>
/// </summary>
public static class SegmentIndexSchema
{
    /// <summary>
    /// The version this release writes. 1: segments, keyframes, drops, totals. 2 (Phase 1e, Task 6): the <c>audio</c> table,
    /// added to a version-1 file in place when it is opened (<see cref="MigrateToVersion2"/>); nothing of version 1 changes.
    /// A version that shipped is never renumbered.
    /// </summary>
    public const int Version = 2;

    /// <summary>The oldest version this release opens, and brings up to <see cref="Version"/>.</summary>
    public const int OldestReadable = 1;

    /// <summary>
    /// Version 2: one row for each segment that has an audio track, under the segment's key, apart from <c>segments</c>
    /// so that table stays narrow. <c>fragments</c> is per fragment int64 offset, int32 size, int32 start_ms, int32
    /// duration_ms, and <c>filled</c> per span int32 start_ms, int32 duration_ms, all big-endian, times from the segment's
    /// start. <c>configuration</c> is the format's codec configuration (the AAC AudioSpecificConfig, the Opus head, or empty).
    /// <c>expired_ms</c>: when the audio was expired in place (Task 6b), null while it is there.
    /// </summary>
    private const string AudioTable = """
        CREATE TABLE audio (
            camera TEXT NOT NULL,
            stream INTEGER NOT NULL,
            start_ms INTEGER NOT NULL,
            codec TEXT NOT NULL,
            sample_rate INTEGER NOT NULL,
            channels INTEGER NOT NULL,
            configuration BLOB NOT NULL,
            expired_ms INTEGER,
            fragments BLOB NOT NULL,
            filled BLOB NOT NULL,
            PRIMARY KEY (camera, stream, start_ms)
        ) WITHOUT ROWID;
        """;

    private const string VersionKey = "schema_version";

    /// <summary>Added to the index's path: a file of this name says a check found the index damaged, and the next start replaces it.</summary>
    internal const string DamagedSuffix = ".damaged";

    /// <summary>Added to the index's path: the file an open index holds so that no second one opens the same file.</summary>
    internal const string LockSuffix = ".lock";

    /// <summary>How long the writing connection waits for a lock before it fails, in seconds.</summary>
    internal const int WriterTimeoutSeconds = 1;

    // Result codes of SQLite: the file is not a database, or it is one and is malformed.
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private const string Create = """
        CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE segments (
            camera TEXT NOT NULL,
            stream INTEGER NOT NULL CHECK (stream IN (0, 1)),
            start_ms INTEGER NOT NULL,
            duration_ticks INTEGER NOT NULL CHECK (duration_ticks >= 0),
            size_bytes INTEGER NOT NULL CHECK (size_bytes >= 0),
            PRIMARY KEY (camera, stream, start_ms)
        ) WITHOUT ROWID;
        CREATE INDEX segments_by_start ON segments (start_ms);
        CREATE TABLE keyframes (
            camera TEXT NOT NULL,
            stream INTEGER NOT NULL,
            start_ms INTEGER NOT NULL,
            entries BLOB NOT NULL,
            PRIMARY KEY (camera, stream, start_ms)
        ) WITHOUT ROWID;
        CREATE TABLE drops (
            camera TEXT NOT NULL,
            start_ms INTEGER NOT NULL,
            stream INTEGER NOT NULL CHECK (stream IN (0, 1)),
            end_ms INTEGER NOT NULL,
            cause INTEGER NOT NULL,
            PRIMARY KEY (camera, start_ms, stream, cause)
        ) WITHOUT ROWID;
        CREATE INDEX drops_by_end ON drops (end_ms);
        CREATE TABLE totals (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            segments INTEGER NOT NULL,
            bytes INTEGER NOT NULL
        );
        INSERT INTO totals (id, segments, bytes) VALUES (1, 0, 0);
        CREATE TRIGGER segments_added AFTER INSERT ON segments BEGIN
            UPDATE totals SET segments = segments + 1, bytes = bytes + NEW.size_bytes WHERE id = 1;
        END;
        CREATE TRIGGER segments_removed AFTER DELETE ON segments BEGIN
            UPDATE totals SET segments = segments - 1, bytes = bytes - OLD.size_bytes WHERE id = 1;
        END;
        CREATE TRIGGER segments_resized AFTER UPDATE OF size_bytes ON segments BEGIN
            UPDATE totals SET bytes = bytes - OLD.size_bytes + NEW.size_bytes WHERE id = 1;
        END;
        """;

    /// <summary>
    /// Looks at the file without changing it: the connection is read-only, so it neither switches the
    /// journal mode nor writes the log back into the database when it closes.
    /// <para>
    /// With <paramref name="verify"/> every page is read (<c>PRAGMA quick_check</c>), which finds damage
    /// anywhere and takes as long as the file is large. Without it only the first pages are read: a file
    /// that is not a database is still found, damage further in is not, and is left to
    /// <see cref="SegmentIndex.Verify"/>, whose finding is the <see cref="DamagedSuffix"/> file this looks for.
    /// </para>
    /// </summary>
    /// <exception cref="SegmentIndexException">The file is a sound database that this release must not touch.</exception>
    internal static IndexFileState Inspect(string path, bool verify)
    {
        if (!File.Exists(path))
        {
            return IndexFileState.Missing;
        }

        if (File.Exists(path + DamagedSuffix))
        {
            return IndexFileState.Damaged;
        }

        bool hadLog = File.Exists(path + "-wal");
        bool hadMemory = File.Exists(path + "-shm");
        try
        {
            using SqliteConnection connection = Open(path, SqliteOpenMode.ReadOnly);

            // Every page is read once: a file whose pages were damaged fails here. One that is not a database fails at the first read, checked or not.
            if (verify && !IsSound(connection))
            {
                return IndexFileState.Damaged;
            }

            if (Scalar(connection, "SELECT COUNT(*) FROM sqlite_schema;") is 0L)
            {
                return IndexFileState.Empty;
            }

            if (Scalar(connection, "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = 'meta';") is 0L)
            {
                throw new SegmentIndexException(
                    $"The file at {path} is a database, but not a segment index. It was left as it is. Move it away, and the index is rebuilt from the recordings at the next start.");
            }

            using SqliteCommand read = connection.CreateCommand();
            read.CommandText = "SELECT value FROM meta WHERE key = $key;";
            read.Parameters.AddWithValue("$key", VersionKey);
            string found = read.ExecuteScalar() as string ?? "none";
            if (int.TryParse(found, NumberStyles.None, CultureInfo.InvariantCulture, out int version) && version is >= OldestReadable and <= Version)
            {
                return IndexFileState.Usable;
            }

            throw new SegmentIndexException(
                $"The segment index at {path} is of schema version {found}; this release reads versions {OldestReadable.ToString(CultureInfo.InvariantCulture)} to {Version.ToString(CultureInfo.InvariantCulture)} and writes version {Version.ToString(CultureInfo.InvariantCulture)}. " +
                "It was left as it is. Run the release that wrote it, or move the file away, and the index is rebuilt from the recordings at the next start.");
        }
        catch (SqliteException error) when (IsDamage(error))
        {
            return IndexFileState.Damaged;
        }
        finally
        {
            Tidy(path, hadLog, hadMemory);
        }
    }

    /// <summary>True when SQLite says the file is not a database, or is one and is malformed. Busy, no access and a failing disk are not damage.</summary>
    internal static bool IsDamage(SqliteException error) => error.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase;

    /// <summary>Reads every page of the database once and says whether they hold together.</summary>
    internal static bool IsSound(SqliteConnection connection)
    {
        try
        {
            return Scalar(connection, "PRAGMA quick_check(1);") as string == "ok";
        }
        catch (SqliteException error) when (IsDamage(error))
        {
            return false;
        }
    }

    /// <summary>
    /// Reading a database that is in write-ahead-log mode makes an empty log and a shared-memory file
    /// beside it, and a read-only connection leaves them there. The two that this look made are taken
    /// away again, so that a file that is refused is left with nothing new beside it. A log that was
    /// there before, or that has anything in it, is not touched; and while there is a log the
    /// shared-memory file stays too, because it belongs to it. So a refused index that came with a log
    /// (it was not closed cleanly by the release that wrote it) may have a <c>-shm</c> beside it afterwards.
    /// </summary>
    private static void Tidy(string path, bool hadLog, bool hadMemory)
    {
        try
        {
            var log = new FileInfo(path + "-wal");
            if (!hadLog && log.Exists && log.Length == 0)
            {
                log.Delete();
            }

            if (!hadMemory && !File.Exists(path + "-wal"))
            {
                File.Delete(path + "-shm");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // They do no harm where they are.
        }
    }

    /// <summary>
    /// Opens the one connection that writes. Write-ahead log, so that readers on their own connections
    /// never wait for it and it never waits for them.
    /// <para>
    /// <c>synchronous = NORMAL</c>: a commit is written to the log and not forced to the disk; the log is
    /// forced before it is copied into the database. A power failure therefore cannot damage the
    /// database, but it can take back the last commits: everything committed since the log was last
    /// copied into the database (a checkpoint, every 1000 pages of log, which is some minutes of
    /// recording). What that loses: the rows of the segments closed in that time, which
    /// <see cref="SegmentIndex.AddMissing"/> makes again from the files at the next start; removals of
    /// rows, which leaves rows without files until retention next deletes them; and, for good, the
    /// keyframe offsets of those segments and the drops recorded in that time, because neither is
    /// written anywhere else. <c>FULL</c> would force the disk on the volume's writing thread for every
    /// segment that closes, about twice a second with 64 cameras, on the same disk that is recording.
    /// </para>
    /// <para>
    /// The connection waits one second for a lock and then fails (<c>DefaultTimeout</c>; the provider
    /// counts in whole seconds, and one is its smallest wait that is not "for ever"). Nothing else should
    /// hold the file, since an index holds a lock file for its lifetime; a wait means a foreign program
    /// has the database open, and the thread that writes the recordings must not stand behind it for the
    /// provider's default of thirty seconds.
    /// </para>
    /// </summary>
    internal static SqliteConnection OpenWriter(string path, bool create)
    {
        SqliteConnection connection = Open(path, SqliteOpenMode.ReadWriteCreate, WriterTimeoutSeconds);
        try
        {
            if (!string.Equals(Scalar(connection, "PRAGMA journal_mode = WAL;") as string, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new SegmentIndexException($"The segment index at {path} could not be put into write-ahead-log mode; the file system it is on may not support it.");
            }

            Execute(connection, "PRAGMA synchronous = NORMAL;");

            // The log is cut back to this size after a checkpoint instead of staying as large as its largest moment.
            Execute(connection, "PRAGMA journal_size_limit = 67108864;");
            if (create)
            {
                using SqliteTransaction transaction = connection.BeginTransaction();
                Execute(connection, Create, transaction);
                Execute(connection, AudioTable, transaction);
                using SqliteCommand version = connection.CreateCommand();
                version.Transaction = transaction;
                version.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value);";
                version.Parameters.AddWithValue("$key", VersionKey);
                version.Parameters.AddWithValue("$value", Version.ToString(CultureInfo.InvariantCulture));
                version.ExecuteNonQuery();
                transaction.Commit();
            }
            else
            {
                MigrateToVersion2(connection);
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Brings a version-1 index up to version 2, in one transaction: the <c>audio</c> table is added and the version raised.
    /// Every row of version 1 stays as it was. An index of version 2 is left alone.
    /// </summary>
    private static void MigrateToVersion2(SqliteConnection connection)
    {
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT value FROM meta WHERE key = $key;";
        read.Parameters.AddWithValue("$key", VersionKey);
        if (read.ExecuteScalar() as string != "1")
        {
            return;
        }

        Execute(connection, AudioTable, transaction);
        using SqliteCommand version = connection.CreateCommand();
        version.Transaction = transaction;
        version.CommandText = "UPDATE meta SET value = $value WHERE key = $key;";
        version.Parameters.AddWithValue("$key", VersionKey);
        version.Parameters.AddWithValue("$value", Version.ToString(CultureInfo.InvariantCulture));
        version.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>A connection that only reads, for the queries.</summary>
    internal static SqliteConnection OpenReader(string path) => Open(path, SqliteOpenMode.ReadOnly);

    /// <summary>
    /// Not pooled: a pooled connection keeps the file open after it is disposed, which on Windows stands
    /// in the way of moving a damaged file aside, and the pool is the whole process's.
    /// </summary>
    private static SqliteConnection Open(string path, SqliteOpenMode mode, int timeoutSeconds = 30)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = timeoutSeconds }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>
/// Every statement the index runs, each with all its values as parameters. They are here, apart from the
/// code that runs them, so that a test can ask SQLite for the plan of exactly these texts.
/// </summary>
internal static class SegmentIndexSql
{
    /// <summary>How many rows one read of the closed segments fetches before it lets go of the database.</summary>
    public const int PageSize = 4_096;

    /// <summary>The rows of one stream that start in [$low, $high], in order of start.</summary>
    public const string Range = """
        SELECT start_ms, duration_ticks, size_bytes FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms >= $low AND start_ms <= $high
        ORDER BY start_ms;
        """;

    public const string Find = "SELECT duration_ticks, size_bytes FROM segments WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    public const string Exists = "SELECT 1 FROM segments WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    /// <summary>
    /// The key in <c>meta</c> under which <see cref="SegmentIndex.MarkWholeBefore"/> keeps its moment, in unix milliseconds. A
    /// key a release that does not know it never reads, so no version of the schema changes for it.
    /// </summary>
    public const string WholeBeforeKey = "whole_before_ms";

    public const string ReadMeta = "SELECT value FROM meta WHERE key = $key;";

    public const string ForgetMeta = "DELETE FROM meta WHERE key = $key;";

    public const string WriteMeta = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";

    public const string ClosedFirstPage = """
        SELECT camera, stream, start_ms, duration_ticks, size_bytes FROM segments
        ORDER BY camera, stream, start_ms LIMIT $limit;
        """;

    public const string ClosedNextPage = """
        SELECT camera, stream, start_ms, duration_ticks, size_bytes FROM segments
        WHERE (camera, stream, start_ms) > ($camera, $stream, $start)
        ORDER BY camera, stream, start_ms LIMIT $limit;
        """;

    public const string Totals = "SELECT segments, bytes FROM totals WHERE id = 1;";

    public const string Keyframes = "SELECT entries FROM keyframes WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    /// <summary>The rows of one stream that start in ($after, $before), in order of start, a page at a time.</summary>
    public const string ClosedBefore = """
        SELECT start_ms, duration_ticks, size_bytes FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms > $after AND start_ms < $before
        ORDER BY start_ms LIMIT $limit;
        """;

    /// <summary>
    /// The first $limit rows of one stream that end after $after (compared in 90 kHz ticks, so a segment that ends inside
    /// the millisecond after $after counts), in order of start. No row that ends after $after starts before $low,
    /// which is $after less the longest row, so the search of the key begins there and reads no more than one row's
    /// length of rows that it then passes over.
    /// </summary>
    public const string Next = """
        SELECT start_ms, duration_ticks, size_bytes FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms >= $low
          AND start_ms * 90 + duration_ticks > $after * 90
        ORDER BY start_ms LIMIT $limit;
        """;

    /// <summary>The last $limit rows of one stream that start before $before, newest start first.</summary>
    public const string Previous = """
        SELECT start_ms, duration_ticks, size_bytes FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms < $before
        ORDER BY start_ms DESC LIMIT $limit;
        """;

    /// <summary>The oldest start of one stream's rows that hold footage: one search of the key.</summary>
    public const string Oldest = """
        SELECT start_ms FROM segments
        WHERE camera = $camera AND stream = $stream AND duration_ticks > 0
        ORDER BY start_ms LIMIT 1;
        """;

    /// <summary>The newest start of one stream's rows that hold footage: one search of the key from its other end.</summary>
    public const string Newest = """
        SELECT start_ms FROM segments
        WHERE camera = $camera AND stream = $stream AND duration_ticks > 0
        ORDER BY start_ms DESC LIMIT 1;
        """;

    /// <summary>
    /// The largest end, in 90 kHz ticks since the epoch, of the rows of one stream that start from $low on: with $low the
    /// newest start less the longest row, the newest end of the stream even where rows overlap, read along the key.
    /// </summary>
    public const string NewestEnd = """
        SELECT MAX(start_ms * 90 + duration_ticks) FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms >= $low AND duration_ticks > 0;
        """;

    /// <summary>The count and the bytes of the rows of one stream: a read of every row of the stream, along the key.</summary>
    public const string StreamSum = """
        SELECT COUNT(*), COALESCE(SUM(size_bytes), 0) FROM segments
        WHERE camera = $camera AND stream = $stream;
        """;

    /// <summary>The bytes and the first start of the rows of one stream that start at $since or later: a read of those rows only.</summary>
    public const string StreamSince = """
        SELECT COALESCE(SUM(size_bytes), 0), MIN(start_ms), COALESCE(SUM(duration_ticks), 0) FROM segments
        WHERE camera = $camera AND stream = $stream AND start_ms >= $since;
        """;

    /// <summary>The first stream that has a row, in key order.</summary>
    public const string FirstStream = "SELECT camera, stream FROM segments ORDER BY camera, stream LIMIT 1;";

    /// <summary>The first stream after ($camera, $stream) that has a row: one search of the key, however many rows that stream has.</summary>
    public const string NextStream = """
        SELECT camera, stream FROM segments
        WHERE (camera, stream) > ($camera, $stream)
        ORDER BY camera, stream LIMIT 1;
        """;

    public const string OldestFirstPage = """
        SELECT camera, stream, start_ms, duration_ticks, size_bytes FROM segments INDEXED BY segments_by_start
        ORDER BY start_ms, camera, stream LIMIT $limit;
        """;

    public const string OldestNextPage = """
        SELECT camera, stream, start_ms, duration_ticks, size_bytes FROM segments INDEXED BY segments_by_start
        WHERE (start_ms, camera, stream) > ($start, $camera, $stream)
        ORDER BY start_ms, camera, stream LIMIT $limit;
        """;

    /// <summary>No drop row is longer than the bound, so none that starts before $low can reach into the range.</summary>
    public const string Drops = """
        SELECT stream, start_ms, end_ms, cause FROM drops
        WHERE camera = $camera AND start_ms >= $low AND start_ms < $to AND end_ms > $from
        ORDER BY start_ms, stream, cause;
        """;

    /// <summary>A segment's row as the recorder reports it at closing; it replaces a row a scan may have made meanwhile.</summary>
    public const string UpsertSegment = """
        INSERT INTO segments (camera, stream, start_ms, duration_ticks, size_bytes)
        VALUES ($camera, $stream, $start, $duration, $size)
        ON CONFLICT (camera, stream, start_ms) DO UPDATE SET duration_ticks = excluded.duration_ticks, size_bytes = excluded.size_bytes;
        """;

    public const string UpsertKeyframes = """
        INSERT INTO keyframes (camera, stream, start_ms, entries)
        VALUES ($camera, $stream, $start, $entries)
        ON CONFLICT (camera, stream, start_ms) DO UPDATE SET entries = excluded.entries;
        """;

    /// <summary>A segment's row as a scan read it from the file; a row that is there already is the better one and stays.</summary>
    public const string InsertMissing = """
        INSERT INTO segments (camera, stream, start_ms, duration_ticks, size_bytes)
        VALUES ($camera, $stream, $start, $duration, $size)
        ON CONFLICT (camera, stream, start_ms) DO NOTHING;
        """;

    public const string DeleteSegment = "DELETE FROM segments WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    public const string DeleteKeyframes = "DELETE FROM keyframes WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    public const string Audio = """
        SELECT codec, sample_rate, channels, configuration, expired_ms, fragments, filled FROM audio
        WHERE camera = $camera AND stream = $stream AND start_ms = $start;
        """;

    /// <summary>The audio formats of one stream's segments that start in [$low, $high], without their packed arrays.</summary>
    public const string AudioRange = """
        SELECT start_ms, codec, sample_rate, channels, configuration, expired_ms FROM audio
        WHERE camera = $camera AND stream = $stream AND start_ms >= $low AND start_ms <= $high;
        """;

    public const string UpsertAudio = """
        INSERT INTO audio (camera, stream, start_ms, codec, sample_rate, channels, configuration, expired_ms, fragments, filled)
        VALUES ($camera, $stream, $start, $codec, $rate, $channels, $configuration, $expired, $fragments, $filled)
        ON CONFLICT (camera, stream, start_ms) DO UPDATE SET codec = excluded.codec, sample_rate = excluded.sample_rate,
            channels = excluded.channels, configuration = excluded.configuration, expired_ms = excluded.expired_ms,
            fragments = excluded.fragments, filled = excluded.filled;
        """;

    /// <summary>A segment's audio as a scan read it from the file; a row that is there already is the better one and stays.</summary>
    public const string InsertMissingAudio = """
        INSERT INTO audio (camera, stream, start_ms, codec, sample_rate, channels, configuration, expired_ms, fragments, filled)
        VALUES ($camera, $stream, $start, $codec, $rate, $channels, $configuration, $expired, $fragments, $filled)
        ON CONFLICT (camera, stream, start_ms) DO NOTHING;
        """;

    public const string DeleteAudio = "DELETE FROM audio WHERE camera = $camera AND stream = $stream AND start_ms = $start;";

    /// <summary>
    /// The first $limit segments of one stream, by start, that start before $before and whose audio is still there (D18):
    /// the candidates of an audio expiry. Which of them has ended before the cutoff is the caller's to say.
    /// </summary>
    public const string AudioToExpire = """
        SELECT s.start_ms, s.duration_ticks, s.size_bytes FROM audio a
        JOIN segments s ON s.camera = a.camera AND s.stream = a.stream AND s.start_ms = a.start_ms
        WHERE a.camera = $camera AND a.stream = $stream AND a.start_ms < $before AND a.expired_ms IS NULL
        ORDER BY a.start_ms LIMIT $limit;
        """;

    /// <summary>A segment's audio was expired in place (D18). A row expired already keeps its first time.</summary>
    public const string ExpireAudio = """
        UPDATE audio SET expired_ms = $expired
        WHERE camera = $camera AND stream = $stream AND start_ms = $start AND expired_ms IS NULL;
        """;

    public const string UpsertDrop = """
        INSERT INTO drops (camera, start_ms, stream, cause, end_ms)
        VALUES ($camera, $start, $stream, $cause, $end)
        ON CONFLICT (camera, start_ms, stream, cause) DO UPDATE SET end_ms = MAX(end_ms, excluded.end_ms);
        """;

    public const string ForgetDrops = "DELETE FROM drops INDEXED BY drops_by_end WHERE end_ms < $before;";
}
