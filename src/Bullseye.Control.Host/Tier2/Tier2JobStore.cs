using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>One job of the tier-2 queue: an object's window for one module, of one class, with its attempts so far.</summary>
public sealed record Tier2QueuedJob(
    string Id,
    string? ObjectId,
    string CameraId,
    string Module,
    string Klass,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<DateTimeOffset> Moments,
    string State,
    int Attempts,
    string? ReindexId,
    DateTimeOffset NotBefore,
    DateTimeOffset Enqueued,
    DateTimeOffset? StartedFrom = null,
    string? PartModel = null,
    string? PartModelVersion = null);

/// <summary>A job to add: <see cref="Tier2JobStore.EnqueueAll"/>.</summary>
public sealed record Tier2NewJob(
    string? ObjectId,
    string CameraId,
    string Module,
    string Klass,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<DateTimeOffset> Moments,
    string? ReindexId = null)
{
    /// <summary>
    /// Milliseconds added to the job's enqueue time: the scheduler takes the earlier first, so jobs added together go in this order and
    /// not by their windows (the catch-up's newest hours first).
    /// </summary>
    public int Turn { get; init; }
}

/// <summary>What waits, per camera, module and class: how many, and since when the oldest.</summary>
public sealed record Tier2BacklogRow(string CameraId, string Module, string Klass, int Count, DateTimeOffset Oldest);

/// <summary>One hour of one camera's and module's tier-2 work: seconds spent and the jobs skipped, by reason.</summary>
public sealed record Tier2UsageRow(DateTimeOffset Hour, string CameraId, string Module, double AcceleratorSeconds, double WallSeconds, IReadOnlyDictionary<string, int> Skipped);

/// <summary>
/// The persistent tier-2 queue: <c>tier2_jobs</c> and <c>tier2_usage</c> in <c>logs.sqlite</c>, with the objects it serves, so
/// it survives a restart of the control host and of the AI host, and the events purge removes an object's jobs with it. Skipped work is
/// counted per hour, camera and module in <c>tier2_usage.skipped</c> (never silent). May be used from several threads.
/// </summary>
public sealed class Tier2JobStore(LogDatabase database, TimeProvider time)
{
    /// <summary>A job is run at most this many times; a failure after the last is counted <see cref="Failed"/> and the job dropped.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The longest the AI host waits for footage not yet written (<c>RecordedRead.wait_ms</c>): a window ending later is held until then.</summary>
    public static readonly TimeSpan ReadWait = TimeSpan.FromSeconds(10);

    /// <summary>How long the usage hours are kept: today's and yesterday's, and the night between, for the Intelligence page.</summary>
    public static readonly TimeSpan UsageKept = TimeSpan.FromHours(48);

    /// <summary>The skipped reasons counted.</summary>
    public const string FootageGone = "footage_gone";

    public const string Failed = "failed";

    public const string ModuleOff = "module_off";

    public const string Invalid = "invalid";

    /// <summary>The job's camera was deleted: nothing of it can be read any more. Cancelled, not failed.</summary>
    public const string CameraGone = "camera_gone";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string InsertColumns = "id, object_id, camera_id, module, klass, from_ms, to_ms, moments, state, attempts, reindex_id, not_before_ms, enqueued_ms";

    private const string Columns = InsertColumns + ", started_from_ms, part_model, part_model_version";

