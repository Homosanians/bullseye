using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// What a module's handling of privacy mask changes last did on a camera: the masks' revision and polygons it handled, how many answers
/// were stored since with masks it had not handled (<paramref name="Dirty"/>), and the re-index run it queued last. A camera with no row
/// was handled with no masks.
/// </summary>
public sealed record MaskChangeState(string Revision, IReadOnlyList<IReadOnlyList<ZonePoint>> Masks, long Dirty, string? RunId)
{
    public static MaskChangeState None { get; } = new(string.Empty, [], 0, null);
}

/// <summary>
/// <c>mask_changes</c> in <c>logs.sqlite</c> (1g Task 11): <see cref="MaskChangeState"/> per module and camera, kept across restarts.
/// May be used from several threads at once.
/// </summary>
/// <param name="module">The module whose handling this is, by its manifest id (core code never names one).</param>
public sealed class MaskChangeStore(LogDatabase database, string module)
{
    private readonly string _module = string.IsNullOrEmpty(module) ? throw new ArgumentException("A module id is needed.", nameof(module)) : module;

    /// <summary>Every camera's state.</summary>
    public IReadOnlyDictionary<string, MaskChangeState> All()
    {
        var all = new Dictionary<string, MaskChangeState>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT camera_id, revision, masks, dirty, run_id FROM mask_changes WHERE module = $module;";
        command.Parameters.AddWithValue("$module", _module);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            all[reader.GetString(0)] = new MaskChangeState(reader.GetString(1), MasksOf(reader.GetString(2)), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4));
        }

        return all;
    }

    /// <summary>Counts an answer stored with masks the camera's handling has not handled; returns the camera's count now.</summary>
    public long MarkDirty(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO mask_changes (module, camera_id, dirty) VALUES ($module, $camera, 1)
                ON CONFLICT (module, camera_id) DO UPDATE SET dirty = dirty + 1
                RETURNING dirty;
                """;
            command.Parameters.AddWithValue("$module", _module);
            command.Parameters.AddWithValue("$camera", cameraId);
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    /// <summary>
    /// Records a handled change: the masks and their revision, and the run queued last. The dirty count goes back to 0 only when it is still
    /// <paramref name="dirtySeen"/>, the count the handling began with: an answer marked meanwhile keeps it. Returns the count now.
    /// </summary>
    public long Handled(string cameraId, string revision, IReadOnlyList<IReadOnlyList<ZonePoint>> masks, string? runId, long dirtySeen)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(masks);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO mask_changes (module, camera_id, revision, masks, dirty, run_id) VALUES ($module, $camera, $revision, $masks, 0, $run)
                ON CONFLICT (module, camera_id) DO UPDATE SET revision = excluded.revision, masks = excluded.masks, run_id = excluded.run_id,
                    dirty = CASE WHEN dirty = $seen THEN 0 ELSE dirty END
                RETURNING dirty;
                """;
            command.Parameters.AddWithValue("$module", _module);
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$revision", revision);
            command.Parameters.AddWithValue("$masks", JsonSerializer.Serialize(masks.Select(mask => mask.Select(point => new[] { point.X, point.Y }))));
            command.Parameters.AddWithValue("$run", (object?)runId ?? DBNull.Value);
            command.Parameters.AddWithValue("$seen", dirtySeen);
            return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    private static IReadOnlyList<IReadOnlyList<ZonePoint>> MasksOf(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<double[][][]>(json) is { } masks
                ? [.. masks.Select(mask => (IReadOnlyList<ZonePoint>)[.. mask.Where(point => point.Length == 2).Select(point => new ZonePoint(point[0], point[1]))])]
                : [];
        }
        catch (JsonException)
        {
            // Unreadable: taken as no masks, so every mask the camera has is handled as changed.
            return [];
        }
    }
}
