using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// What is kept about each camera's PTZ: the result of its self-test, and the presets Bullseye names (spec rules 1 and 2). Both go with
/// the camera when it is deleted (foreign keys). Nothing here is secret. May be used from several threads at once.
/// </summary>
public sealed class PtzStore(ControlDatabase database)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private const string PresetColumns = "key, kind, name, pan, tilt, zoom, camera_name, last_seen_ms, missing, created_ms";

    /// <summary>The camera's self-test result; null when it has had none, or what was stored cannot be read.</summary>
    public PtzCapabilities? Capabilities(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM ptz_capabilities WHERE camera_id = $id;";
        command.Parameters.AddWithValue("$id", cameraId);
        if (command.ExecuteScalar() is not string text)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PtzCapabilities>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the camera's record. A record with no <see cref="PtzCapabilities.Response"/> keeps the one already kept: the self-test measures none of the
    /// camera's response, and a test run again does not throw the measurement away (1k D8).
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool SaveCapabilities(string cameraId, PtzCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(capabilities);
        return database.Write((connection, transaction) =>
        {
            PtzCapabilities? before = Read(connection, transaction, cameraId);
            if (capabilities.Response is null && before?.Response is { } kept)
            {
                capabilities = capabilities with { Response = kept };
            }

            // What click to move's moves were seen to do is kept too: the test writes its own check of it afterwards.
            if (capabilities.Steps is null && before?.Steps is { } seen)
            {
                capabilities = capabilities with { Steps = seen };
            }

            return Upsert(connection, transaction, cameraId, capabilities);
        });
    }

    /// <summary>
    /// Writes what the camera's node lists, and when it was read, into the camera's record and nothing else, in one write transaction: a test's
    /// results saved at any moment before it are kept as they are. A camera with no record gets an untested one. With <paramref name="onlyIfMissing"/>,
    /// a record that has a node already is left alone.
    /// </summary>
    /// <returns>False when nothing was written: there is no such camera, or the record had a node and <paramref name="onlyIfMissing"/> was set.</returns>
    public bool SaveNode(string cameraId, PtzNodeFacts? node, DateTimeOffset? readAt, bool onlyIfMissing)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
        {
            PtzCapabilities? current = Read(connection, transaction, cameraId);
            if (onlyIfMissing && current?.Node is not null)
            {
                return false;
            }

            return Upsert(connection, transaction, cameraId, (current ?? PtzCapabilities.Untested) with { Node = node, NodeReadAt = readAt });
        });
    }

    /// <summary>
    /// Writes the camera's measured response (1k D8) into its record and nothing else, in one write transaction, as <see cref="SaveNode"/> does. A camera with
    /// no record gets an untested one.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool SaveResponse(string cameraId, Domain.Autotrack.PtzResponse response)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(response);
        return database.Write((connection, transaction) =>
            Upsert(connection, transaction, cameraId, (Read(connection, transaction, cameraId) ?? PtzCapabilities.Untested) with { Response = response }));
    }

    /// <summary>
    /// Writes what click to move's moves were seen to do (2026-11-15) into the camera's record and nothing else, as <see cref="SaveResponse"/> does; null removes
    /// it. A camera with no record gets an untested one.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool SaveSteps(string cameraId, PtzStepsRecord? steps)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
            Upsert(connection, transaction, cameraId, (Read(connection, transaction, cameraId) ?? PtzCapabilities.Untested) with { Steps = steps }));
    }

    private static PtzCapabilities? Read(SqliteConnection connection, SqliteTransaction transaction, string cameraId)
    {
        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT json FROM ptz_capabilities WHERE camera_id = $id;";
        read.Parameters.AddWithValue("$id", cameraId);
        return read.ExecuteScalar() is string text ? Parse(text) : null;
    }

    private static bool Upsert(SqliteConnection connection, SqliteTransaction transaction, string cameraId, PtzCapabilities record)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO ptz_capabilities (camera_id, json, tested_ms)
            SELECT $id, $json, $tested WHERE EXISTS (SELECT 1 FROM cameras WHERE id = $id)
            ON CONFLICT (camera_id) DO UPDATE SET json = excluded.json, tested_ms = excluded.tested_ms;
            """;
        command.Parameters.AddWithValue("$id", cameraId);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(record, Json));
        command.Parameters.AddWithValue("$tested", record.TestedAt?.ToUnixTimeMilliseconds() ?? 0);
        return command.ExecuteNonQuery() > 0;
    }

    private static PtzCapabilities? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<PtzCapabilities>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public IReadOnlyList<StoredPreset> Presets(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var presets = new List<StoredPreset>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {PresetColumns} FROM ptz_presets WHERE camera_id = $id ORDER BY key;";
        command.Parameters.AddWithValue("$id", cameraId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            presets.Add(Read(reader));
        }

        return presets;
    }

    public StoredPreset? Find(string cameraId, string key) => Presets(cameraId).FirstOrDefault(preset => preset.Key == key);

    /// <summary>Inserts or replaces each preset, in one transaction.</summary>
    public void Save(string cameraId, IEnumerable<StoredPreset> presets)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(presets);
        StoredPreset[] list = [.. presets];
        if (list.Length == 0)
        {
            return;
        }

        database.Write<bool>((connection, transaction) =>
        {
            foreach (StoredPreset preset in list)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO ptz_presets (camera_id, key, kind, name, pan, tilt, zoom, camera_name, last_seen_ms, missing, created_ms)
                    SELECT $id, $key, $kind, $name, $pan, $tilt, $zoom, $cameraName, $lastSeen, $missing, $created
                    WHERE EXISTS (SELECT 1 FROM cameras WHERE id = $id)
                    ON CONFLICT (camera_id, key) DO UPDATE SET
                        kind = excluded.kind, name = excluded.name, pan = excluded.pan, tilt = excluded.tilt, zoom = excluded.zoom,
                        camera_name = excluded.camera_name, last_seen_ms = excluded.last_seen_ms, missing = excluded.missing;
                    """;
                command.Parameters.AddWithValue("$id", cameraId);
                command.Parameters.AddWithValue("$key", preset.Key);
                command.Parameters.AddWithValue("$kind", preset.Kind == PtzPresetKind.Camera ? "camera" : "position");
                command.Parameters.AddWithValue("$name", preset.Name);
                command.Parameters.AddWithValue("$pan", (object?)preset.Position?.Pan ?? DBNull.Value);
                command.Parameters.AddWithValue("$tilt", (object?)preset.Position?.Tilt ?? DBNull.Value);
                command.Parameters.AddWithValue("$zoom", (object?)preset.Position?.Zoom ?? DBNull.Value);
                command.Parameters.AddWithValue("$cameraName", (object?)preset.CameraName ?? DBNull.Value);
                command.Parameters.AddWithValue("$lastSeen", preset.LastSeen is { } seen ? seen.ToUnixTimeMilliseconds() : DBNull.Value);
                command.Parameters.AddWithValue("$missing", preset.Missing ? 1 : 0);
                command.Parameters.AddWithValue("$created", preset.Created.ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
            }

            return true;
        });
    }

    /// <summary>Renames in Bullseye. Never touches the camera. False when there is no such preset.</summary>
    public bool Rename(string cameraId, string key, string name)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE ptz_presets SET name = $name WHERE camera_id = $id AND key = $key;";
            command.Parameters.AddWithValue("$id", cameraId);
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$name", name);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>Forgets a preset in Bullseye. False when there is no such preset.</summary>
    public bool Delete(string cameraId, string key)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM ptz_presets WHERE camera_id = $id AND key = $key;";
            command.Parameters.AddWithValue("$id", cameraId);
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteNonQuery() > 0;
        });
    }

    private static StoredPreset Read(SqliteDataReader reader)
    {
        double? Real(int index) => reader.IsDBNull(index) ? null : reader.GetDouble(index);
        PtzPoint? position = Real(3) is null && Real(4) is null && Real(5) is null ? null : new PtzPoint(Real(3), Real(4), Real(5));
        return new StoredPreset(
            reader.GetString(0),
            reader.GetString(1) == "position" ? PtzPresetKind.Position : PtzPresetKind.Camera,
            reader.GetString(2),
            position,
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
            reader.GetInt64(8) != 0,
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)));
    }
}
