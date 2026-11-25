using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A span of one camera's footage a case holds; the end is not part of it.</summary>
public readonly record struct HeldSpan(string CameraId, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// What face retention never deletes, computed by the caller from the other database (1h Task 8): the objects of the events a case holds
/// and of the spans its clips cover, and the crop files a sample names.
/// </summary>
public sealed record FaceHolds(IReadOnlyCollection<string> EventIds, IReadOnlyCollection<HeldSpan> Spans, IReadOnlySet<string> Crops)
{
    /// <summary>Nothing held.</summary>
    public static FaceHolds None { get; } = new([], [], new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// The face data of sightings in <c>logs.sqlite</c> (1h Task 3, D6): per crop kept, one <c>enrichments</c> row of kind <c>face</c>
/// naming its crop file, and the crops' vectors in <c>embeddings</c> (owner an object, kind <c>face</c>). Rows are found by their kind,
/// never by the module that wrote them: the core names no module (the amendment). A face enrichment's <c>search_key</c> is the id of the identity it named, null while the face is unknown. This is
/// where that data is deleted short of the events purge and the module delete: a person's sightings (D11), unknown faces after
/// <c>analysis.unknown_face_days</c>, and the vectors of unnamed faces after <see cref="Bullseye.Control.Domain.Settings.SettingPaths.FaceEmbeddingDays"/> (the callers turn
/// the settings into cutoffs: <see cref="Faces.FaceRetentionSweep"/>, Task 8). A person's gallery is not here: it is <see cref="FaceSampleStore"/>'s. Every delete takes the
/// rows in one transaction and the crop files they named after it commits: only files inside <c>cropFolder</c>, and none at all without one,
/// so a row naming anything else (another module's crop, a step out of the folder) never deletes it. The sweeps never take the faces of
/// objects named in <see cref="FaceHolds"/>, nor a file a sample names. May be used from several threads at once.
/// </summary>
public sealed class FaceSightingStore(LogDatabase database, IEnrichmentCrops? crops = null, string? cropFolder = null)
{
    /// <summary>The cameras of every object that has face data, sorted: what retention sweeps beside the stored cameras.</summary>
    public IReadOnlyList<string> Cameras()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT o.camera_id FROM objects o
            WHERE EXISTS (SELECT 1 FROM enrichments e WHERE e.object_id = o.id AND e.kind = 'face')
            OR EXISTS (SELECT 1 FROM embeddings v WHERE v.owner_kind = 'object' AND v.owner_id = o.id AND v.kind = 'face')
            ORDER BY o.camera_id;
            """;
        return ReadIds(command);
    }

    /// <summary>
    /// An object a case holds (1h Task 8): its event is a clip's, or its span meets a clip's on its camera (a clip's end is not part of
    /// it). Read from <c>$held_events</c> and <c>$held_spans</c> (<see cref="AddHolds"/>).
    /// </summary>
    private static string Held(string owner) => $"""
        EXISTS (SELECT 1 FROM objects h WHERE h.id = {owner} AND (
            h.event_id IN (SELECT value FROM json_each($held_events))
            OR EXISTS (SELECT 1 FROM json_each($held_spans) s
                WHERE json_extract(s.value, '$[0]') = h.camera_id
                AND h.start_ms < json_extract(s.value, '$[2]')
                AND coalesce(h.end_ms, h.start_ms) >= json_extract(s.value, '$[1]'))))
        """;

    private static void AddHolds(SqliteCommand command, FaceHolds holds)
    {
        command.Parameters.AddWithValue("$held_events", System.Text.Json.JsonSerializer.Serialize(holds.EventIds));
        command.Parameters.AddWithValue("$held_spans", System.Text.Json.JsonSerializer.Serialize(
            holds.Spans.Select(span => new object[] { span.CameraId, span.Start.ToUnixTimeMilliseconds(), span.End.ToUnixTimeMilliseconds() })));
    }

    /// <summary>
    /// Whether a sweep may delete the file of a ref a face row named: only a ref inside the faces folder (<c>cropFolder</c>, when
    /// given), with no step out of it, that no sample names. Anything else stays, whatever the row says. With no folder given, no
    /// file is ever deleted (fail closed): the rows go, and the crop sweep decides about the files.
    /// </summary>
    private bool MayDelete(string reference, FaceHolds holds)
    {
        if (cropFolder is null || holds.Crops.Contains(reference))
        {
            return false;
        }

        string[] steps = reference.Split('/');
        return steps.Length > 1 && steps[0] == cropFolder
            && !reference.Contains('\\', StringComparison.Ordinal) && !reference.Contains(':', StringComparison.Ordinal)
            && steps.All(step => step.Length > 0 && step != "." && step != "..");
    }

    /// <summary>The kind of a face enrichment and a face vector.</summary>
    public const string Kind = "face";

    private const int Batch = 500;

    /// <summary>A face row of an object that named an identity (its <c>search_key</c>).</summary>
    private static string Named(string owner) =>
        $"EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = {owner} AND n.kind = 'face' AND n.search_key IS NOT NULL)";

    /// <summary>
    /// Stores one face job's answer about one object (1h Task 6): its face rows (each naming its crop file) and their vectors, one vector per
    /// row under the row's id, in one transaction. A row or vector already there is left as it is (a job tried again). With
    /// <paramref name="replace"/> (a re-index) the object's face rows and vectors go first, and the crops they named are returned in
    /// <paramref name="gone"/> for the caller to delete once this has committed. False when the object is gone: nothing is written.
    /// </summary>
    public bool Write(string objectId, IReadOnlyList<Enrichment> rows, IReadOnlyList<Embedding> vectors, bool replace, out IReadOnlyList<string> gone)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(vectors);
        if (rows.Any(row => row.ObjectId != objectId || row.Kind != Kind)
            || vectors.Any(vector => vector.OwnerKind != "object" || vector.OwnerId != objectId || vector.Kind != Kind))
        {
            throw new ArgumentException("Every row and vector must be a face of the object given.");
        }

        var files = new List<string>();
        bool stored = database.Write((connection, transaction) =>
        {
            files.Clear();
            using (SqliteCommand exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT EXISTS (SELECT 1 FROM objects WHERE id = $object);";
                exists.Parameters.AddWithValue("$object", objectId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    return false;
                }
            }

            if (replace)
            {
                DeleteFaceRows(connection, transaction, [objectId], files);
            }

            foreach (Enrichment row in rows)
            {
                EnrichmentStore.Insert(connection, transaction, row, orIgnore: true);
            }

            foreach (Embedding vector in vectors)
            {
                EmbeddingStore.Insert(connection, transaction, vector, orIgnore: true);
            }

            return true;
        });
        gone = [.. files.Distinct(StringComparer.Ordinal).Where(file => !rows.Any(row => row.CropRef == file))];
        return stored;
    }

    /// <summary>
    /// Sets which of the object's faces name a person (their <c>search_key</c>): <paramref name="identityId"/> on the rows of
    /// <paramref name="named"/>, none on every other face of the object. Null names no one: a suggestion or an unknown face. Returns how
    /// many rows changed.
    /// </summary>
    public int SetNamed(string objectId, string? identityId, IReadOnlyCollection<string> named)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(named);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE enrichments SET search_key = CASE WHEN $identity IS NOT NULL AND id IN (SELECT value FROM json_each($named)) THEN $identity END
                WHERE object_id = $object AND kind = 'face'
                AND search_key IS NOT (CASE WHEN $identity IS NOT NULL AND id IN (SELECT value FROM json_each($named)) THEN $identity END);
                """;
            command.Parameters.AddWithValue("$object", objectId);
            command.Parameters.AddWithValue("$identity", (object?)identityId ?? DBNull.Value);
            command.Parameters.AddWithValue("$named", System.Text.Json.JsonSerializer.Serialize(named));
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// One face of a module's: the camera of its object and its crop file (null when it kept none); null when there is no such face
    /// (1h Task 11: the picture of a face list's push).
    /// </summary>
    public (string CameraId, string? CropRef)? Crop(string module, string id)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT o.camera_id, n.crop_ref FROM enrichments n JOIN objects o ON o.id = n.object_id
            WHERE n.id = $id AND n.module = $module AND n.kind = 'face';
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$module", module);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : null;
    }

    /// <summary>The objects with a face that named <paramref name="identityId"/>, through <c>enrichments_by_key</c>.</summary>
    public IReadOnlyList<string> NamingObjects(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT object_id FROM enrichments WHERE kind = 'face' AND search_key = $identity ORDER BY object_id;";
        command.Parameters.AddWithValue("$identity", identityId);
        return ReadIds(command);
    }

    /// <summary>
    /// Deletes every face enrichment and face vector of <paramref name="objectIds"/> (a deleted person's sightings, D11), and then the
    /// crop files they named. The objects and their events stay. Returns how many rows went.
    /// </summary>
    public int DeleteObjects(IReadOnlyCollection<string> objectIds)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        if (objectIds.Count == 0)
        {
            return 0;
        }

        var files = new List<string>();
        int rows = database.Write((connection, transaction) =>
        {
            files.Clear();
            return DeleteFaceRows(connection, transaction, [.. objectIds.Distinct(StringComparer.Ordinal)], files);
        });
        Finish(rows, files, FaceHolds.None);
        return rows;
    }

    /// <summary>
    /// Unknown-face retention (<c>analysis.unknown_face_days</c>): deletes the face crops and vectors of every object, on
    /// <paramref name="cameraId"/> or on any camera when null, all of whose face data (every crop and vector) was made before
    /// <paramref name="before"/> and none of whose faces named an identity. An object with one face newer than the cutoff keeps all of
    /// them until that one ages out too. Returns how many rows went.
    /// </summary>
    public int SweepUnknown(string? cameraId, DateTimeOffset before, FaceHolds? holds = null)
    {
        FaceHolds kept = holds ?? FaceHolds.None;
        var files = new List<string>();
        int rows = database.Write((connection, transaction) =>
        {
            files.Clear();
            using SqliteCommand select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT DISTINCT face.owner FROM (
                    SELECT object_id AS owner, created_ms FROM enrichments WHERE kind = 'face'
                    UNION ALL
                    SELECT owner_id, created_ms FROM embeddings WHERE kind = 'face' AND owner_kind = 'object') AS face
                WHERE ($camera IS NULL OR EXISTS (SELECT 1 FROM objects o WHERE o.id = face.owner AND o.camera_id = $camera))
                AND NOT {Named("face.owner")}
                AND NOT {Held("face.owner")}
                GROUP BY face.owner HAVING max(face.created_ms) < $before;
                """;
            select.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            select.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
            AddHolds(select, kept);
            return DeleteFaceRows(connection, transaction, ReadIds(select), files);
        });
        Finish(rows, files, kept);
        return rows;
    }

    /// <summary>
    /// Face vector retention (<see cref="Bullseye.Control.Domain.Settings.SettingPaths.FaceEmbeddingDays"/>): deletes the face vectors made before <paramref name="before"/> of
    /// objects, on <paramref name="cameraId"/> or on any camera when null, none of whose faces named an identity. Their crops stay
    /// (unknown-face retention decides those); an enrolled person's gallery vectors are never here. Returns how many vectors went.
    /// </summary>
    public int SweepVectors(string? cameraId, DateTimeOffset before, FaceHolds? holds = null)
    {
        int rows = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                DELETE FROM embeddings WHERE kind = 'face' AND owner_kind = 'object' AND created_ms < $before
                AND ($camera IS NULL OR EXISTS (SELECT 1 FROM objects o WHERE o.id = embeddings.owner_id AND o.camera_id = $camera))
                AND NOT {Named("embeddings.owner_id")}
                AND NOT {Held("embeddings.owner_id")};
                """;
            command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
            AddHolds(command, holds ?? FaceHolds.None);
            return command.ExecuteNonQuery();
        });
        Finish(rows, [], FaceHolds.None);
        return rows;
    }

    /// <summary>Deletes the face enrichments and vectors of the objects, adding the crops the enrichments named to <paramref name="files"/>.</summary>
    private static int DeleteFaceRows(SqliteConnection connection, SqliteTransaction transaction, List<string> objectIds, List<string> files)
    {
        int rows = 0;
        for (int at = 0; at < objectIds.Count; at += Batch)
        {
            int count = Math.Min(Batch, objectIds.Count - at);
            string names = string.Join(", ", Enumerable.Range(0, count).Select(n => "$o" + n.ToString(CultureInfo.InvariantCulture)));
            using (SqliteCommand enrichments = Command(connection, transaction, objectIds, at, count))
            {
#pragma warning disable CA2100 // Only parameter names are put into the statement.
                enrichments.CommandText = $"DELETE FROM enrichments WHERE object_id IN ({names}) AND kind = 'face' RETURNING crop_ref;";
#pragma warning restore CA2100
                using SqliteDataReader reader = enrichments.ExecuteReader();
                while (reader.Read())
                {
                    rows++;
                    if (!reader.IsDBNull(0))
                    {
                        files.Add(reader.GetString(0));
                    }
                }
            }

            using SqliteCommand vectors = Command(connection, transaction, objectIds, at, count);
#pragma warning disable CA2100 // Only parameter names are put into the statement.
            vectors.CommandText = $"DELETE FROM embeddings WHERE owner_kind = 'object' AND owner_id IN ({names}) AND kind = 'face';";
#pragma warning restore CA2100
            rows += vectors.ExecuteNonQuery();
        }

        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, List<string> objectIds, int at, int count)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        for (int n = 0; n < count; n++)
        {
            command.Parameters.AddWithValue("$o" + n.ToString(CultureInfo.InvariantCulture), objectIds[at + n]);
        }

        return command;
    }

    /// <summary>After a delete has committed: its crop files, then the log emptied so no freed page keeps a vector (secure_delete zeroed them).</summary>
    /// <remarks>
    /// Only files <see cref="MayDelete"/> allows go; the log is emptied even when a file delete throws. A file left behind is named by no
    /// row any more, so the crop sweep takes it.
    /// </remarks>
    private void Finish(int rows, List<string> files, FaceHolds holds)
    {
        try
        {
            string[] deletable = [.. files.Distinct(StringComparer.Ordinal).Where(file => MayDelete(file, holds))];
            if (deletable.Length > 0)
            {
                crops?.Delete(deletable);
            }
        }
        finally
        {
            if (rows > 0)
            {
                WalCheckpoint.Truncate(database.Connect);
            }
        }
    }

    private static List<string> ReadIds(SqliteCommand command)
    {
        var ids = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
