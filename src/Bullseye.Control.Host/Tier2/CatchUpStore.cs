using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>A confirmed track the model in use has not described: what its catch-up job is made from.</summary>
public sealed record CatchUpObject(string Id, string CameraId, DateTimeOffset Start, DateTimeOffset? BestFrame, byte[]? BoxPath);

/// <summary>An hour of a camera the sweep found with footage and no scene of the model in use, due for its moments to be read.</summary>
public sealed record CatchUpHour(string CameraId, DateTimeOffset Hour);

/// <summary>What is left of one module's catch-up, and what can no longer be done (<see cref="CatchUpStore.Count"/>).</summary>
/// <param name="Objects">Tracks still to describe.</param>
/// <param name="Hours">Hours of scenes still to describe.</param>
/// <param name="NoFootage">Tracks and hours given up because neither stream holds their footage.</param>
/// <param name="Failed">Tracks and hours that failed, tried again later.</param>
public sealed record CatchUpCounts(int Objects, int Hours, int NoFootage, int Failed);

/// <summary>
/// What the catch-up reads and remembers in <c>logs.sqlite</c>: the confirmed tracks without a vector of the model in use, and
/// <c>tier2_catchup</c>, the hours with footage and no scene of it and what was given up on, so the sweep starts where it was after a
/// restart and tries nothing for ever. May be used from several threads at once.
/// </summary>
public sealed class CatchUpStore(LogDatabase database, TimeProvider time)
{
    public const string Missing = "missing", Queued = "queued", NoFootage = "no_footage", Failed = "failed", Nothing = "nothing";

    private const string ObjectOwner = "object", HourOwner = "hour";

    private const long HourMs = 3_600_000;