    /// <summary>What <see cref="Ready"/> reads.</summary>
    // A re-index of weeks holds more than a hundred thousand jobs, and this is asked before every one of them. So it never reads the
    // queue: it jumps through the index from one module, class and camera to the next, and takes the first job of each that may start.
    // Jobs queued together (a re-index run's) share their enqueue time: among them the earliest window goes first, so a run's scene
    // moments are read in time order, then the id.
    internal const string ReadyQuery = """
        WITH RECURSIVE groups (module, klass, camera_id) AS (
            SELECT module, klass, camera_id FROM (SELECT module, klass, camera_id FROM tier2_jobs INDEXED BY tier2_jobs_turn ORDER BY module, klass, camera_id LIMIT 1)
            UNION ALL
            SELECT next.module, next.klass, next.camera_id FROM groups g JOIN tier2_jobs next ON next.id = coalesce(
                (SELECT id FROM tier2_jobs INDEXED BY tier2_jobs_turn WHERE module = g.module AND klass = g.klass AND camera_id > g.camera_id ORDER BY camera_id LIMIT 1),
                (SELECT id FROM tier2_jobs INDEXED BY tier2_jobs_turn WHERE module = g.module AND klass > g.klass ORDER BY klass LIMIT 1),
                (SELECT id FROM tier2_jobs INDEXED BY tier2_jobs_turn WHERE module > g.module ORDER BY module LIMIT 1)))
        SELECT job.id, job.camera_id, job.module, job.klass, job.enqueued_ms FROM groups g JOIN tier2_jobs job ON job.id = (
            SELECT id FROM tier2_jobs INDEXED BY tier2_jobs_turn
            WHERE module = g.module AND klass = g.klass AND camera_id = g.camera_id AND state IN ('queued', 'held') AND not_before_ms <= $now
            ORDER BY enqueued_ms, from_ms, id LIMIT 1);
        """;

    /// <summary>What <see cref="LatestLiveScene"/> reads.</summary>
    // The live classes by name, not "any but the two backfills": so the index leads past a long re-index instead of through it.
    internal static readonly string LatestLiveSceneQuery =
        $"SELECT coalesce(max(from_ms), -1) FROM tier2_jobs INDEXED BY tier2_jobs_turn WHERE module = $module AND klass IN ({string.Join(", ", Tier2Classes.InOrder.Where(klass => !Tier2Classes.IsBackfill(klass)).Select(klass => $"'{klass}'"))}) AND camera_id = $camera AND object_id IS NULL;";

    /// <summary>
    /// Adds a job. A window that ends ahead of now waits until <c>to - </c><see cref="ReadWait"/> (not before), so the AI host's read
    /// waits at most that long and the job is not tried early and counted failed.
    /// </summary>
    public Tier2QueuedJob Enqueue(string? objectId, string cameraId, string module, string klass, DateTimeOffset from, DateTimeOffset to, IReadOnlyList<DateTimeOffset>? moments = null, string? reindexId = null) =>
        EnqueueAll([new Tier2NewJob(objectId, cameraId, module, klass, from, to, moments ?? [], reindexId)])[0];

