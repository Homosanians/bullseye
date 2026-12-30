using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A span of one camera's footage a case holds; the end is not part of it.</summary>
public readonly record struct HeldSpan(string CameraId, DateTimeOffset Start, DateTimeOffset End);

/// <summary>
/// What face retention never deletes, computed by the caller from the other database: the objects of the events a case holds
/// and of the spans its clips cover, and the crop files a sample names.
/// </summary>
public sealed record FaceHolds(IReadOnlyCollection<string> EventIds, IReadOnlyCollection<HeldSpan> Spans, IReadOnlySet<string> Crops)
{
    /// <summary>Nothing held.</summary>
    public static FaceHolds None { get; } = new([], [], new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// The face data of sightings in <c>logs.sqlite</c>: per crop kept, one <c>enrichments</c> row of kind <c>face</c>
/// naming its crop file, and the crops' vectors in <c>embeddings</c> (owner an object, kind <c>face</c>). Rows are found by their kind,
/// never by the module that wrote them: the core names no module, so modules stay open for extension. A face enrichment's <c>search_key</c> is the id of the identity it named, null while the face is unknown. This is
/// where that data is deleted short of the events purge and the module delete: a person's sightings, unknown faces after
/// <c>analysis.unknown_face_days</c>, and the vectors of unnamed faces after <see cref="Bullseye.Control.Domain.Settings.SettingPaths.FaceEmbeddingDays"/> (the callers turn
/// the settings into cutoffs: <see cref="Faces.FaceRetentionSweep"/>). A person's gallery is not here: it is <see cref="FaceSampleStore"/>'s. Every delete takes the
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
    /// An object a case holds: its event is a clip's, or its span meets a clip's on its camera (a clip's end is not part of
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

    /// <summary>
    /// Whether the face row <paramref name="alias"/> is clear enough to recognise (<see cref="Domain.Faces.FaceClarity"/>): its stored quality
    /// at or above the floor. A name resting on an unclear face (one stored before the floor) is read as no name: it is
    /// not counted as a sighting of its person and does not make its track's other faces named. The row and its search key stay as they
    /// are; retention, a person's delete and a merge still read the key itself.
    /// </summary>
    private static string Clear(string alias) =>
        $"(CASE WHEN json_valid({alias}.value) THEN coalesce(json_extract({alias}.value, '$.quality'), 0) ELSE 0 END) >= "
        + Domain.Faces.FaceClarity.LeastQuality.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A face row of an object that named an identity (its <c>search_key</c>).</summary>
    private static string Named(string owner) =>
        $"EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = {owner} AND n.kind = 'face' AND n.search_key IS NOT NULL)";

    /// <summary>
    /// Stores one face job's answer about one object: its face rows (each naming its crop file) and their vectors, one vector per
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
    /// Not &lt;name&gt;: records that the track <paramref name="objectId"/> is not the person <paramref name="identityId"/>,
    /// in <c>faces_not_person</c>, so no decision names the track as them again, whatever reads its faces again. Only that table is written:
    /// no face, vector, sample, event or crop is touched. True when the row was added; false when it was there already or the track is gone.
    /// <paramref name="movedTo"/> (Move to…): the person the track is given instead, whose own row for it goes in the same transaction.
    /// </summary>
    public bool AddNotPerson(string objectId, string identityId, DateTimeOffset at, string? movedTo = null)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(identityId);
        return database.Write((connection, transaction) =>
        {
            if (movedTo is not null)
            {
                using SqliteCommand clear = connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM faces_not_person WHERE object_id = $object AND identity_id = $identity;";
                clear.Parameters.AddWithValue("$object", objectId);
                clear.Parameters.AddWithValue("$identity", movedTo);
                clear.ExecuteNonQuery();
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO faces_not_person (object_id, identity_id, created_ms)
                SELECT $object, $identity, $at WHERE EXISTS (SELECT 1 FROM objects WHERE id = $object);
                """;
            command.Parameters.AddWithValue("$object", objectId);
            command.Parameters.AddWithValue("$identity", identityId);
            command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// The manager added the track to the person after all (an explicit Add, their word over an earlier Not &lt;name&gt;): that one row goes.
    /// True when there was one.
    /// </summary>
    public bool ClearNotPerson(string objectId, string identityId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(identityId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM faces_not_person WHERE object_id = $object AND identity_id = $identity;";
            command.Parameters.AddWithValue("$object", objectId);
            command.Parameters.AddWithValue("$identity", identityId);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>The people the track was said not to be (<see cref="AddNotPerson"/>).</summary>
    public IReadOnlySet<string> NotPeople(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT identity_id FROM faces_not_person WHERE object_id = $object;";
        command.Parameters.AddWithValue("$object", objectId);
        return ReadIds(command).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The marks of <paramref name="objectIds"/>: each track with a person it was said not to be (<see cref="AddNotPerson"/>).</summary>
    public IReadOnlySet<(string ObjectId, string IdentityId)> NotPerson(IReadOnlyCollection<string> objectIds)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        var marks = new HashSet<(string ObjectId, string IdentityId)>();
        if (objectIds.Count == 0)
        {
            return marks;
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT object_id, identity_id FROM faces_not_person WHERE object_id IN (SELECT value FROM json_each($objects));";
        command.Parameters.AddWithValue("$objects", System.Text.Json.JsonSerializer.Serialize(objectIds));
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            marks.Add((reader.GetString(0), reader.GetString(1)));
        }

        return marks;
    }

    /// <summary>The tracks said not to be the person (<see cref="AddNotPerson"/>).</summary>
    public IReadOnlySet<string> NotTracks(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT object_id FROM faces_not_person WHERE identity_id = $identity;";
        command.Parameters.AddWithValue("$identity", identityId);
        return ReadIds(command).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Keeps the sample a track's name matched (<paramref name="sampleId"/> of <paramref name="identityId"/>), written whenever the track is
    /// decided; with no name or no sample the track's row goes, so a track names a sample only while its name rests on it.
    /// </summary>
    public void SetMatched(string objectId, string? identityId, string? sampleId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = identityId is null || sampleId is null
                ? "DELETE FROM faces_matched_samples WHERE object_id = $object;"
                : """
                  INSERT INTO faces_matched_samples (object_id, identity_id, sample_id, decided_ms)
                  SELECT $object, $identity, $sample, $at WHERE EXISTS (SELECT 1 FROM objects WHERE id = $object)
                  ON CONFLICT (object_id) DO UPDATE SET identity_id = excluded.identity_id, sample_id = excluded.sample_id, decided_ms = excluded.decided_ms;
                  """;
            command.Parameters.AddWithValue("$object", objectId);
            command.Parameters.AddWithValue("$identity", (object?)identityId ?? DBNull.Value);
            command.Parameters.AddWithValue("$sample", (object?)sampleId ?? DBNull.Value);
            command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// A person merged into another: the tracks said not to be <paramref name="fromId"/> are not <paramref name="intoId"/>, and
    /// the samples matched keep their person's id. Idempotent.
    /// </summary>
    private static void RepointCorrections(SqliteConnection connection, SqliteTransaction transaction, string fromId, string intoId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE OR IGNORE faces_not_person SET identity_id = $into WHERE identity_id = $from;
            DELETE FROM faces_not_person WHERE identity_id = $from;
            UPDATE faces_matched_samples SET identity_id = $into WHERE identity_id = $from;
            """;
        command.Parameters.AddWithValue("$from", fromId);
        command.Parameters.AddWithValue("$into", intoId);
        command.ExecuteNonQuery();
    }

    /// <summary>A person deleted: every row of the corrections that names them goes. How many went.</summary>
    public int ForgetPerson(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM faces_not_person WHERE identity_id = $identity;
                DELETE FROM faces_matched_samples WHERE identity_id = $identity;
                """;
            command.Parameters.AddWithValue("$identity", identityId);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>One side of a split: a track, and whether it was moved apart (else it stayed in the group it was split from).</summary>
    public sealed record SplitRow(string SplitId, string ObjectId, bool Apart);

    /// <summary>
    /// Split off (PR 548): records split <paramref name="splitId"/>, the tracks <paramref name="apart"/> moved out
    /// of a group and the tracks <paramref name="kept"/> left in it, in <c>faces_group_splits</c>, so the unknown face groups never join the
    /// two sides. Only that table is written, in one transaction: no face, vector, track or crop is touched, and a row already there is left
    /// as it is (the same split again changes nothing). Returns how many rows were added.
    /// </summary>
    public int SplitOff(string splitId, IReadOnlyCollection<string> kept, IReadOnlyCollection<string> apart, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrEmpty(splitId);
        ArgumentNullException.ThrowIfNull(kept);
        ArgumentNullException.ThrowIfNull(apart);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO faces_group_splits (split_id, object_id, apart, created_ms)
                SELECT $split, value, 0, $at FROM json_each($kept)
                UNION ALL SELECT $split, value, 1, $at FROM json_each($apart);
                """;
            command.Parameters.AddWithValue("$split", splitId);
            command.Parameters.AddWithValue("$kept", System.Text.Json.JsonSerializer.Serialize(kept));
            command.Parameters.AddWithValue("$apart", System.Text.Json.JsonSerializer.Serialize(apart));
            command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// The splits that name any of <paramref name="objectIds"/>, every side of each (<see cref="SplitOff"/>), or of split
    /// <paramref name="splitId"/> alone when it is given.
    /// </summary>
    public IReadOnlyList<SplitRow> Splits(IReadOnlyCollection<string> objectIds, string? splitId = null)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT split_id, object_id, apart FROM faces_group_splits
            WHERE split_id IN (SELECT s.split_id FROM faces_group_splits s WHERE s.object_id IN (SELECT value FROM json_each($objects)))
            AND ($split IS NULL OR split_id = $split)
            ORDER BY split_id, object_id;
            """;
        command.Parameters.AddWithValue("$objects", System.Text.Json.JsonSerializer.Serialize(objectIds));
        command.Parameters.AddWithValue("$split", (object?)splitId ?? DBNull.Value);
        var rows = new List<SplitRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new SplitRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) == 1));
        }

        return rows;
    }

    /// <summary>
    /// One face of a module's: the camera of its object and its crop file (null when it kept none); null when there is no such face
    /// (the picture of a face list's push).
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

    /// <summary>
    /// One camera's face events, newest first (the Faces screen's Recent sightings): at most <paramref name="limit"/> rows of
    /// <c>events_by_camera_type</c> (camera, source, kind, id) under <paramref name="below"/> and at or above <paramref name="floor"/>, each
    /// with whether its track still has a face of <paramref name="module"/> (through <c>enrichments_by_object</c>). The rows read are the
    /// rows given, whether or not their faces are kept: a page never scans past its budget.
    /// </summary>
    public IReadOnlyList<FaceEventRow> Events(string cameraId, string source, string kind, string module, string? below, string? floor, int limit)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.id, e.start_ms, e.data,
                EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = json_extract(e.data, '$.objectId') AND n.module = $module AND n.kind = 'face'),
                (SELECT l.value FROM enrichments l WHERE l.id = json_extract(e.data, '$.enrichmentId') AND l.module = $module AND l.kind = 'face'),
                (SELECT m.sample_id FROM faces_matched_samples m WHERE m.object_id = json_extract(e.data, '$.objectId')
                    AND m.identity_id = json_extract(e.data, '$.identityId'))
            FROM events e INDEXED BY events_by_camera_type
            WHERE e.camera_id = $camera AND e.source = $source AND e.kind = $kind
            AND ($below IS NULL OR e.id < $below) AND ($floor IS NULL OR e.id >= $floor)
            ORDER BY e.id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$below", (object?)below ?? DBNull.Value);
        command.Parameters.AddWithValue("$floor", (object?)floor ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);
        var rows = new List<FaceEventRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FaceEventRow(reader.GetString(0), cameraId, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), reader.GetString(2),
                reader.GetInt64(3) != 0, reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>
    /// The face events of these ids (a page of results' tracks), newest first, each with whether its track still has a face of
    /// <paramref name="module"/>; an id that is no face event of <paramref name="source"/> and <paramref name="kind"/> is left out.
    /// </summary>
    public IReadOnlyList<FaceEventRow> EventsByIds(IReadOnlyCollection<string> eventIds, string source, string kind, string module)
    {
        ArgumentNullException.ThrowIfNull(eventIds);
        if (eventIds.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string[] names = [.. eventIds.Select((_, n) => "$id" + n.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        command.CommandText = $"""
            SELECT e.id, e.camera_id, e.start_ms, e.data,
                EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = json_extract(e.data, '$.objectId') AND n.module = $module AND n.kind = 'face'),
                (SELECT l.value FROM enrichments l WHERE l.id = json_extract(e.data, '$.enrichmentId') AND l.module = $module AND l.kind = 'face'),
                (SELECT m.sample_id FROM faces_matched_samples m WHERE m.object_id = json_extract(e.data, '$.objectId')
                    AND m.identity_id = json_extract(e.data, '$.identityId'))
            FROM events e
            WHERE e.id IN ({string.Join(", ", names)}) AND e.source = $source AND e.kind = $kind AND e.camera_id IS NOT NULL
            ORDER BY e.id DESC;
            """;
        foreach ((string name, string id) in names.Zip(eventIds))
        {
            command.Parameters.AddWithValue(name, id);
        }

        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$module", module);
        var rows = new List<FaceEventRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new FaceEventRow(reader.GetString(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)), reader.GetString(3),
                reader.GetInt64(4) != 0, reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return rows;
    }

    /// <summary>
    /// The newest face vectors of <paramref name="module"/>, at most <paramref name="scan"/> of them by <c>embeddings_by_module_time</c>, whose
    /// face row still names its crop, each with the person its track names (a face of it with a <c>search_key</c>) or null: what unknown faces
    /// are grouped from, the named ones only linking, newest first, and whether the scan was read to its budget (older faces were left
    /// out). The caller drops small faces, cameras the user may not watch and unknown faces past their camera's retention.
    /// </summary>
    public (IReadOnlyList<UnknownFaceRow> Rows, bool ScanFull) Unknown(string module, int scan)
    {
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        bool full;
        using (SqliteCommand count = connection.CreateCommand())
        {
            // Whether the scan was read to its budget, so older faces were left out: the index alone, at most scan entries.
            count.CommandText = """
                SELECT count(*) FROM (SELECT 1 FROM embeddings INDEXED BY embeddings_by_module_time
                    WHERE module = $module AND owner_kind = 'object' AND kind = 'face' ORDER BY created_ms DESC LIMIT $scan);
                """;
            count.Parameters.AddWithValue("$module", module);
            count.Parameters.AddWithValue("$scan", scan);
            full = Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) >= scan;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT v.id, v.owner_id, o.camera_id, o.start_ms, v.created_ms, n.value, v.model, v.model_version, v.vector,
                (SELECT k.search_key FROM enrichments k WHERE k.object_id = v.owner_id AND k.module = $module AND k.kind = 'face' AND k.search_key IS NOT NULL
                 AND {Clear("k")} ORDER BY k.id LIMIT 1),
                n.at_ms
            FROM (SELECT id, owner_id, model, model_version, vector, created_ms FROM embeddings INDEXED BY embeddings_by_module_time
                  WHERE module = $module AND owner_kind = 'object' AND kind = 'face' ORDER BY created_ms DESC LIMIT $scan) v
            JOIN enrichments n ON n.id = v.id AND n.kind = 'face'
            JOIN objects o ON o.id = v.owner_id
            WHERE n.crop_ref IS NOT NULL
            ORDER BY v.created_ms DESC, v.id;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$scan", scan);
        var rows = new List<UnknownFaceRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new UnknownFaceRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetString(7),
                EmbeddingVectors.Decode((byte[])reader.GetValue(8)), reader.IsDBNull(9) ? null : reader.GetString(9))
            {
                Seen = reader.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)),
            });
        }

        return (rows, full);
    }

    internal static string FacesOfSql => $"""
        SELECT v.id, v.owner_id, o.camera_id, o.start_ms, v.created_ms, n.value, v.model, v.model_version, v.vector,
            (SELECT k.search_key FROM enrichments k WHERE k.object_id = v.owner_id AND k.module = $module AND k.kind = 'face' AND k.search_key IS NOT NULL
             AND {Clear("k")} ORDER BY k.id LIMIT 1),
            n.at_ms
        FROM embeddings v INDEXED BY embeddings_by_owner
        JOIN enrichments n ON n.id = v.id AND n.kind = 'face'
        JOIN objects o ON o.id = v.owner_id
        WHERE v.owner_kind = 'object' AND v.owner_id IN (SELECT value FROM json_each($objects)) AND v.kind = 'face' AND v.module = $module
        AND n.crop_ref IS NOT NULL
        ORDER BY v.created_ms DESC, v.id;
        """;

    /// <summary>
    /// The faces of the tracks <paramref name="objectIds"/> as <see cref="Unknown"/> reads them, whatever their age (PR 548: the sides
    /// of a split past the newest faces grouped still hold it), by <c>embeddings_by_owner</c>.
    /// </summary>
    public IReadOnlyList<UnknownFaceRow> FacesOf(string module, IReadOnlyCollection<string> objectIds)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(objectIds);
        if (objectIds.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = FacesOfSql;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$objects", System.Text.Json.JsonSerializer.Serialize(objectIds));
        var rows = new List<UnknownFaceRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new UnknownFaceRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)), reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetString(7),
                EmbeddingVectors.Decode((byte[])reader.GetValue(8)), reader.IsDBNull(9) ? null : reader.GetString(9))
            {
                Seen = reader.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)),
            });
        }

        return rows;
    }

    /// <summary>
    /// One unknown face (<see cref="Unknown"/>): its row id (its vector's), its track, camera, the track's start, when it was made, its
    /// value (quality, size, <c>small</c>), its vector with the model that made it, and the person its track names (null when none).
    /// </summary>
    public sealed record UnknownFaceRow(string Id, string ObjectId, string CameraId, DateTimeOffset At, DateTimeOffset Created, string? Value, string Model,
        string ModelVersion, IReadOnlyList<float> Vector, string? NamedAs)
    {
        /// <summary>The moment the face was seen (its frame); null when it was not stored.</summary>
        public DateTimeOffset? Seen { get; init; }
    }

    /// <summary>
    /// One face event (<see cref="Events"/>): its id, camera, start, data as stored, whether its track still has a face, and the stored value
    /// of the face it leads with (its <c>enrichmentId</c>, the one shown and the one a name rests on); null when that face is gone; and the
    /// sample its name matched (<see cref="SetMatched"/>), null when it names no one or was decided before the sample was kept.
    /// </summary>
    public sealed record FaceEventRow(string Id, string CameraId, DateTimeOffset Start, string Data, bool HasFace, string? LeadValue = null,
        string? MatchedSampleId = null);

    /// <summary>Whether <paramref name="id"/> is a face of <paramref name="module"/> whose track named nobody (an unknown face's picture).</summary>
    public bool IsUnknownFace(string module, string id)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT EXISTS (SELECT 1 FROM enrichments n WHERE n.id = $id AND n.module = $module AND n.kind = 'face' AND {Clear("n")}
                AND NOT EXISTS (SELECT 1 FROM enrichments k WHERE k.object_id = n.object_id AND k.module = $module AND k.kind = 'face' AND k.search_key IS NOT NULL
                    AND {Clear("k")}));
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$module", module);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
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

    /// <summary>The objects with a face of <paramref name="module"/> that named <paramref name="identityId"/> (a person's delete).</summary>
    public IReadOnlyList<string> NamingObjects(string identityId, string module)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT object_id FROM enrichments WHERE kind = 'face' AND search_key = $identity AND module = $module ORDER BY object_id;";
        command.Parameters.AddWithValue("$identity", identityId);
        command.Parameters.AddWithValue("$module", module);
        return ReadIds(command);
    }

    /// <summary>
    /// Makes the faces of <paramref name="module"/> that named <paramref name="fromId"/> name <paramref name="intoId"/> (a merge of two people):
    /// by the search key, exactly. How many changed; none the second time.
    /// </summary>
    public int Repoint(string fromId, string intoId, string module)
    {
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(intoId);
        ArgumentNullException.ThrowIfNull(module);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE enrichments SET search_key = $into WHERE kind = 'face' AND module = $module AND search_key = $from;";
            command.Parameters.AddWithValue("$from", fromId);
            command.Parameters.AddWithValue("$into", intoId);
            command.Parameters.AddWithValue("$module", module);
            int changed = command.ExecuteNonQuery();
            RepointCorrections(connection, transaction, fromId, intoId);
            return changed;
        });
    }

    /// <summary>One face event that claims a person (<see cref="Claiming"/>): its id, its track and its camera.</summary>
    public sealed record ClaimRow(string EventId, string? ObjectId, string? CameraId);

    /// <summary>
    /// The face events (<paramref name="source"/>, <paramref name="kind"/>) whose data names <paramref name="identityId"/> under
    /// <paramref name="identityKey"/> or suggests them under <paramref name="suggestionKey"/> (a JSON object with its own <c>identityId</c>),
    /// compared exactly, never by a pattern: what a person's delete rewrites, and how it finds the sightings a suggestion alone ties
    /// to them, since a suggestion carries no search key.
    /// </summary>
    public IReadOnlyList<ClaimRow> Claiming(string identityId, string source, string kind, string identityKey, string suggestionKey, string objectKey)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, json_extract(data, $object), camera_id FROM events
            WHERE source = $source AND kind = $kind AND json_valid(data) AND (
                json_extract(data, $identity) = $id
                OR (json_valid(json_extract(data, $suggestion)) AND json_extract(json_extract(data, $suggestion), '$.identityId') = $id))
            ORDER BY id;
            """;
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", identityId);
        command.Parameters.AddWithValue("$identity", "$." + identityKey);
        command.Parameters.AddWithValue("$suggestion", "$." + suggestionKey);
        command.Parameters.AddWithValue("$object", "$." + objectKey);
        var rows = new List<ClaimRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new ClaimRow(reader.GetString(0), reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>Whether a face of <paramref name="module"/> on <paramref name="objectId"/> names anyone (has a search key).</summary>
    public bool IsNamed(string objectId, string module)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(module);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM enrichments WHERE object_id = $object AND module = $module AND kind = 'face' AND search_key IS NOT NULL);";
        command.Parameters.AddWithValue("$object", objectId);
        command.Parameters.AddWithValue("$module", module);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>The cameras of the objects there are among <paramref name="objectIds"/>, each once, sorted.</summary>
    public IReadOnlyList<string> CamerasOf(IReadOnlyCollection<string> objectIds)
    {
        ArgumentNullException.ThrowIfNull(objectIds);
        var cameras = new SortedSet<string>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        foreach (string objectId in objectIds.Distinct(StringComparer.Ordinal))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT camera_id FROM objects WHERE id = $object;";
            command.Parameters.AddWithValue("$object", objectId);
            if (command.ExecuteScalar() is string camera)
            {
                cameras.Add(camera);
            }
        }

        return [.. cameras];
    }

    /// <summary>
    /// The cameras of the tracks with a face that named <paramref name="identityId"/> (its <c>search_key</c>, through <c>enrichments_by_key</c>):
    /// where a face's claim names them, so whoever may read one of those faces is shown the person.
    /// </summary>
    public IReadOnlyList<string> NamingCameras(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT o.camera_id FROM enrichments n JOIN objects o ON o.id = n.object_id
            WHERE n.kind = 'face' AND n.search_key = $identity ORDER BY o.camera_id;
            """;
        command.Parameters.AddWithValue("$identity", identityId);
        return ReadIds(command);
    }

    /// <summary>
    /// The people named by a face of a track on one of <paramref name="cameraIds"/> (their <c>search_key</c>), each once: who a viewer of
    /// those cameras is shown through a face, read in one query for a whole list (no query per person).
    /// </summary>
    public IReadOnlySet<string> NamedOn(IReadOnlyCollection<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(cameraIds);
        if (cameraIds.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string[] names = [.. cameraIds.Select((_, n) => "$camera" + n.ToString(CultureInfo.InvariantCulture))];
        command.CommandText = $"""
            SELECT DISTINCT n.search_key FROM enrichments n JOIN objects o ON o.id = n.object_id
            WHERE n.kind = 'face' AND n.search_key IS NOT NULL AND o.camera_id IN ({string.Join(", ", names)});
            """;
        foreach ((string name, string camera) in names.Zip(cameraIds))
        {
            command.Parameters.AddWithValue(name, camera);
        }

        var named = new HashSet<string>(StringComparer.Ordinal);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            named.Add(reader.GetString(0));
        }

        return named;
    }

    /// <summary>How many of one camera's tracks a face named a person on, and the start of the latest (Unix ms).</summary>
    public sealed record SeenOn(string IdentityId, string CameraId, int Tracks, long LastMs);

    /// <summary>
    /// The People tab's "seen": per person and camera, the tracks whose clear faces named them (the search key the ingest
    /// writes, one per track however many of its crops carry it) and the latest one's start, on the cameras given only. One grouped read
    /// over the <c>enrichments_by_key</c> index: as many rows as named faces are kept, never a scan of the events.
    /// </summary>
    public IReadOnlyList<SeenOn> Seen(IReadOnlyCollection<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(cameraIds);
        if (cameraIds.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string[] names = [.. cameraIds.Select((_, n) => "$camera" + n.ToString(CultureInfo.InvariantCulture))];
        command.CommandText = $"""
            SELECT n.search_key, o.camera_id, COUNT(DISTINCT o.id), MAX(o.start_ms) FROM enrichments n INDEXED BY enrichments_by_key
            JOIN objects o ON o.id = n.object_id
            WHERE n.kind = 'face' AND n.search_key IS NOT NULL AND {Clear("n")} AND o.camera_id IN ({string.Join(", ", names)})
            GROUP BY n.search_key, o.camera_id;
            """;
        foreach ((string name, string camera) in names.Zip(cameraIds))
        {
            command.Parameters.AddWithValue(name, camera);
        }

        var seen = new List<SeenOn>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            seen.Add(new SeenOn(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
        }

        return seen;
    }

    /// <summary>
    /// Deletes every face enrichment and face vector of <paramref name="objectIds"/> (a deleted person's sightings), and then the
    /// crop files they named. The objects and their events stay. Returns how many rows went.
    /// </summary>
    public int DeleteObjects(IReadOnlyCollection<string> objectIds) => DeleteObjects(objectIds, null);

    /// <summary>
    /// As <see cref="DeleteObjects(IReadOnlyCollection{string})"/>, only the face rows and vectors of <paramref name="module"/> (a person's
    /// delete): another module's rows on the same objects stay, whatever their kind. With a module the log is not emptied
    /// here: the person's delete empties it once at its end (<see cref="Checkpoint"/>).
    /// </summary>
    public int DeleteObjects(IReadOnlyCollection<string> objectIds, string? module)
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
            return DeleteFaceRows(connection, transaction, [.. objectIds.Distinct(StringComparer.Ordinal)], files, module);
        });
        Finish(rows, files, FaceHolds.None, checkpoint: module is null);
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
    private static int DeleteFaceRows(SqliteConnection connection, SqliteTransaction transaction, List<string> objectIds, List<string> files,
        string? module = null)
    {
        int rows = 0;
        for (int at = 0; at < objectIds.Count; at += Batch)
        {
            int count = Math.Min(Batch, objectIds.Count - at);
            string names = string.Join(", ", Enumerable.Range(0, count).Select(n => "$o" + n.ToString(CultureInfo.InvariantCulture)));
            using (SqliteCommand enrichments = Command(connection, transaction, objectIds, at, count))
            {
                enrichments.Parameters.AddWithValue("$module", (object?)module ?? DBNull.Value);
#pragma warning disable CA2100 // Only parameter names are put into the statement.
                enrichments.CommandText = $"DELETE FROM enrichments WHERE object_id IN ({names}) AND kind = 'face' AND ($module IS NULL OR module = $module) RETURNING crop_ref;";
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
            vectors.Parameters.AddWithValue("$module", (object?)module ?? DBNull.Value);
#pragma warning disable CA2100 // Only parameter names are put into the statement.
            vectors.CommandText = $"DELETE FROM embeddings WHERE owner_kind = 'object' AND owner_id IN ({names}) AND kind = 'face' AND ($module IS NULL OR module = $module);";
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
    /// <param name="checkpoint">False for a person's delete, which empties the log once at its end, off a request when a reader holds it.</param>
    private void Finish(int rows, List<string> files, FaceHolds holds, bool checkpoint = true)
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
            if (rows > 0 && checkpoint)
            {
                WalCheckpoint.Truncate(database.Connect);
            }
        }
    }

    /// <summary>Empties the log, so no page a delete freed or an update replaced keeps face data there (a person's delete).</summary>
    /// <param name="patient">Tried a few times with short waits (off a request); otherwise once, never waiting.</param>
    /// <returns>True when the log was emptied.</returns>
    public bool Checkpoint(bool patient) => patient ? WalCheckpoint.Truncate(database.Connect) : WalCheckpoint.TryOnce(database.Connect);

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
