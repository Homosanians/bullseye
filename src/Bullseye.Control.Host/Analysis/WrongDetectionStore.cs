using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The wrong-detection dataset (D29, Q18): one mark per user and review item, made by "False alarm" on a feed row. A mark keeps
/// its own copy of the objects of our source (label, score, box path, model and version, best frame time) and of their best frames, in
/// <c>&lt;data&gt;/feedback/wrong/&lt;mark id&gt;/&lt;object id&gt;.jpg</c>, so it outlives the objects, their footage and the best-frame
/// sweep: the events purge never touches it. A user's delete keeps their marks: the dataset is the box's, not the user's. Past
/// <see cref="MaxBytes"/> the oldest marks go first. May be used from several threads at once.
/// </summary>
public sealed class WrongDetectionStore
{
    /// <summary>The most the copies take on disk.</summary>
    public const long MaxBytes = 256L * 1024 * 1024;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly LogDatabase _database;
    private readonly BestFrameStore _frames;
    private readonly TimeProvider _time;
    private readonly long _maxBytes;
    private readonly Lock _files = new();

    public WrongDetectionStore(LogDatabase database, BestFrameStore frames, TimeProvider time) : this(database, frames, time, MaxBytes)
    {
    }

    internal WrongDetectionStore(LogDatabase database, BestFrameStore frames, TimeProvider time, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(time);
        _database = database;
        _frames = frames;
        _time = time;
        _maxBytes = maxBytes;
        Folder = Path.Combine(Path.GetDirectoryName(frames.Folder)!, "feedback", "wrong");
    }

    /// <summary>Where the copies are kept.</summary>
    public string Folder { get; }

