using System.Security.Cryptography;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// A span of one camera's picture that one vector describes (1g D9): from the moment it was made until the last moment a still
/// picture extended it (D8). <paramref name="MaskRevision"/> is the privacy masks' revision the frame was masked with, empty for none;
/// <paramref name="CostMs"/> the job's wall time.
/// </summary>
public sealed record Scene(
    string Id,
    string CameraId,
    DateTimeOffset From,
    DateTimeOffset To,
    string Trigger,
    string? EventId,
    string MaskRevision,
    long CostMs,
    string Model,
    string ModelVersion,
    DateTimeOffset Created);

/// <summary>
/// Smart search's scenes, <c>smart_search_scenes</c> in <c>logs.sqlite</c> (1g Task 5, D9), each with its vector in <c>embeddings</c>
/// (owner kind <c>scene</c>, kind <c>image</c>). A scene and its vector are written and deleted together, in one transaction. Scenes
/// go when their footage goes or after the module's <c>vector_days</c> setting (<see cref="SceneSweep"/>), and with the module's data. May
/// be used from several threads at once.
/// </summary>
/// <param name="module">The module whose scenes these are, by its manifest id: the one whose manifest declares <c>scenes</c> (D7). Core
/// code never names a module; its id comes from its manifest.</param>
public sealed class SceneStore(LogDatabase database, TimeProvider time, string module)
{
    /// <summary>The module whose scenes these are: its vectors carry it, so its data delete takes them.</summary>
    public string Module { get; } = string.IsNullOrEmpty(module) ? throw new ArgumentException("A module id is needed.", nameof(module)) : module;

    /// <summary>The embedding kind of a scene's vector and of an object's image vector.</summary>
    public const string VectorKind = "image";

    private const string Columns = "id, camera_id, from_ms, to_ms, trigger, event_id, mask_revision, cost_ms, model, model_version, created_ms";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>A new scene id: a global id (1d D30) that sorts by when it was made.</summary>
    public string NewId() => GlobalIds.New(time.GetUtcNow(), Random);

