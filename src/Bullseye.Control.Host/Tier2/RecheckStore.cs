using System.Text.Json;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>A span of a camera's frames the detector had no time for, waiting for its second look.</summary>
/// <param name="CutBefore">Nothing before it may be read with it: a PTZ camera was away just before.</param>
/// <param name="CutAfter">Nothing after it may be read with it: a PTZ camera left right after.</param>
/// <param name="Away">Skipped while a PTZ camera was away: looked at again as away frames, its zones paused.</param>
public sealed record SkippedSpan(long Id, string CameraId, DateTimeOffset From, DateTimeOffset To, int Frames, bool CutBefore = false, bool CutAfter = false, bool Away = false);

/// <summary>
/// Where the second look stands: what waits, and what came of it so far. <paramref name="Added"/>: the moments that ever began to wait (a span joined
/// to the one before is not a new one); <paramref name="Oldest"/>: when the oldest waiting moment began; <paramref name="Since"/>: since when the counts
/// run (null: counted before the box dated them); <paramref name="Parked"/>: the spans kept after their second look failed, waiting for nothing.
/// </summary>
public sealed record RecheckStatus(
    int Waiting, double WaitingSeconds, int Looked, int Found, int FootageGone, int TooMany, int Failed, int Added = 0, DateTimeOffset? Oldest = null, DateTimeOffset? Since = null, int Parked = 0);

/// <summary>
/// What the second look at skipped frames remembers in <c>logs.sqlite</c> (<c>detection.recheck_skipped</c>): each camera's spans, joined as they come and kept across a
/// restart, at most <see cref="MaxPerCamera"/> a camera with the oldest let go and counted; and how many came to what, since the first count (kept in
/// <c>meta</c>). May be used from several threads at once.
/// </summary>
public sealed class RecheckStore(LogDatabase database, TimeProvider? time = null)
{
    /// <summary>The <c>meta</c> key that holds when the first count was made, in Unix ms.</summary>
    public const string SinceKey = "recheck_counts_since";

    private SpansRead? _spans;

    /// <summary>
    /// The most spans a camera keeps: months of a busy camera's would otherwise wait for footage long gone. Past it the oldest span skipped while away goes
    /// first, and a span at home only when no away span is left: away frames never push out home ones.
    /// </summary>
    public const int MaxPerCamera = 1000;

    /// <summary>Spans this close together are one: as the AI host joins frames, so spans cut by its restart or a closed link join again.</summary>
    public static readonly TimeSpan JoinWithin = TimeSpan.FromSeconds(5);

    /// <summary>The longest span kept as one: what one job reads.</summary>
    public static readonly TimeSpan LongestSpan = TimeSpan.FromSeconds(30);

    /// <summary>What became of a span.</summary>
    public const string Looked = "looked", Found = "found", FootageGone = "footage_gone", TooMany = "too_many", Failed = "failed";

    /// <summary>A moment that began to wait: counted beside the outcomes, so the System page can set what comes in against what is looked at.</summary>
    public const string Added = "added";

