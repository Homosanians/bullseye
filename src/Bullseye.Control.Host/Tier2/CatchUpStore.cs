using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>A confirmed track the model in use has not described: what its catch-up job is made from.</summary>
public sealed record CatchUpObject(string Id, string CameraId, DateTimeOffset Start, DateTimeOffset? BestFrame, byte[]? BoxPath);

/// <summary>An hour of a camera with something left to describe: its tracks, its scene slots, or both.</summary>
public sealed record CatchUpHour(string CameraId, DateTimeOffset Hour, int TracksLeft, bool ScenesDue);

/// <summary>What one look found of an hour: tracks and scene slots in all, and those the model in use has not described.</summary>
public readonly record struct CatchUpHourFacts(int Tracks, int TracksLeft, int Slots, int SlotsLeft);

/// <summary>What is left of one module's catch-up, and what can no longer be done (<see cref="CatchUpStore.Count"/>).</summary>
/// <param name="Objects">Tracks still to describe.</param>
/// <param name="Hours">Hours with scenes still to describe.</param>
/// <param name="NoFootage">Tracks and hours given up because neither stream holds their footage.</param>
/// <param name="Failed">Tracks and hours that failed or gave nothing, to be tried again later.</param>
public sealed record CatchUpCounts(int Objects, int Hours, int NoFootage, int Failed);

/// <summary>
/// What the catch-up remembers in <c>logs.sqlite</c>, <c>tier2_catchup</c>: per camera, a small summary of the hours with something the model
/// in use has not described (kept by the sweep, read by the search's "Not searched" and the status, so neither walks the objects), and the
/// tracks given up on. It starts where it was after a restart and tries nothing for ever. May be used from several threads at once.
/// </summary>
public sealed class CatchUpStore(LogDatabase database, TimeProvider time)
{
    public const string Missing = "missing", Queued = "queued", NoFootage = "no_footage", Failed = "failed", Nothing = "nothing", None = "none";

    private const string ObjectOwner = "object", HourOwner = "hour";

    private const long HourMs = 3_600_000;

    // The index is named, here and below: left to choose, SQLite takes the one that starts with the module, and reads all the module's vectors
    // once for each track.
    private const string HasVector = """
        EXISTS (SELECT 1 FROM embeddings e INDEXED BY embeddings_by_owner WHERE e.owner_kind = 'object' AND e.owner_id = o.id AND e.kind = $kind
            AND e.module = $module AND e.model = $model AND e.model_version = $version)
        """;

    private const string GivenUp = """
        EXISTS (SELECT 1 FROM tier2_catchup c WHERE c.module = $module AND c.owner_kind = 'object' AND c.camera_id = o.camera_id
            AND c.owner_id = o.id AND c.model = $model AND c.model_version = $version AND (c.retry_ms IS NULL OR c.retry_ms > $now))
        """;

    private const string Tracks = """
        FROM objects o INDEXED BY objects_by_camera
        WHERE o.camera_id = $camera AND o.id >= $low AND o.id < $high AND o.start_ms >= $from AND o.start_ms < $to
            AND o.source = $source AND o.weak = 0 AND o.end_ms IS NOT NULL AND o.end_ms < $ended
            AND o.label IN (SELECT value FROM json_each($labels))
        """;

    internal const string TrackHoursSql = $"""
        SELECT o.start_ms / 3600000, count(*), sum(NOT {HasVector} AND NOT {GivenUp})
        {Tracks}
        GROUP BY o.start_ms / 3600000;
        """;

    internal const string MissingObjectsSql = $"""
        SELECT o.id, o.start_ms, o.best_frame_at_ms, o.box_path {Tracks}
            AND NOT {HasVector} AND NOT {GivenUp}
            AND NOT EXISTS (SELECT 1 FROM tier2_jobs j WHERE j.object_id = o.id AND j.module = $module)
        ORDER BY o.id DESC LIMIT $limit;
        """;