    /// <summary>Adds a scene and its vector, both or neither. False when a scene of that id is already there: nothing is written.</summary>
    /// <exception cref="ArgumentException">The scene's trigger is not one of <see cref="SceneTriggers"/>.</exception>
    /// <param name="stream">The recorded stream the picture was read from, kept with the vector; null when it was not said.</param>
    public bool Add(Scene scene, IReadOnlyList<float> vector, string? stream = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(vector);
        if (!SceneTriggers.All.Contains(scene.Trigger))
        {
            throw new ArgumentException($"A scene's trigger is one of {string.Join(", ", SceneTriggers.All)}, not {scene.Trigger}.", nameof(scene));
        }

        byte[] bytes = EmbeddingVectors.Encode(vector);
        string vectorId = GlobalIds.New(time.GetUtcNow(), Random);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO smart_search_scenes ({Columns})
                VALUES ($id, $camera, $from, $to, $trigger, $event, $mask, $cost, $model, $version, $created)
                ON CONFLICT (id) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$id", scene.Id);
            command.Parameters.AddWithValue("$camera", scene.CameraId);
            command.Parameters.AddWithValue("$from", scene.From.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$to", scene.To.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$trigger", scene.Trigger);
            command.Parameters.AddWithValue("$event", (object?)scene.EventId ?? DBNull.Value);
            command.Parameters.AddWithValue("$mask", scene.MaskRevision);
            command.Parameters.AddWithValue("$cost", scene.CostMs);
            command.Parameters.AddWithValue("$model", scene.Model);
            command.Parameters.AddWithValue("$version", scene.ModelVersion);
            command.Parameters.AddWithValue("$created", scene.Created.ToUnixTimeMilliseconds());
            if (command.ExecuteNonQuery() != 1)
            {
                return false;
            }

            using SqliteCommand embedding = connection.CreateCommand();
            embedding.Transaction = transaction;
            embedding.CommandText = $"""
                INSERT INTO embeddings ({EmbeddingStore.Columns}, stream)
                VALUES ($id, 'scene', $owner, $module, $kind, $model, $version, $dim, $vector, $created, $stream);
                """;
            embedding.Parameters.AddWithValue("$id", vectorId);
            embedding.Parameters.AddWithValue("$owner", scene.Id);
            embedding.Parameters.AddWithValue("$module", Module);
            embedding.Parameters.AddWithValue("$kind", VectorKind);
            embedding.Parameters.AddWithValue("$model", scene.Model);
            embedding.Parameters.AddWithValue("$version", scene.ModelVersion);
            embedding.Parameters.AddWithValue("$dim", vector.Count);
            embedding.Parameters.AddWithValue("$vector", bytes);
            // The vector is dated by the scene's moment, as an object's is by its crop's (D3): the vector index holds the newest moments,
            // so a scene a re-index made of an older hour never pushes newer ones out of it (1g Task 12).
            embedding.Parameters.AddWithValue("$created", scene.From.ToUnixTimeMilliseconds());
            embedding.Parameters.AddWithValue("$stream", (object?)stream ?? DBNull.Value);
            embedding.ExecuteNonQuery();
            return true;
        });
    }

    /// <summary>The scene of that id, or null.</summary>
    public Scene? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM smart_search_scenes WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>
    /// The camera's latest scene of one model and version, the one a new still scene would extend (D8); null when there is none. Through
    /// <c>smart_search_scenes_by_camera</c>, newest first. With <paramref name="at"/>, the latest that starts at or before it (a re-index
    /// walks older hours, 1g D18).
    /// </summary>
    public Scene? Latest(string cameraId, string model, string modelVersion, DateTimeOffset? at = null)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modelVersion);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM smart_search_scenes WHERE camera_id = $camera AND model = $model AND model_version = $version
                AND ($at IS NULL OR from_ms <= $at)
            ORDER BY from_ms DESC, id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$at", at is { } moment ? moment.ToUnixTimeMilliseconds() : (object)DBNull.Value);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", modelVersion);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>Whether a scene of the camera starting in [from, to) was read from the main stream (a vector that does not say was).</summary>
    public bool HasMainSceneIn(string cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (SELECT 1 FROM smart_search_scenes s JOIN embeddings e ON e.owner_kind = 'scene' AND e.owner_id = s.id
                WHERE s.camera_id = $camera AND s.from_ms >= $from AND s.from_ms < $to AND coalesce(e.stream, 'main') <> 'sub');
            """;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>The spans (start and end, in ms) of the camera's scenes of the model and version that meet the range, by start.</summary>
    public IReadOnlyList<(long From, long To)> SpansOf(string cameraId, string model, string modelVersion, DateTimeOffset from, DateTimeOffset to)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT from_ms, to_ms FROM smart_search_scenes WHERE camera_id = $camera AND from_ms < $to AND to_ms >= $from
                AND model = $model AND model_version = $version ORDER BY from_ms;
            """;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$model", model);
        command.Parameters.AddWithValue("$version", modelVersion);
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        var spans = new List<(long, long)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            spans.Add((reader.GetInt64(0), reader.GetInt64(1)));
        }

        return spans;
    }

    /// <summary>Moves a scene's end forward to <paramref name="to"/> (a still picture, D8); never back. False when the scene is gone.</summary>
    public bool Extend(string id, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE smart_search_scenes SET to_ms = max(to_ms, $to) WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>The cameras that have scenes.</summary>
    public IReadOnlyList<string> Cameras()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT camera_id FROM smart_search_scenes ORDER BY camera_id;";
        var cameras = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            cameras.Add(reader.GetString(0));
        }

        return cameras;
    }

    /// <summary>
    /// Deletes the camera's scenes that ended before <paramref name="before"/>, with their vectors, in one transaction; returns their
    /// ids, so the index can drop them. The range on <c>from_ms</c> lets the camera's index find them (a scene starts before it ends).
    /// </summary>
    public IReadOnlyList<string> DeleteEndedBefore(string cameraId, DateTimeOffset before)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        long cutoff = before.ToUnixTimeMilliseconds();
        IReadOnlyList<string> ids = database.Write((connection, transaction) =>
        {
            using (SqliteCommand vectors = connection.CreateCommand())
            {
                vectors.Transaction = transaction;
                vectors.CommandText = """
                    DELETE FROM embeddings WHERE owner_kind = 'scene' AND owner_id IN (
                        SELECT id FROM smart_search_scenes WHERE camera_id = $camera AND from_ms < $before AND to_ms < $before);
                    """;
                vectors.Parameters.AddWithValue("$camera", cameraId);
                vectors.Parameters.AddWithValue("$before", cutoff);
                vectors.ExecuteNonQuery();
            }

            using SqliteCommand scenes = connection.CreateCommand();
            scenes.Transaction = transaction;
            scenes.CommandText = "DELETE FROM smart_search_scenes WHERE camera_id = $camera AND from_ms < $before AND to_ms < $before RETURNING id;";
            scenes.Parameters.AddWithValue("$camera", cameraId);
            scenes.Parameters.AddWithValue("$before", cutoff);
            var gone = new List<string>();
            using SqliteDataReader reader = scenes.ExecuteReader();
            while (reader.Read())
            {
                gone.Add(reader.GetString(0));
            }

            return gone;
        });
        return ids;
    }

    /// <summary>
    /// Deletes the camera's interval scenes made before <paramref name="madeBefore"/> that start in [<paramref name="from"/>,
    /// <paramref name="to"/>), with their vectors, in one transaction (1g D18: a re-index's walked moment replaced them); returns their
    /// ids, so the index can drop them. Scenes of events, motion or a picture change are never deleted here.
    /// </summary>
    public IReadOnlyList<string> DeleteIntervalScenesIn(string cameraId, DateTimeOffset from, DateTimeOffset to, DateTimeOffset madeBefore)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        const string Which = "camera_id = $camera AND from_ms >= $from AND from_ms < $to AND trigger = 'interval' AND created_ms < $made";
        return database.Write((connection, transaction) =>
        {
            using (SqliteCommand vectors = connection.CreateCommand())
            {
                vectors.Transaction = transaction;
                vectors.CommandText = $"DELETE FROM embeddings WHERE owner_kind = 'scene' AND owner_id IN (SELECT id FROM smart_search_scenes WHERE {Which});";
                vectors.Parameters.AddWithValue("$camera", cameraId);
                vectors.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
                vectors.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
                vectors.Parameters.AddWithValue("$made", madeBefore.ToUnixTimeMilliseconds());
                vectors.ExecuteNonQuery();
            }

            using SqliteCommand scenes = connection.CreateCommand();
            scenes.Transaction = transaction;
            scenes.CommandText = $"DELETE FROM smart_search_scenes WHERE {Which} RETURNING id;";
            scenes.Parameters.AddWithValue("$camera", cameraId);
            scenes.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            scenes.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            scenes.Parameters.AddWithValue("$made", madeBefore.ToUnixTimeMilliseconds());
            var gone = new List<string>();
            using SqliteDataReader reader = scenes.ExecuteReader();
            while (reader.Read())
            {
                gone.Add(reader.GetString(0));
            }

            return (IReadOnlyList<string>)gone;
        });
    }

    /// <summary>
    /// The start of the camera's newest scene, of those made before <paramref name="madeBefore"/> when given; null when there is none
    /// (1g Task 12: the live moment a re-index's walk and its replacing stop before).
    /// </summary>
    public DateTimeOffset? NewestStart(string cameraId, DateTimeOffset? madeBefore = null)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT max(from_ms) FROM smart_search_scenes WHERE camera_id = $camera AND ($made IS NULL OR created_ms < $made);";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$made", madeBefore is { } made ? made.ToUnixTimeMilliseconds() : (object)DBNull.Value);
        return command.ExecuteScalar() is long start ? DateTimeOffset.FromUnixTimeMilliseconds(start) : null;
    }

    /// <summary>
    /// The scenes' vectors by camera, UTC hour of their start, model and version, with when the newest scene of each was made (1g D18): the
    /// re-index's count of hours on an older model.
    /// </summary>
    public IReadOnlyList<Tier2.SceneVersionHour> Versions()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.camera_id, s.from_ms / 3600000, e.model, e.model_version, max(s.created_ms)
            FROM smart_search_scenes s JOIN embeddings e ON e.owner_kind = 'scene' AND e.owner_id = s.id AND e.kind = $kind
            GROUP BY s.camera_id, s.from_ms / 3600000, e.model, e.model_version;
            """;
        command.Parameters.AddWithValue("$kind", VectorKind);
        var hours = new List<Tier2.SceneVersionHour>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            hours.Add(new Tier2.SceneVersionHour(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1) * 3_600_000), reader.GetString(2),
                reader.GetString(3), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))));
        }

        return hours;
    }

    /// <summary>
    /// The scenes no re-index walk makes again (an event's, motion's or picture change's), with their vectors' model and version, that start
    /// in [<paramref name="from"/>, <paramref name="to"/>) on the camera, or on every camera when null: a re-index reads their moments again
    /// (<see cref="Tier2.ReindexJobs.Rescenes"/>).
    /// </summary>
    public IReadOnlyList<Tier2.SceneVersionMoment> NotIntervalIn(string? cameraId, DateTimeOffset from, DateTimeOffset to)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.camera_id, s.from_ms, e.model, e.model_version
            FROM smart_search_scenes s JOIN embeddings e ON e.owner_kind = 'scene' AND e.owner_id = s.id AND e.kind = $kind
            WHERE s.trigger <> 'interval' AND s.from_ms >= $from AND s.from_ms < $to AND ($camera IS NULL OR s.camera_id = $camera)
            ORDER BY s.from_ms;
            """;
        command.Parameters.AddWithValue("$kind", VectorKind);
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
        var scenes = new List<Tier2.SceneVersionMoment>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            scenes.Add(new Tier2.SceneVersionMoment(reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), reader.GetString(2),
                reader.GetString(3)));
        }

        return scenes;
    }

    /// <summary>The camera's scene of an event, motion or a picture change that starts at that moment; null when there is none.</summary>
    public Scene? NotIntervalAt(string cameraId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM smart_search_scenes WHERE camera_id = $camera AND from_ms = $at AND trigger <> 'interval' LIMIT 1;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>
    /// Gives a scene a new vector of another model (a re-index read its moment again, 1g D18), with the masks its frame was read with; its
    /// span, trigger and event stay. False when there is no such scene.
    /// </summary>
    public bool Revector(string id, IReadOnlyList<float> vector, string model, string modelVersion, string maskRevision, string? stream)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(vector);
        byte[] bytes = EmbeddingVectors.Encode(vector);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE smart_search_scenes SET model = $model, model_version = $version, mask_revision = $mask WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$model", model);
            command.Parameters.AddWithValue("$version", modelVersion);
            command.Parameters.AddWithValue("$mask", maskRevision);
            if (command.ExecuteNonQuery() != 1)
            {
                return false;
            }

            using SqliteCommand embedding = connection.CreateCommand();
            embedding.Transaction = transaction;
            embedding.CommandText = """
                UPDATE embeddings SET model = $model, model_version = $version, dim = $dim, vector = $vector, stream = $stream
                WHERE owner_kind = 'scene' AND owner_id = $id AND kind = $kind;
                """;
            embedding.Parameters.AddWithValue("$id", id);
            embedding.Parameters.AddWithValue("$kind", VectorKind);
            embedding.Parameters.AddWithValue("$model", model);
            embedding.Parameters.AddWithValue("$version", modelVersion);
            embedding.Parameters.AddWithValue("$dim", vector.Count);
            embedding.Parameters.AddWithValue("$vector", bytes);
            embedding.Parameters.AddWithValue("$stream", (object?)stream ?? DBNull.Value);
            embedding.ExecuteNonQuery();
            return true;
        });
    }

    /// <summary>
    /// Deletes the camera's scenes made with other privacy masks than <paramref name="maskRevision"/> (1g Task 11: a mask drawn, changed
    /// or removed), with their vectors, in one transaction; returns them, so the index can drop them and their hours be read again.
    /// </summary>
    public IReadOnlyList<Scene> DeleteOtherMasks(string cameraId, string maskRevision)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(maskRevision);
        return database.Write((connection, transaction) =>
        {
            using (SqliteCommand vectors = connection.CreateCommand())
            {
                vectors.Transaction = transaction;
                vectors.CommandText = """
                    DELETE FROM embeddings WHERE owner_kind = 'scene' AND owner_id IN (
                        SELECT id FROM smart_search_scenes WHERE camera_id = $camera AND mask_revision <> $mask);
                    """;
                vectors.Parameters.AddWithValue("$camera", cameraId);
                vectors.Parameters.AddWithValue("$mask", maskRevision);
                vectors.ExecuteNonQuery();
            }

            using SqliteCommand scenes = connection.CreateCommand();
            scenes.Transaction = transaction;
            scenes.CommandText = $"DELETE FROM smart_search_scenes WHERE camera_id = $camera AND mask_revision <> $mask RETURNING {Columns};";
            scenes.Parameters.AddWithValue("$camera", cameraId);
            scenes.Parameters.AddWithValue("$mask", maskRevision);
            var gone = new List<Scene>();
            using SqliteDataReader reader = scenes.ExecuteReader();
            while (reader.Read())
            {
                gone.Add(Read(reader));
            }

            return (IReadOnlyList<Scene>)gone;
        });
    }

    private static Scene Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.GetInt64(7),
        reader.GetString(8),
        reader.GetString(9),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)));
}
