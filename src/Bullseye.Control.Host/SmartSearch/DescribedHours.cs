using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// The hours the model in use has really not described, from what is stored, for a search's "Not searched": whatever
/// text vectors happen to be cached, and however far the vector index reaches. An hour of a camera is not described when
/// <list type="bullet">
/// <item>at least half of the module's ended, confirmed tracks that started in it have no vector of the model; or</item>
/// <item>no scene of the model touches it, while a scene of another model does, or the catch-up found footage there with no scene at all.</item>
/// </list>
/// One read serves every search for <see cref="Kept"/>, so the list costs a search nothing and never asks the media core.
/// </summary>
public sealed class DescribedHours(LogDatabase database, string module, IReadOnlyList<string> labels, string vectorKind, TimeProvider time)
{
    /// <summary>How long one read of the stored rows answers.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromSeconds(30);

    private const long HourMs = 3_600_000;

    private readonly Lock _gate = new();
    private (string Model, string Version, DateTimeOffset At, IReadOnlySet<(string Camera, long Hour)> Hours)? _held;

    /// <summary>The module whose hours these are.</summary>
    public string Module { get; } = module;

    /// <summary>The hours of these cameras not described by the model and version that meet [<paramref name="from"/>, <paramref name="to"/>].</summary>
    public IEnumerable<(string Camera, long Hour)> In(string model, string version, IReadOnlySet<string> cameras, DateTimeOffset from, DateTimeOffset to)
    {
        long first = from.ToUnixTimeMilliseconds() - HourMs, last = to.ToUnixTimeMilliseconds();
        return Read(model, version).Where(hour => cameras.Contains(hour.Camera) && hour.Hour > first && hour.Hour <= last);
    }

    private IReadOnlySet<(string Camera, long Hour)> Read(string model, string version)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            if (_held is { } held && held.Model == model && held.Version == version && now - held.At < Kept)
            {
                return held.Hours;
            }
        }

        var hours = new HashSet<(string Camera, long Hour)>();
        using SqliteConnection connection = database.Connect();
        Objects(connection, model, version, hours);
        Scenes(connection, model, version, hours);
        lock (_gate)
        {
            _held = (model, version, now, hours);
        }

        return hours;
    }

    private void Objects(SqliteConnection connection, string model, string version, HashSet<(string Camera, long Hour)> hours)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT o.camera_id, o.start_ms / 3600000, count(*),
                sum(NOT EXISTS (SELECT 1 FROM embeddings e WHERE e.owner_kind = 'object' AND e.owner_id = o.id AND e.kind = $kind
                    AND e.module = $module AND e.model = $model AND e.model_version = $version))
            FROM objects o
            WHERE o.source = $source AND o.weak = 0 AND o.end_ms IS NOT NULL AND o.label IN (SELECT value FROM json_each($labels))
            GROUP BY o.camera_id, o.start_ms / 3600000;
            """;
        command.Parameters.AddWithValue("$kind", vectorKind);
        command.Parameters.AddWithValue("$module", Module);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
        command.Parameters.AddWithValue("$labels", JsonSerializer.Serialize(labels));
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetInt64(3) * 2 >= reader.GetInt64(2))
            {
                hours.Add((reader.GetString(0), reader.GetInt64(1) * HourMs));
            }
        }
    }

    private void Scenes(SqliteConnection connection, string model, string version, HashSet<(string Camera, long Hour)> hours)
    {
        var described = new HashSet<(string Camera, long Hour)>();
        var others = new HashSet<(string Camera, long Hour)>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT camera_id, from_ms, to_ms, model, model_version FROM smart_search_scenes;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                HashSet<(string Camera, long Hour)> into = reader.GetString(3) == model && reader.GetString(4) == version ? described : others;
                string camera = reader.GetString(0);
                long last = reader.GetInt64(2);
                for (long hour = reader.GetInt64(1) / HourMs * HourMs; hour <= last; hour += HourMs)
                {
                    into.Add((camera, hour));
                }
            }
        }

        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT camera_id, hour_ms FROM tier2_catchup WHERE module = $module AND owner_kind = 'hour' AND model = $model AND model_version = $version;";
            command.Parameters.AddWithValue("$module", Module);
            command.Parameters.AddWithValue("$model", model);
            command.Parameters.AddWithValue("$version", version);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                others.Add((reader.GetString(0), reader.GetInt64(1)));
            }
        }

        hours.UnionWith(others.Where(hour => !described.Contains(hour)));
    }
}