    /// <summary>
    /// A camera's tracks of the labels that started in [<paramref name="from"/>, <paramref name="to"/>), ended before
    /// <paramref name="endedBefore"/>, not weak, with no vector of the model and no job of the module, and not given up on; newest first.
    /// </summary>
    public IReadOnlyList<CatchUpObject> MissingObjects(string module, IReadOnlyList<string> labels, string vectorKind, string model, string version, string camera,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset endedBefore, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT o.id, o.start_ms, o.best_frame_at_ms, o.box_path {MissingFrom}
            ORDER BY o.id DESC LIMIT $limit;
            """;
        Bind(command, module, labels, vectorKind, model, version, camera, from, to, endedBefore);
        command.Parameters.AddWithValue("$limit", limit);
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

    /// <summary>How many tracks <see cref="MissingObjects"/> could still give a camera, those with a job waiting included.</summary>
    public int CountMissingObjects(string module, IReadOnlyList<string> labels, string vectorKind, string model, string version, string camera,
        DateTimeOffset from, DateTimeOffset to, DateTimeOffset endedBefore)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT count(*) {MissingFrom.Replace(NoJob, string.Empty, StringComparison.Ordinal)};";
        Bind(command, module, labels, vectorKind, model, version, camera, from, to, endedBefore);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private const string NoJob = "AND NOT EXISTS (SELECT 1 FROM tier2_jobs j WHERE j.object_id = o.id AND j.module = $module)";

    private const string MissingFrom = $"""
        FROM objects o INDEXED BY objects_by_camera
        WHERE o.camera_id = $camera AND o.id >= $low AND o.id < $high AND o.start_ms >= $from AND o.start_ms < $to
            AND o.source = $source AND o.weak = 0 AND o.end_ms IS NOT NULL AND o.end_ms < $ended
            AND o.label IN (SELECT value FROM json_each($labels))
            AND NOT EXISTS (SELECT 1 FROM embeddings e WHERE e.owner_kind = 'object' AND e.owner_id = o.id AND e.kind = $kind
                AND e.module = $module AND e.model = $model AND e.model_version = $version)
            {NoJob}
            AND NOT EXISTS (SELECT 1 FROM tier2_catchup c WHERE c.module = $module AND c.owner_kind = 'object' AND c.camera_id = o.camera_id
                AND c.owner_id = o.id AND c.model = $model AND c.model_version = $version AND (c.retry_ms IS NULL OR c.retry_ms > $now))
        """;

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

    /// <summary>Forgets what was remembered for any other model: a new model is owed everything again.</summary>
    public int ForgetOtherModels(string module, string model, string version) => Execute(
        "DELETE FROM tier2_catchup WHERE module = $module AND (model <> $model OR model_version <> $version);",
        ("$module", module), ("$model", model), ("$version", version));

    /// <summary>
    /// Makes the camera's remembered hours agree with a look at its footage: <paramref name="wanted"/> are the hours with footage and no scene
    /// of the model. One not known yet is added as missing; one no longer wanted goes, whatever was remembered of it.
    /// </summary>
    public void SetHours(string module, string camera, string model, string version, IReadOnlyCollection<long> wanted)
    {
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        database.Write((connection, transaction) =>
        {
            var known = new HashSet<long>();
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT hour_ms FROM tier2_catchup WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera;";
                read.Parameters.AddWithValue("$module", module);
                read.Parameters.AddWithValue("$camera", camera);
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    known.Add(reader.GetInt64(0));
                }
            }

            var want = new HashSet<long>(wanted);
            using (SqliteCommand delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM tier2_catchup WHERE module = $module AND owner_kind = 'hour' AND camera_id = $camera AND owner_id = $id;";
                delete.Parameters.AddWithValue("$module", module);
                delete.Parameters.AddWithValue("$camera", camera);
                SqliteParameter id = delete.Parameters.Add("$id", SqliteType.Text);
                foreach (long hour in known.Where(hour => !want.Contains(hour)))
                {
                    id.Value = Text(hour);
                    delete.ExecuteNonQuery();
                }
            }

            foreach (long hour in want.Where(hour => !known.Contains(hour)))
            {
                Put(connection, transaction, module, HourOwner, camera, Text(hour), hour, model, version, Missing, null, now);
            }

            return 0;
        });
    }

    /// <summary>The module's hours due for their moments to be read, newest first, at most <paramref name="limit"/>: missing, or whose wait is over.</summary>
    public IReadOnlyList<CatchUpHour> DueHours(string module, IReadOnlyCollection<string> cameras, int limit)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT camera_id, hour_ms FROM tier2_catchup INDEXED BY tier2_catchup_by_hour
            WHERE module = $module AND owner_kind = 'hour' AND camera_id IN (SELECT value FROM json_each($cameras))
                AND (state = 'missing' OR (retry_ms IS NOT NULL AND retry_ms <= $now))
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
            hours.Add(new CatchUpHour(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1))));
        }

        return hours;
    }

    /// <summary>Remembers where an object stands for the model; <paramref name="retry"/> null: not tried again for it.</summary>
    public void MarkObject(string module, string camera, string objectId, DateTimeOffset start, string model, string version, string state, DateTimeOffset? retry) =>
        Mark(module, ObjectOwner, camera, objectId, HourOf(start), model, version, state, retry);

    /// <summary>Remembers where an hour stands for the model.</summary>
    public void MarkHour(string module, string camera, DateTimeOffset hour, string model, string version, string state, DateTimeOffset? retry) =>
        Mark(module, HourOwner, camera, Text(hour.ToUnixTimeMilliseconds()), hour.ToUnixTimeMilliseconds(), model, version, state, retry);

    /// <summary>What is left of the module's catch-up on these cameras, the tracks counted by <paramref name="objects"/>.</summary>
    public CatchUpCounts Count(string module, string model, string version, IReadOnlyCollection<string> cameras, int objects)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                coalesce(sum(owner_kind = 'hour' AND state IN ('missing', 'queued')), 0),
                coalesce(sum(state = 'no_footage'), 0),
                coalesce(sum(state = 'failed'), 0)
            FROM tier2_catchup INDEXED BY tier2_catchup_by_hour
            WHERE module = $module AND model = $model AND model_version = $version AND camera_id IN (SELECT value FROM json_each($cameras));
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras));
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new CatchUpCounts(objects, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    internal static long HourOf(DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return ms - (((ms % HourMs) + HourMs) % HourMs);
    }

    private static string Text(long hour) => hour.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void Mark(string module, string kind, string camera, string owner, long hour, string model, string version, string state, DateTimeOffset? retry)
    {
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        database.Write((connection, transaction) =>
        {
            Put(connection, transaction, module, kind, camera, owner, hour, model, version, state, retry?.ToUnixTimeMilliseconds(), now);
            return 0;
        });
    }

    private static void Put(SqliteConnection connection, SqliteTransaction transaction, string module, string kind, string camera, string owner, long hour,
        string model, string version, string state, long? retry, long now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tier2_catchup (module, owner_kind, camera_id, owner_id, hour_ms, model, model_version, state, retry_ms, at_ms)
            VALUES ($module, $kind, $camera, $owner, $hour, $model, $version, $state, $retry, $now)
            ON CONFLICT (module, owner_kind, camera_id, owner_id) DO UPDATE SET
                model = excluded.model, model_version = excluded.model_version, state = excluded.state, retry_ms = excluded.retry_ms, at_ms = excluded.at_ms;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$hour", hour);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$retry", (object?)retry ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now);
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