    internal const string SubReadObjectsSql = $"""
        SELECT o.id, o.start_ms, o.best_frame_at_ms, o.box_path FROM objects o
        WHERE o.id IN (SELECT owner_id FROM embeddings INDEXED BY embeddings_from_sub
                WHERE module = $module AND stream = 'sub' AND owner_kind = 'object' AND kind = $kind AND model = $model AND model_version = $version)
            AND o.camera_id = $camera
            AND NOT EXISTS (SELECT 1 FROM embeddings e INDEXED BY embeddings_by_owner WHERE e.owner_kind = 'object' AND e.owner_id = o.id AND e.kind = $kind AND e.module = $module
                AND e.model = $model AND e.model_version = $version AND coalesce(e.stream, 'main') <> 'sub')
            AND NOT {GivenUp}
            AND NOT EXISTS (SELECT 1 FROM tier2_jobs j WHERE j.object_id = o.id AND j.module = $module)
        ORDER BY o.id DESC LIMIT $limit;
        """;

    /// <summary>
    /// Per hour of the range, a camera's tracks of the labels that ended before <paramref name="endedBefore"/>, and how many of them have no
    /// vector of the model and are not given up on.
    /// </summary>
    public Dictionary<long, (int Tracks, int Left)> TrackHours(string module, IReadOnlyList<string> labels, string vectorKind, string model, string version, string camera,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset endedBefore)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = TrackHoursSql;
        Bind(command, module, labels, vectorKind, model, version, camera, from, to, endedBefore);
        using SqliteDataReader reader = command.ExecuteReader();
        var hours = new Dictionary<long, (int, int)>();
        while (reader.Read())
        {
            hours[reader.GetInt64(0) * HourMs] = (reader.GetInt32(1), reader.GetInt32(2));
        }