    /// <summary>Adds jobs in one transaction (a re-index run's objects), each as <see cref="Enqueue"/> would.</summary>
    public IReadOnlyList<Tier2QueuedJob> EnqueueAll(IReadOnlyList<Tier2NewJob> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        DateTimeOffset now = time.GetUtcNow();
        var made = new List<Tier2QueuedJob>(jobs.Count);
        foreach (Tier2NewJob each in jobs)
        {
            ArgumentException.ThrowIfNullOrEmpty(each.CameraId);
            ArgumentException.ThrowIfNullOrEmpty(each.Module);
            if (Tier2Classes.Rank(each.Klass) == Tier2Classes.InOrder.Count)
            {
                throw new ArgumentException("The class is one of Tier2Classes.", nameof(jobs));
            }

            if (each.To <= each.From)
            {
                throw new ArgumentException("The window ends after it starts.", nameof(jobs));
            }

            DateTimeOffset notBefore = each.To - ReadWait > now ? each.To - ReadWait : DateTimeOffset.FromUnixTimeMilliseconds(0);
            made.Add(new Tier2QueuedJob(
                GlobalIds.New(now, Random), each.ObjectId, each.CameraId, each.Module, each.Klass, each.From, each.To, each.Moments, "queued", 0, each.ReindexId, notBefore, now.AddMilliseconds(each.Turn)));
        }

        if (made.Count == 0)
        {
            return made;
        }

        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO tier2_jobs ({InsertColumns}) VALUES ($id, $object, $camera, $module, $klass, $from, $to, $moments, 'queued', 0, $reindex, $notBefore, $enqueued);";
            foreach (Tier2QueuedJob job in made)
            {
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$id", job.Id);
                command.Parameters.AddWithValue("$object", (object?)job.ObjectId ?? DBNull.Value);
                command.Parameters.AddWithValue("$camera", job.CameraId);
                command.Parameters.AddWithValue("$module", job.Module);
                command.Parameters.AddWithValue("$klass", job.Klass);
                command.Parameters.AddWithValue("$from", job.From.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$to", job.To.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$moments", JsonSerializer.Serialize(job.Moments.Select(moment => moment.ToUnixTimeMilliseconds())));
                command.Parameters.AddWithValue("$reindex", (object?)job.ReindexId ?? DBNull.Value);
                command.Parameters.AddWithValue("$notBefore", job.NotBefore.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$enqueued", job.Enqueued.ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
            }

            return 0;
        });
        return made;
    }

    /// <summary>True while the job is in the queue: a cancelled re-index removes its jobs, running ones too, and their answers are let go.</summary>
    public bool Exists(string id) => Scalar("SELECT EXISTS (SELECT 1 FROM tier2_jobs WHERE id = $id);", ("$id", id)) == 1;

    /// <summary>How many jobs of a re-index run are left, running ones included.</summary>
    public int CountOfRun(string reindexId) => (int)Scalar("SELECT count(*) FROM tier2_jobs WHERE reindex_id = $id;", ("$id", reindexId));

    /// <summary>The cameras a re-index run still has jobs of: what its grant, issued again, may read.</summary>
    public IReadOnlyList<string> CamerasOfRun(string reindexId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT camera_id FROM tier2_jobs WHERE reindex_id = $id ORDER BY camera_id;";
        command.Parameters.AddWithValue("$id", reindexId);
        using SqliteDataReader reader = command.ExecuteReader();
        var cameras = new List<string>();
        while (reader.Read())
        {
            cameras.Add(reader.GetString(0));
        }

        return cameras;
    }

    /// <summary>Removes every job of a re-index run, running ones too (a cancel); returns how many.</summary>
    public int DeleteRun(string reindexId) => Execute("DELETE FROM tier2_jobs WHERE reindex_id = $id;", ("$id", reindexId));

    /// <summary>
    /// At the start: jobs that were running when the process stopped are queued again, their attempt not counted; so are jobs an older release marked
    /// held for the hourly cap, removed with it.
    /// </summary>
    public int RequeueRunning() => Execute("UPDATE tier2_jobs SET state = 'queued' WHERE state IN ('running', 'held');");

    /// <summary>
    /// The jobs the scheduler may choose from now: per camera, module and class, the one with the earliest enqueue time among those
    /// queued (or held by an older release) whose not-before has come, and of those the earliest window. The scheduler orders by class,
    /// module use and enqueue time, so within one group it would pick that job first anyway; later jobs of the group are offered once it
    /// has left the queue.
    /// </summary>
    public IReadOnlyList<Tier2Candidate> Ready()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = ReadyQuery;
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        var ready = new List<Tier2Candidate>();
        while (reader.Read())
        {
            ready.Add(new Tier2Candidate(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))));
        }

        return ready;
    }

    /// <summary>How many jobs of the module and class wait or run.</summary>
    public int CountOf(string module, string klass) =>
        (int)Scalar("SELECT count(*) FROM tier2_jobs WHERE module = $module AND klass = $klass;", ("$module", module), ("$klass", klass));

    /// <summary>The cameras that have a job of the module and class waiting or running.</summary>
    public IReadOnlySet<string> CamerasWith(string module, string klass)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT camera_id FROM tier2_jobs WHERE module = $module AND klass = $klass;";
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$klass", klass);
        using SqliteDataReader reader = command.ExecuteReader();
        var cameras = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            cameras.Add(reader.GetString(0));
        }

        return cameras;
    }

    /// <summary>How many of the module's scene jobs of the class on the camera, with moments in [from, to), wait or run.</summary>
    public int ScenesLeft(string module, string klass, string cameraId, DateTimeOffset from, DateTimeOffset to) => (int)Scalar(
        "SELECT count(*) FROM tier2_jobs WHERE module = $module AND klass = $klass AND camera_id = $camera AND object_id IS NULL AND from_ms >= $from AND from_ms < $to;",
        ("$module", module), ("$klass", klass), ("$camera", cameraId), ("$from", from.ToUnixTimeMilliseconds()), ("$to", to.ToUnixTimeMilliseconds()));

    /// <summary>Removes the waiting and running jobs of a class on the cameras not named; returns how many.</summary>
    public int DeleteOutside(string klass, IReadOnlyCollection<string> cameras) => Execute(
        "DELETE FROM tier2_jobs WHERE klass = $klass AND camera_id NOT IN (SELECT value FROM json_each($cameras));",
        ("$klass", klass), ("$cameras", JsonSerializer.Serialize(cameras)));

    /// <summary>
    /// A job that got part of its window done goes on from <paramref name="from"/>. It keeps where it first started and the detector model its first done part
    /// ran on (<paramref name="model"/>, none when the answer named none).
    /// </summary>
    public void MoveStart(string id, DateTimeOffset from, string model = "", string modelVersion = "") =>
        Execute(
            """
            UPDATE tier2_jobs SET started_from_ms = coalesce(started_from_ms, from_ms), from_ms = $from,
                part_model = CASE WHEN part_model IS NULL AND $model <> '' THEN $model ELSE part_model END,
                part_model_version = CASE WHEN part_model IS NULL AND $model <> '' THEN $version ELSE part_model_version END
            WHERE id = $id AND to_ms > $from;
            """,
            ("$id", id), ("$from", from.ToUnixTimeMilliseconds()), ("$model", model), ("$version", modelVersion));

    /// <summary>Keeps the detector model a job's first done part ran on, before that part is stored; one kept already stays, and none named keeps none.</summary>
    public void NotePartModel(string id, string model, string modelVersion) =>
        Execute(
            "UPDATE tier2_jobs SET part_model = $model, part_model_version = $version WHERE id = $id AND part_model IS NULL AND $model <> '';",
            ("$id", id), ("$model", model), ("$version", modelVersion));

    /// <summary>A job whose done part is let go: it goes again from where it first started, with no done part and no model of its own.</summary>
    public void Restart(string id) =>
        Execute(
            "UPDATE tier2_jobs SET from_ms = coalesce(started_from_ms, from_ms), started_from_ms = NULL, part_model = NULL, part_model_version = NULL WHERE id = $id;",
            ("$id", id));

    /// <summary>True while any job waits or runs.</summary>
    public bool Any() => Scalar("SELECT EXISTS (SELECT 1 FROM tier2_jobs);") == 1;

    /// <summary>
    /// The latest moment of a live scene job (no object, not a re-index's or the catch-up's) of the module on the camera still queued or running; null when
    /// there is none (a re-index's walk stops before it, across restarts).
    /// </summary>
    public DateTimeOffset? LatestLiveScene(string cameraId, string module)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(module);
        long latest = Scalar(
            LatestLiveSceneQuery,
            ("$camera", cameraId), ("$module", module));
        return latest < 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(latest);
    }

    /// <summary>Marks a job running and returns it; null when it is gone (purged meanwhile).</summary>
    public Tier2QueuedJob? Claim(string id) =>
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE tier2_jobs SET state = 'running' WHERE id = $id AND state <> 'running' RETURNING {Columns};";
            command.Parameters.AddWithValue("$id", id);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? ReadJob(reader) : null;
        });

    /// <summary>A job that ended with what it was for (done, or nothing to read): removed.</summary>
    public void Complete(string id) => Execute("DELETE FROM tier2_jobs WHERE id = $id;", ("$id", id));

    /// <summary>
    /// Puts a job back. When <paramref name="countAttempt"/>, the attempt counts: after <see cref="MaxAttempts"/> the job is dropped and
    /// counted <see cref="Failed"/>, and false is returned. A refusal worth asking again (busy) and a link that was down count nothing.
    /// </summary>
    public bool Retry(Tier2QueuedJob job, bool countAttempt, DateTimeOffset? notBefore = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (countAttempt && job.Attempts + 1 >= MaxAttempts)
        {
            Drop(job, Failed);
            return false;
        }

        Execute(
            "UPDATE tier2_jobs SET state = 'queued', attempts = attempts + $count, not_before_ms = max(not_before_ms, $notBefore) WHERE id = $id;",
            ("$id", job.Id),
            ("$count", countAttempt ? 1 : 0),
            ("$notBefore", (notBefore ?? DateTimeOffset.FromUnixTimeMilliseconds(0)).ToUnixTimeMilliseconds()));
        return true;
    }

    /// <summary>Removes a job that will not run and counts it under <paramref name="reason"/> for its camera and module, this hour.</summary>
    public void Drop(Tier2QueuedJob job, string reason)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        database.Write((connection, transaction) =>
        {
            using (SqliteCommand delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM tier2_jobs WHERE id = $id;";
                delete.Parameters.AddWithValue("$id", job.Id);
                delete.ExecuteNonQuery();
            }

            AddUsage(connection, transaction, job.CameraId, job.Module, 0, 0, reason);
            return 0;
        });
    }

    /// <summary>Adds a finished job's seconds to this hour's row of its camera and module.</summary>
    public void RecordUsage(string cameraId, string module, double acceleratorSeconds, double wallSeconds) =>
        database.Write((connection, transaction) =>
        {
            AddUsage(connection, transaction, cameraId, module, acceleratorSeconds, wallSeconds, null);
            return 0;
        });

    /// <summary>The backlog: per camera, module and class, how many wait (running ones included) and the oldest's enqueue time.</summary>
    public IReadOnlyList<Tier2BacklogRow> Backlog()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT camera_id, module, klass, count(*), min(enqueued_ms) FROM tier2_jobs
            GROUP BY camera_id, module, klass ORDER BY camera_id, module, klass;
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<Tier2BacklogRow>();
        while (reader.Read())
        {
            rows.Add(new Tier2BacklogRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))));
        }

        return rows;
    }

    /// <summary>The usage hours from <paramref name="since"/> on (by the hour each starts), oldest first.</summary>
    public IReadOnlyList<Tier2UsageRow> Usage(DateTimeOffset since)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT hour_ms, camera_id, module, accelerator_s, wall_s, skipped FROM tier2_usage WHERE hour_ms >= $since ORDER BY hour_ms, camera_id, module;";
        command.Parameters.AddWithValue("$since", HourOf(since));
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<Tier2UsageRow>();
        while (reader.Read())
        {
            var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
            if (JsonNode.Parse(reader.GetString(5)) is JsonObject counts)
            {
                foreach ((string reason, JsonNode? count) in counts)
                {
                    skipped[reason] = count?.GetValue<int>() ?? 0;
                }
            }

            rows.Add(new Tier2UsageRow(DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)), reader.GetString(1), reader.GetString(2), reader.GetDouble(3), reader.GetDouble(4), skipped));
        }

        return rows;
    }

    /// <summary>Deletes the usage hours older than <see cref="UsageKept"/>; returns how many.</summary>
    public int SweepUsage() => Execute("DELETE FROM tier2_usage WHERE hour_ms < $before;", ("$before", HourOf(time.GetUtcNow() - UsageKept)));

    private static long HourOf(DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return ms - (((ms % 3_600_000) + 3_600_000) % 3_600_000);
    }

    private void AddUsage(SqliteConnection connection, SqliteTransaction transaction, string cameraId, string module, double accelerator, double wall, string? skipped)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tier2_usage (hour_ms, camera_id, module, accelerator_s, wall_s, skipped)
            VALUES ($hour, $camera, $module, $accelerator, $wall, CASE WHEN $reason IS NULL THEN '{}' ELSE json_object($reason, 1) END)
            ON CONFLICT (hour_ms, camera_id, module) DO UPDATE SET
                accelerator_s = accelerator_s + excluded.accelerator_s,
                wall_s = wall_s + excluded.wall_s,
                skipped = CASE WHEN $reason IS NULL THEN skipped
                    ELSE json_set(skipped, '$."' || $reason || '"', coalesce(json_extract(skipped, '$."' || $reason || '"'), 0) + 1) END;
            """;
        command.Parameters.AddWithValue("$hour", HourOf(time.GetUtcNow()));
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$accelerator", accelerator);
        command.Parameters.AddWithValue("$wall", wall);
        command.Parameters.AddWithValue("$reason", (object?)skipped ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private int Execute(string sql, params (string Name, object Value)[] parameters) =>
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach ((string name, object value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return command.ExecuteNonQuery();
        });

    private long Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Tier2QueuedJob ReadJob(SqliteDataReader reader)
    {
        long[] moments = JsonSerializer.Deserialize<long[]>(reader.GetString(7)) ?? [];
        return new Tier2QueuedJob(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
            [.. moments.Select(DateTimeOffset.FromUnixTimeMilliseconds)],
            reader.GetString(8),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(11)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(12)),
            reader.IsDBNull(13) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(13)),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15));
    }
}
