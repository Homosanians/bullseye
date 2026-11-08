using Bullseye.Control.Domain.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The cameras' sub-to-main offsets (1f Task 8): <c>camera_stream_offsets</c> in the control database, one row per camera, the last
/// measurement and its drift from the one before. The core's, never a module's (<c>ModuleTableRules</c>).
/// </summary>
public sealed class StreamOffsetStore(ControlDatabase database)
{
    public StreamOffsetRecord? Find(string cameraId)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT offset_ms, measured_ms, drift_ms FROM camera_stream_offsets WHERE camera_id = $camera;";
        command.Parameters.AddWithValue("$camera", cameraId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new StreamOffsetRecord(
                cameraId,
                TimeSpan.FromMilliseconds(reader.GetInt64(0)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.IsDBNull(2) ? null : TimeSpan.FromMilliseconds(reader.GetInt64(2)))
            : null;
    }

    /// <summary>Replaces the camera's row. Refused (false) for a camera that is not configured: one removed while its job ran.</summary>
    public bool Put(StreamOffsetRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO camera_stream_offsets (camera_id, offset_ms, measured_ms, drift_ms)
                SELECT $camera, $offset, $measured, $drift WHERE EXISTS (SELECT 1 FROM cameras WHERE id = $camera)
                ON CONFLICT (camera_id) DO UPDATE SET offset_ms = excluded.offset_ms, measured_ms = excluded.measured_ms, drift_ms = excluded.drift_ms;
                """;
            command.Parameters.AddWithValue("$camera", record.CameraId);
            command.Parameters.AddWithValue("$offset", (long)Math.Round(record.Offset.TotalMilliseconds));
            command.Parameters.AddWithValue("$measured", record.Measured.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$drift", record.Drift is { } drift ? (long)Math.Round(drift.TotalMilliseconds) : DBNull.Value);
            return command.ExecuteNonQuery() > 0;
        });
    }
}