    /// <summary>
    /// Keeps a span: joined to the camera's newest waiting one when they meet, stay within <see cref="LongestSpan"/>, no PTZ trip lies between them and
    /// both were skipped at home or both away (<paramref name="away"/>).
    /// </summary>
    public void Add(string camera, DateTimeOffset from, DateTimeOffset to, int frames, bool cutBefore = false, bool cutAfter = false, bool away = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(camera);
        long start = from.ToUnixTimeMilliseconds(), end = Math.Max(start, to.ToUnixTimeMilliseconds());
        database.Write((connection, transaction) =>
        {
            long? id = null, heldFrom = null, heldTo = null;
            bool heldCut = false, heldAway = false;
            using (SqliteCommand read = Command(connection, transaction, "SELECT id, from_ms, to_ms, cut_after, away FROM skipped_spans WHERE camera_id = $camera AND job_id IS NULL AND parked = 0 ORDER BY to_ms DESC LIMIT 1;", ("$camera", camera)))
            using (SqliteDataReader reader = read.ExecuteReader())
            {
                if (reader.Read())
                {
                    (id, heldFrom, heldTo, heldCut, heldAway) = (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3) != 0, reader.GetInt64(4) != 0);
                }
            }

            // Two away spans of one trip join as two home spans do; an away span never joins a home one.
            bool cut = away ? heldAway != away : cutBefore || heldCut || heldAway;
            if (id is { } row && !cut && start - heldTo!.Value <= (long)JoinWithin.TotalMilliseconds && end >= heldFrom!.Value
                && Math.Max(end, heldTo.Value) - Math.Min(start, heldFrom.Value) <= (long)LongestSpan.TotalMilliseconds)
            {
                Run(connection, transaction, "UPDATE skipped_spans SET from_ms = min(from_ms, $from), to_ms = max(to_ms, $to), frames = frames + $frames, cut_after = $cutAfter WHERE id = $id;",
                    ("$from", start), ("$to", end), ("$frames", frames), ("$cutAfter", cutAfter ? 1 : 0), ("$id", row));
                return 0;
            }

            Run(connection, transaction, "INSERT INTO skipped_spans (camera_id, from_ms, to_ms, frames, cut_before, cut_after, away) VALUES ($camera, $from, $to, $frames, $cutBefore, $cutAfter, $away);",
                ("$camera", camera), ("$from", start), ("$to", end), ("$frames", frames), ("$cutBefore", cutBefore ? 1 : 0), ("$cutAfter", cutAfter ? 1 : 0), ("$away", away ? 1 : 0));
            AddCount(connection, transaction, camera, Added, 1);

            // Past the most, parked spans go first: they were counted failed already, so are not counted again.
            const string Over = "max(0, (SELECT count(*) FROM skipped_spans WHERE camera_id = $camera) - $most)";
            Run(connection, transaction, $"""
                DELETE FROM skipped_spans WHERE id IN (
                    SELECT id FROM skipped_spans WHERE camera_id = $camera AND parked = 1 ORDER BY to_ms LIMIT {Over});
                """, ("$camera", camera), ("$most", MaxPerCamera));
            int gone = Run(connection, transaction, $"""
                DELETE FROM skipped_spans WHERE id IN (
                    SELECT id FROM skipped_spans WHERE camera_id = $camera AND job_id IS NULL ORDER BY away DESC, to_ms LIMIT {Over});
                """, ("$camera", camera), ("$most", MaxPerCamera));
            AddCount(connection, transaction, camera, TooMany, gone);
            return 0;
        });
    }

    /// <summary>
    /// The spans of the cameras that wait for a job and ended before <paramref name="endedBefore"/>: those skipped at home first, then those skipped while a PTZ
    /// camera was away, newest first in each.
    /// </summary>
    public IReadOnlyList<SkippedSpan> Due(IReadOnlyCollection<string> cameras, DateTimeOffset endedBefore, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = Command(connection, null, """
            SELECT id, camera_id, from_ms, to_ms, frames, cut_before, cut_after, away FROM skipped_spans
            WHERE job_id IS NULL AND parked = 0 AND to_ms < $before AND camera_id IN (SELECT value FROM json_each($cameras))
            ORDER BY away, to_ms DESC, id DESC LIMIT $limit;
            """, ("$before", endedBefore.ToUnixTimeMilliseconds()), ("$cameras", JsonSerializer.Serialize(cameras)), ("$limit", limit));
        using SqliteDataReader reader = command.ExecuteReader();
        var spans = new List<SkippedSpan>();
        while (reader.Read())
        {
            spans.Add(new SkippedSpan(reader.GetInt64(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)), reader.GetInt32(4),
                reader.GetInt64(5) != 0, reader.GetInt64(6) != 0, reader.GetInt64(7) != 0));
        }

        return spans;
    }

    /// <summary>Whether the job's span was skipped while its PTZ camera was away; false for a job with none.</summary>
    public bool Away(string jobId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = Command(connection, null, "SELECT away FROM skipped_spans WHERE job_id = $job LIMIT 1;", ("$job", jobId));
        return command.ExecuteScalar() is long away && away != 0;
    }

    /// <summary>The span now has its job in the queue.</summary>
    public void Queued(long span, string jobId) => Execute("UPDATE skipped_spans SET job_id = $job WHERE id = $id;", ("$job", jobId), ("$id", span));

    /// <summary>
    /// The job left the queue, counted under <paramref name="outcome"/>. Looked at, or its footage gone: its span is done with and goes, that job's
    /// alone, by its id. <see cref="Failed"/> (its attempts used up for a real reason, such as a decode error): the span is kept, counted and parked, never
    /// lost and never queued again for ever; it goes first when the camera is full. Nothing, and no count, for a job that has no span any more: settling
    /// twice changes nothing.
    /// </summary>
    public void Settled(string jobId, string camera, string outcome) =>
        database.Write((connection, transaction) =>
        {
            string settle = outcome == Failed
                ? "UPDATE skipped_spans SET job_id = NULL, parked = 1 WHERE job_id = $job;"
                : "DELETE FROM skipped_spans WHERE job_id = $job;";
            if (Run(connection, transaction, settle, ("$job", jobId)) > 0)
            {
                AddCount(connection, transaction, camera, outcome, 1);
            }

            return 0;
        });

    /// <summary>Adds to a camera's count.</summary>
    public void Count(string camera, string outcome, int count) =>
        database.Write((connection, transaction) =>
        {
            AddCount(connection, transaction, camera, outcome, count);
            return 0;
        });

    /// <summary>Forgets the spans of every camera not named (its option went off, or the camera did), and frees spans whose job has left the queue.</summary>
    public void Tidy(IReadOnlyCollection<string> cameras) =>
        database.Write((connection, transaction) =>
        {
            Run(connection, transaction, "DELETE FROM skipped_spans WHERE camera_id NOT IN (SELECT value FROM json_each($cameras));", ("$cameras", JsonSerializer.Serialize(cameras)));
            Run(connection, transaction, "UPDATE skipped_spans SET job_id = NULL WHERE job_id IS NOT NULL AND job_id NOT IN (SELECT id FROM tier2_jobs);");
            return 0;
        });

    /// <summary>Whether any span is kept: an indexed look, all a box with the option off pays.</summary>
    public bool Any()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = Command(connection, null, "SELECT EXISTS (SELECT 1 FROM skipped_spans);");
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>What waits and what came of it, over every camera.</summary>
    public RecheckStatus Status() => Status(TimeSpan.Zero);

    /// <summary>
    /// What waits and what came of it, the waiting spans as read at most <paramref name="spansMaxAge"/> ago: reading them scans every camera's
    /// spans, which a caller every few seconds (the System page's sampler) need not pay each time. The counts are always read: a small table.
    /// </summary>
    public RecheckStatus Status(TimeSpan spansMaxAge)
    {
        using SqliteConnection connection = database.Connect();
        DateTimeOffset readAt = (time ?? TimeProvider.System).GetUtcNow();
        SpansRead? spans = Volatile.Read(ref _spans);
        if (spans is null || spansMaxAge <= TimeSpan.Zero || readAt - spans.At >= spansMaxAge || readAt < spans.At)
        {
            // A parked span waits for nothing: it is kept and counted failed, apart from what waits.
            using SqliteCommand command = Command(connection, null, """
                SELECT coalesce(sum(parked = 0), 0), coalesce(sum(CASE WHEN parked = 0 THEN to_ms - from_ms END), 0), min(CASE WHEN parked = 0 THEN from_ms END),
                    coalesce(sum(parked), 0)
                FROM skipped_spans;
                """);
            using SqliteDataReader reader = command.ExecuteReader();
            reader.Read();
            spans = new SpansRead(readAt, reader.GetInt32(0), reader.GetInt64(1) / 1000.0, reader.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), reader.GetInt32(3));
            Volatile.Write(ref _spans, spans);
        }

        (_, int waiting, double seconds, DateTimeOffset? oldest, int parked) = spans;

        DateTimeOffset? since = null;
        using (SqliteCommand command = Command(connection, null, "SELECT value FROM meta WHERE key = $key;", ("$key", SinceKey)))
        {
            if (command.ExecuteScalar() is string value && long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long ms))
            {
                since = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        using (SqliteCommand command = Command(connection, null, "SELECT outcome, sum(count) FROM recheck_counts GROUP BY outcome;"))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        int Of(string outcome) => counts.GetValueOrDefault(outcome);
        return new RecheckStatus(waiting, seconds, Of(Looked), Of(Found), Of(FootageGone), Of(TooMany), Of(Failed), Of(Added), oldest, since, parked);
    }

    /// <summary>Takes back from a camera's count what was let go after it was counted; never below none.</summary>
    public void Uncount(string camera, string outcome, int count) =>
        database.Write((connection, transaction) =>
        {
            if (count > 0)
            {
                Run(connection, transaction, "UPDATE recheck_counts SET count = max(0, count - $count) WHERE camera_id = $camera AND outcome = $outcome;",
                    ("$camera", camera), ("$outcome", outcome), ("$count", count));
            }

            return 0;
        });

    private void AddCount(SqliteConnection connection, SqliteTransaction transaction, string camera, string outcome, int count)
    {
        if (count > 0)
        {
            // The first count ever dates them all; counts kept before the box dated them leave the date unknown rather than wrong.
            Run(connection, transaction, "INSERT OR IGNORE INTO meta (key, value) SELECT $key, $now WHERE NOT EXISTS (SELECT 1 FROM recheck_counts);",
                ("$key", SinceKey), ("$now", (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Run(connection, transaction, """
                INSERT INTO recheck_counts (camera_id, outcome, count) VALUES ($camera, $outcome, $count)
                ON CONFLICT (camera_id, outcome) DO UPDATE SET count = count + excluded.count;
                """, ("$camera", camera), ("$outcome", outcome), ("$count", count));
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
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

    private static int Run(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters) => database.Write((connection, transaction) => Run(connection, transaction, sql, parameters));

    /// <summary>The waiting spans as last read: when, how many, their seconds of footage and when the oldest began.</summary>
    private sealed record SpansRead(DateTimeOffset At, int Waiting, double Seconds, DateTimeOffset? Oldest, int Parked);
}
