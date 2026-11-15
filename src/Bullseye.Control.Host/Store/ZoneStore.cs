using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Hosting;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Each camera's zones (1d D9), in the order they were saved. A camera's list is only ever replaced whole, in one transaction, by a
/// list <see cref="ZoneRules"/> has checked. A camera's removal deletes its zones (<see cref="CameraStore.Delete"/>). Zones are places
///: a save never makes, changes or removes a filter or a rule, and a filter that names a zone removed later matches
/// nothing through it until a zone of that id or name is drawn again. Nothing here is secret. May be used from several threads at once.
/// </summary>
public sealed class ZoneStore(ControlDatabase database, TimeProvider time, ILogger logger)
{
    private readonly ILogger _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    private const string Columns = "id, name, kind, points, labels, schedule, min_box_height, color";

    /// <summary>The camera's zones, oldest saved first; empty for a camera with none or no such camera. A row that cannot be read is left out, with a warning that names it.</summary>
    public IReadOnlyList<Zone> List(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        return List(connection, null, cameraId);
    }

    private List<Zone> List(SqliteConnection connection, SqliteTransaction? transaction, string cameraId)
    {
        var zones = new List<Zone>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM zones WHERE camera_id = $camera ORDER BY rowid;";
        command.Parameters.AddWithValue("$camera", cameraId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Read(reader) is { } zone)
            {
                zones.Add(zone);
            }
            else
            {
                ControlLog.ZoneUnreadable(_logger, cameraId, reader.GetString(0));
            }
        }

        return zones;
    }

    /// <summary>The ids of the camera's zones, for <see cref="ZoneRules.Check"/>.</summary>
    public IReadOnlyCollection<string> Ids(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM zones WHERE camera_id = $camera;";
        command.Parameters.AddWithValue("$camera", cameraId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// Replaces the camera's whole list with <paramref name="zones"/>, in one transaction: either the new list is kept, or the old one
    /// stays as it was.
    /// </summary>
    /// <returns>False when there is no such camera (it may have been removed a moment ago); nothing is written then.</returns>
    public bool Replace(string cameraId, IReadOnlyList<Zone> zones)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(zones);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        bool replaced = database.Write((connection, transaction) =>
        {
            using (SqliteCommand exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT 1 FROM cameras WHERE id = $camera;";
                exists.Parameters.AddWithValue("$camera", cameraId);
                if (exists.ExecuteScalar() is null)
                {
                    return false;
                }
            }

            using (SqliteCommand clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM zones WHERE camera_id = $camera;";
                clear.Parameters.AddWithValue("$camera", cameraId);
                clear.ExecuteNonQuery();
            }

            foreach (Zone zone in zones)
            {
                Insert(connection, transaction, cameraId, zone, now);
            }

            return true;
        });

        // After the commit, outside the writer lock.
        if (replaced)
        {
            Changed?.Invoke(cameraId);
        }

        return replaced;
    }

    /// <summary>Raised with the camera's id when its list was replaced, after the commit, on the saving thread. A handler only takes note.</summary>
    public event Action<string>? Changed;

    /// <summary>Raises <see cref="Changed"/> for a camera whose zones were rewritten by another writer (<see cref="ZonePointsMigration"/>).</summary>
    internal void Announce(string cameraId) => Changed?.Invoke(cameraId);

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, string cameraId, Zone zone, long now)
    {
        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO zones (id, camera_id, name, kind, points, labels, schedule, min_box_height, color, updated_ms)
            VALUES ($id, $camera, $name, $kind, $points, $labels, $schedule, $min, $color, $updated);
            """;
        insert.Parameters.AddWithValue("$id", zone.Id);
        insert.Parameters.AddWithValue("$camera", cameraId);
        insert.Parameters.AddWithValue("$name", zone.Name);
        insert.Parameters.AddWithValue("$kind", ZoneRules.NameOf(zone.Kind));
        insert.Parameters.AddWithValue("$points", PointsText(zone.Points));
        insert.Parameters.AddWithValue("$labels", JsonSerializer.Serialize(zone.Labels));
        insert.Parameters.AddWithValue("$schedule", zone.Schedule is { } schedule ? JsonSerializer.Serialize(schedule.Days) : DBNull.Value);
        insert.Parameters.AddWithValue("$min", zone.MinBoxHeight is { } min ? min : DBNull.Value);
        insert.Parameters.AddWithValue("$color", zone.Color);
        insert.Parameters.AddWithValue("$updated", now);
        insert.ExecuteNonQuery();
    }

    /// <summary>Rewrites one zone's points, inside a caller's transaction: the zone keeps its id, name, kind and place in the list.</summary>
    internal static void SetPoints(SqliteConnection connection, SqliteTransaction transaction, string zoneId, IReadOnlyList<ZonePoint> points, long now)
    {
        using SqliteCommand update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE zones SET points = $points, updated_ms = $updated WHERE id = $id;";
        update.Parameters.AddWithValue("$id", zoneId);
        update.Parameters.AddWithValue("$points", PointsText(points));
        update.Parameters.AddWithValue("$updated", now);
        update.ExecuteNonQuery();
    }

    /// <summary>Every camera's zones as kept, with the camera's id; for <see cref="ZonePointsMigration"/>.</summary>
    internal static IReadOnlyList<(string CameraId, Zone Zone)> All(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var all = new List<(string, Zone)>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns}, camera_id FROM zones ORDER BY rowid;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Read(reader) is { } zone)
            {
                all.Add((reader.GetString(8), zone));
            }
        }

        return all;
    }

    /// <summary>The points as the column holds them: <c>[[x,y],…]</c>, numbers written so they read back the same.</summary>
    private static string PointsText(IReadOnlyList<ZonePoint> points) =>
        "[" + string.Join(',', points.Select(point => string.Create(CultureInfo.InvariantCulture, $"[{point.X:R},{point.Y:R}]"))) + "]";

    private static Zone? Read(SqliteDataReader reader)
    {
        try
        {
            if (!ZoneRules.TryParseKind(reader.GetString(2), out ZoneKind kind))
            {
                return null;
            }

            double[][]? points = JsonSerializer.Deserialize<double[][]>(reader.GetString(3));
            string[]? labels = JsonSerializer.Deserialize<string[]>(reader.GetString(4));
            WeekSchedule? schedule = null;
            if (!reader.IsDBNull(5) && !WeekSchedule.TryParse(JsonSerializer.Deserialize<string[]>(reader.GetString(5)), out schedule))
            {
                return null;
            }

            if (points is null || labels is null || points.Any(point => point is not { Length: 2 }))
            {
                return null;
            }

            return new Zone(
                reader.GetString(0),
                reader.GetString(1),
                kind,
                [.. points.Select(point => new ZonePoint(point[0], point[1]))],
                labels,
                schedule,
                reader.IsDBNull(6) ? null : reader.GetDouble(6),
                reader.GetString(7));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