        return hours;
    }

    /// <summary>The tracks of the range to queue: no vector of the model, no job of the module, not given up on; newest first.</summary>
    public IReadOnlyList<CatchUpObject> MissingObjects(string module, IReadOnlyList<string> labels, string vectorKind, string model, string version, string camera,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset endedBefore, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = MissingObjectsSql;
        Bind(command, module, labels, vectorKind, model, version, camera, from, to, endedBefore);
        command.Parameters.AddWithValue("$limit", limit);
        return ReadObjects(command, camera);
    }

    /// <summary>
    /// Tracks of a camera whose vectors of the model were all read from the sub stream, and that are not given up on: they are read again
    /// from the main stream where it holds them. Newest first.
    /// </summary>
    public IReadOnlyList<CatchUpObject> SubReadObjects(string module, string vectorKind, string model, string version, string camera, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = SubReadObjectsSql;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", vectorKind);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$limit", limit);
        return ReadObjects(command, camera);
    }

    /// <summary>Forgets what was remembered for any other model: a new model is owed everything again. True when anything went.</summary>
    public bool ForgetOtherModels(string module, string model, string version) => Execute(
        "DELETE FROM tier2_catchup WHERE module = $module AND (model <> $model OR model_version <> $version);",
        ("$module", module), ("$model", model), ("$version", version)) > 0;

    /// <summary>Whether the summary holds any hour of the camera.</summary>
    public bool HasHours(string module, string camera)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM tier2_catchup WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera);";
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$camera", camera);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>
    /// Makes the camera's summary agree with a look at [<paramref name="from"/>, now): an hour with nothing left goes, one with something is
    /// written, and what was remembered of its scenes stays while slots are left. Without <paramref name="scenesKnown"/> (the media core did
    /// not answer) its scene figures stay as they were. Hours before <paramref name="floor"/> go: their vectors would not be kept.
    /// </summary>
    public void SaveHours(string module, string camera, string model, string version, DateTimeOffset floor, DateTimeOffset from,
        IReadOnlyDictionary<long, CatchUpHourFacts> facts, bool scenesKnown)
    {
        long now = time.GetUtcNow().ToUnixTimeMilliseconds(), first = HourOf(from);
        database.Write((connection, transaction) =>
        {
            var known = new Dictionary<long, (string State, long? Retry, int Slots, int SlotsLeft)>();
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = """
                    SELECT hour_ms, state, retry_ms, slots, slots_left FROM tier2_catchup
                    WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera;
                    """;
                read.Parameters.AddWithValue("$module", module);
                read.Parameters.AddWithValue("$camera", camera);
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    known[reader.GetInt64(0)] = (reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.GetInt32(3), reader.GetInt32(4));
                }
            }

            foreach ((long hour, (string state, long? retry, int slots, int slotsLeft)) in known)
            {
                bool gone = hour < HourOf(floor) || (hour >= first && !facts.ContainsKey(hour) && (scenesKnown || slotsLeft == 0));
                if (gone)
                {
                    Delete(connection, transaction, module, camera, hour);
                }
                else if (hour >= first && !facts.ContainsKey(hour))
                {
                    PutHour(connection, transaction, module, camera, hour, model, version, state, retry, new CatchUpHourFacts(0, 0, slots, slotsLeft), now);
                }
            }

            foreach ((long hour, CatchUpHourFacts seen) in facts)
            {
                bool had = known.TryGetValue(hour, out var held);
                CatchUpHourFacts fact = scenesKnown || !had ? seen : seen with { Slots = held.Slots, SlotsLeft = held.SlotsLeft };
                if (fact.TracksLeft == 0 && fact.SlotsLeft == 0)
                {
                    Delete(connection, transaction, module, camera, hour);
                    continue;
                }

                (string state, long? retry) = fact.SlotsLeft == 0 ? (None, null)
                    : had && held.State != None ? (held.State, held.Retry)
                    : (Missing, (long?)null);
                PutHour(connection, transaction, module, camera, hour, model, version, state, retry, fact, now);
            }

            return 0;
        });
    }

    /// <summary>The module's hours with work due, newest first, at most <paramref name="limit"/>: tracks left, or scene slots missing or whose wait is over.</summary>
    public IReadOnlyList<CatchUpHour> DueHours(string module, IReadOnlyCollection<string> cameras, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT camera_id, hour_ms, tracks_left, slots_left > 0 AND (state = 'missing' OR (retry_ms IS NOT NULL AND retry_ms <= $now))
            FROM tier2_catchup INDEXED BY tier2_catchup_by_hour
            WHERE module = $module AND owner_kind = 'hour' AND camera_id IN (SELECT value FROM json_each($cameras))
                AND (tracks_left > 0 OR (slots_left > 0 AND (state = 'missing' OR (retry_ms IS NOT NULL AND retry_ms <= $now))))
            ORDER BY hour_ms DESC, camera_id LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        var hours = new List<CatchUpHour>();
        while (reader.Read())
        {
            hours.Add(new CatchUpHour(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), reader.GetInt32(2), reader.GetInt64(3) != 0));
        }

        return hours;
    }

    /// <summary>
    /// The hours of these cameras in [<paramref name="from"/>, <paramref name="to"/>] the model has really not described: half or more of their
    /// tracks, or of their scene slots still to be read. What was given up on (no footage, failed, nothing to say) is not "not described yet".
    /// </summary>
    public IReadOnlyList<(string Camera, long Hour)> NotDescribed(string module, string model, string version, IReadOnlyCollection<string> cameras, DateTimeOffset from, DateTimeOffset to)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT camera_id, hour_ms FROM tier2_catchup INDEXED BY tier2_catchup_by_hour
            WHERE module = $module AND owner_kind = 'hour' AND hour_ms > $first AND hour_ms <= $last
                AND model = $model AND model_version = $version AND camera_id IN (SELECT value FROM json_each($cameras))
                AND ((tracks > 0 AND tracks_left * 2 >= tracks) OR (slots > 0 AND slots_left * 2 >= slots AND state IN ('missing', 'queued')));
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$first", from.ToUnixTimeMilliseconds() - HourMs);
        command.Parameters.AddWithValue("$last", to.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        using SqliteDataReader reader = command.ExecuteReader();
        var hours = new List<(string, long)>();
        while (reader.Read())
        {
            hours.Add((reader.GetString(0), reader.GetInt64(1)));
        }

        return hours;
    }

    /// <summary>Remembers where a track stands for the model; <paramref name="retry"/> null: not tried again for it.</summary>
    public void MarkObject(string module, string camera, string objectId, DateTimeOffset start, string model, string version, string state, DateTimeOffset? retry)
    {
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO tier2_catchup (module, owner_kind, camera_id, owner_id, hour_ms, model, model_version, state, retry_ms, at_ms)
                VALUES ($module, 'object', $camera, $owner, $hour, $model, $version, $state, $retry, $now)
                ON CONFLICT (module, owner_kind, camera_id, owner_id) DO UPDATE SET
                    hour_ms = excluded.hour_ms, model = excluded.model, model_version = excluded.model_version,
                    state = excluded.state, retry_ms = excluded.retry_ms, at_ms = excluded.at_ms;
                """;
            command.Parameters.AddWithValue("$module", module);
            command.Parameters.AddWithValue("$camera", camera);
            command.Parameters.AddWithValue("$owner", objectId);
            command.Parameters.AddWithValue("$hour", HourOf(start));
            command.Parameters.AddWithValue("$model", model);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$retry", retry is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Remembers where an hour's scene slots stand.</summary>
    public void MarkHour(string module, string camera, DateTimeOffset hour, string state, DateTimeOffset? retry) => Execute(
        "UPDATE tier2_catchup SET state = $state, retry_ms = $retry, at_ms = $now WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera AND owner_id = $owner;",
        ("$state", state), ("$retry", retry is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value), ("$now", time.GetUtcNow().ToUnixTimeMilliseconds()),
        ("$module", module), ("$camera", camera), ("$owner", Text(hour.ToUnixTimeMilliseconds())));

    /// <summary>No track of the hour is left to queue, until the next look says otherwise.</summary>
    public void TracksQueued(string module, string camera, DateTimeOffset hour) => Execute(
        "UPDATE tier2_catchup SET tracks_left = 0 WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera AND owner_id = $owner;",
        ("$module", module), ("$camera", camera), ("$owner", Text(hour.ToUnixTimeMilliseconds())));

    /// <summary>What is left of the module's catch-up on these cameras, from the summary alone.</summary>
    public CatchUpCounts Count(string module, string model, string version, IReadOnlyCollection<string> cameras)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                coalesce(sum(CASE WHEN owner_kind = 'hour' THEN tracks_left ELSE 0 END), 0),
                coalesce(sum(owner_kind = 'hour' AND slots_left > 0 AND state IN ('missing', 'queued')), 0),
                coalesce(sum(state = 'no_footage'), 0),
                coalesce(sum(state IN ('failed', 'nothing')), 0)
            FROM tier2_catchup INDEXED BY tier2_catchup_by_hour
            WHERE module = $module AND model = $model AND model_version = $version AND camera_id IN (SELECT value FROM json_each($cameras));
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new CatchUpCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3));
    }

    internal static long HourOf(DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return ms - (((ms % HourMs) + HourMs) % HourMs);
    }

    private static string Text(long hour) => hour.ToString(CultureInfo.InvariantCulture);

    private static List<CatchUpObject> ReadObjects(SqliteCommand command, string camera)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        var found = new List<CatchUpObject>();
        while (reader.Read())
        {
            found.Add(new CatchUpObject(
                reader.GetString(0),
                camera,
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.IsDBNull(3) ? null : (byte[])reader[3]));
        }

        return found;
    }

    private void Bind(SqliteCommand command, string module, IReadOnlyList<string> labels, string vectorKind, string model, string version, string camera,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset endedBefore)
    {
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$low", GlobalIds.Prefix(from));
        command.Parameters.AddWithValue("$high", GlobalIds.Prefix(to.AddMilliseconds(1)));
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
        command.Parameters.AddWithValue("$ended", endedBefore.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$labels", JsonSerializer.Serialize(labels));
        command.Parameters.AddWithValue("$kind", vectorKind);
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
    }

    private static void Delete(SqliteConnection connection, SqliteTransaction transaction, string module, string camera, long hour)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM tier2_catchup WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera AND owner_id = $owner;";
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$owner", Text(hour));
        command.ExecuteNonQuery();
    }

    private static void PutHour(SqliteConnection connection, SqliteTransaction transaction, string module, string camera, long hour, string model, string version,
        string state, long? retry, CatchUpHourFacts facts, long now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO tier2_catchup (module, owner_kind, camera_id, owner_id, hour_ms, model, model_version, state, retry_ms, at_ms, tracks, tracks_left, slots, slots_left)
            VALUES ($module, '{HourOwner}', $camera, $owner, $hour, $model, $version, $state, $retry, $now, $tracks, $tracksLeft, $slots, $slotsLeft)
            ON CONFLICT (module, owner_kind, camera_id, owner_id) DO UPDATE SET
                model = excluded.model, model_version = excluded.model_version, state = excluded.state, retry_ms = excluded.retry_ms, at_ms = excluded.at_ms,
                tracks = excluded.tracks, tracks_left = excluded.tracks_left, slots = excluded.slots, slots_left = excluded.slots_left;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$owner", Text(hour));
        command.Parameters.AddWithValue("$hour", hour);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$retry", (object?)retry ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$tracks", facts.Tracks);
        command.Parameters.AddWithValue("$tracksLeft", facts.TracksLeft);
        command.Parameters.AddWithValue("$slots", facts.Slots);
        command.Parameters.AddWithValue("$slotsLeft", facts.SlotsLeft);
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
}