    /// <summary>
    /// Records the item's objects of our source (only <paramref name="objectId"/> when given) and copies their best frames. A mark the user
    /// already has of the item is kept as it is.
    /// </summary>
    /// <param name="alertId">The feed row the mark was made from, when it was.</param>
    /// <returns>False when the item holds no object of our source to record.</returns>
    public bool Mark(string reviewItemId, string userId, string? alertId = null, string? objectId = null)
    {
        ArgumentNullException.ThrowIfNull(reviewItemId);
        ArgumentNullException.ThrowIfNull(userId);
        List<Copied> objects = ObjectsOf(reviewItemId, objectId);
        if (objects.Count == 0)
        {
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        string id = GlobalIds.New(now, Random);
        bool added = _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO wrong_detections (id, review_item_id, alert_id, user_id, camera_id, marked_ms, objects)
                VALUES ($id, $item, $alert, $user, $camera, $now, $objects) ON CONFLICT (review_item_id, user_id) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$item", reviewItemId);
            command.Parameters.AddWithValue("$alert", (object?)alertId ?? DBNull.Value);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$camera", objects[0].CameraId);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$objects", JsonSerializer.Serialize(objects.Select(o => o.Json).ToList(), SnakeCase));
            return command.ExecuteNonQuery() > 0;
        });
        if (!added)
        {
            return true;
        }

        lock (_files)
        {
            string folder = Path.Combine(Folder, id);
            foreach (Copied copied in objects)
            {
                if (copied.FrameRef is { } reference && _frames.PathOf(reference) is { } source)
                {
                    Directory.CreateDirectory(folder);
                    try
                    {
                        File.Copy(source, Path.Combine(folder, copied.Json.Id + ".jpg"), overwrite: true);
                    }
                    catch (IOException)
                    {
                        // The sweep took the frame in the meantime: the mark keeps its row without the picture.
                    }
                }
            }

            KeepUnderCap();
        }

        return true;
    }

    /// <summary>Takes the user's mark of the item off, with its copies.</summary>
    /// <returns>False when there was none.</returns>
    public bool Unmark(string reviewItemId, string userId)
    {
        ArgumentNullException.ThrowIfNull(reviewItemId);
        ArgumentNullException.ThrowIfNull(userId);
        string? id = _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM wrong_detections WHERE review_item_id = $item AND user_id = $user RETURNING id;";
            command.Parameters.AddWithValue("$item", reviewItemId);
            command.Parameters.AddWithValue("$user", userId);
            return command.ExecuteScalar() as string;
        });
        if (id is null)
        {
            return false;
        }

        lock (_files)
        {
            DeleteFolder(id);
        }

        return true;
    }

    /// <summary>Which of the items the user marked wrong.</summary>
    public IReadOnlySet<string> MarkedOf(string userId, IReadOnlyList<string> reviewItemIds)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(reviewItemIds);
        var marked = new HashSet<string>(StringComparer.Ordinal);
        if (reviewItemIds.Count == 0)
        {
            return marked;
        }

        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var names = new List<string>();
        foreach ((string item, int n) in reviewItemIds.Distinct(StringComparer.Ordinal).Select((item, n) => (item, n)))
        {
            string name = "$i" + n.ToString(CultureInfo.InvariantCulture);
            names.Add(name);
            command.Parameters.AddWithValue(name, item);
        }

        command.CommandText = $"SELECT review_item_id FROM wrong_detections WHERE user_id = $user AND review_item_id IN ({string.Join(", ", names)});";
        command.Parameters.AddWithValue("$user", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            marked.Add(reader.GetString(0));
        }

        return marked;
    }

    /// <summary>Empties the dataset: the Intelligence page's "Clear the dataset".</summary>
    public void Clear()
    {
        _database.Write((connection, transaction) => DeleteRows(connection, transaction));
        DeleteCopies();
    }

    /// <summary>Deletes every mark in the caller's transaction (detection's data, 1f Task 4); returns how many went.</summary>
    public static int DeleteRows(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM wrong_detections;";
        return command.ExecuteNonQuery();
    }

    /// <summary>Deletes the marks' copies, once their rows are gone.</summary>
    public void DeleteCopies()
    {
        lock (_files)
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
    }

    /// <summary>How many marks the dataset holds, and the bytes of their copies.</summary>
    public (int Count, long Bytes) Size()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM wrong_detections;";
        int count = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        lock (_files)
        {
            return (count, Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : 0);
        }
    }

    private List<Copied> ObjectsOf(string reviewItemId, string? objectId)
    {
        var objects = new List<Copied>();
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, camera_id, label, sub_label, max_score, box_path, model, model_version, best_frame_at_ms, best_frame_ref
            FROM objects INDEXED BY objects_by_review_item
            WHERE review_item_id = $item AND source = $source AND ($object IS NULL OR id = $object) ORDER BY id;
            """;
        command.Parameters.AddWithValue("$item", reviewItemId);
        command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
        command.Parameters.AddWithValue("$object", (object?)objectId ?? DBNull.Value);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            objects.Add(new Copied(
                reader.GetString(1),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                new ObjectJson(
                    reader.GetString(0),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4),
                    reader.IsDBNull(5) ? null : Convert.ToBase64String((byte[])reader.GetValue(5)),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetInt64(8))));
        }

        return objects;
    }

    /// <summary>Past the cap, the oldest marks go, rows and copies; the newest mark always stays.</summary>
    private void KeepUnderCap()
    {
        if (!Directory.Exists(Folder))
        {
            return;
        }

        // Mark ids sort by the time they were made (GlobalIds), so the folder names put the oldest first.
        var folders = new DirectoryInfo(Folder).EnumerateDirectories()
            .Select(folder => (folder.Name, Bytes: folder.EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length)))
            .OrderBy(folder => folder.Name, StringComparer.Ordinal)
            .ToList();
        long total = folders.Sum(folder => folder.Bytes);
        var gone = new List<string>();
        for (int i = 0; i < folders.Count - 1 && total > _maxBytes; i++)
        {
            gone.Add(folders[i].Name);
            total -= folders[i].Bytes;
        }

        if (gone.Count == 0)
        {
            return;
        }

        _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM wrong_detections WHERE id = $id;";
            SqliteParameter id = command.Parameters.Add("$id", SqliteType.Text);
            foreach (string name in gone)
            {
                id.Value = name;
                command.ExecuteNonQuery();
            }

            return gone.Count;
        });
        foreach (string name in gone)
        {
            DeleteFolder(name);
        }
    }

    private void DeleteFolder(string id)
    {
        string folder = Path.Combine(Folder, id);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed record Copied(string CameraId, string? FrameRef, ObjectJson Json);

    private sealed record ObjectJson(string Id, string Label, string? SubLabel, double? MaxScore, string? BoxPath, string? Model, string? ModelVersion, long? BestFrameAtMs);
}
