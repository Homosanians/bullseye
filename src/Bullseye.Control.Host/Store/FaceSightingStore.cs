using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The face data of sightings in <c>logs.sqlite</c> (1h Task 3, D6): per crop kept, one <c>enrichments</c> row of kind <c>face</c>
/// naming its crop file, and the crops' vectors in <c>embeddings</c> (owner an object, kind <c>face</c>). Rows are found by their kind,
/// never by the module that wrote them: the core names no module (the amendment). A face enrichment's <c>search_key</c> is the id of the identity it named, null while the face is unknown. This is
/// where that data is deleted short of the events purge and the module delete: a person's sightings (D11), unknown faces after
/// <c>analysis.unknown_face_days</c>, and the vectors of unnamed faces after <see cref="Bullseye.Control.Domain.Settings.SettingPaths.FaceEmbeddingDays"/> (the callers turn
/// the settings into cutoffs, Task 8). A person's gallery is not here: it is <see cref="FaceSampleStore"/>'s. Every delete takes the
/// rows in one transaction and the crop files they named after it commits. May be used from several threads at once.
/// </summary>
public sealed class FaceSightingStore(LogDatabase database, IEnrichmentCrops? crops = null)
{
    /// <summary>The kind of a face enrichment and a face vector.</summary>
    public const string Kind = "face";

    private const int Batch = 500;

    /// <summary>A face row of an object that named an identity (its <c>search_key</c>).</summary>
    private static string Named(string owner) =>
        $"EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = {owner} AND n.kind = 'face' AND n.search_key IS NOT NULL)";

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
        Finish(rows, files);
        return rows;
    }

    /// <summary>
    /// Unknown-face retention (<c>analysis.unknown_face_days</c>): deletes the face crops and vectors of every object, on
    /// <paramref name="cameraId"/> or on any camera when null, all of whose face data (every crop and vector) was made before
    /// <paramref name="before"/> and none of whose faces named an identity. An object with one face newer than the cutoff keeps all of
    /// them until that one ages out too. Returns how many rows went.
    /// </summary>
    public int SweepUnknown(string? cameraId, DateTimeOffset before)
    {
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
                GROUP BY face.owner HAVING max(face.created_ms) < $before;
                """;
            select.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            select.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
            return DeleteFaceRows(connection, transaction, ReadIds(select), files);
        });
        Finish(rows, files);
        return rows;
    }

    /// <summary>
    /// Face vector retention (<see cref="Bullseye.Control.Domain.Settings.SettingPaths.FaceEmbeddingDays"/>): deletes the face vectors made before <paramref name="before"/> of
    /// objects, on <paramref name="cameraId"/> or on any camera when null, none of whose faces named an identity. Their crops stay
    /// (unknown-face retention decides those); an enrolled person's gallery vectors are never here. Returns how many vectors went.
    /// </summary>
    public int SweepVectors(string? cameraId, DateTimeOffset before)
    {
        int rows = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                DELETE FROM embeddings WHERE kind = 'face' AND owner_kind = 'object' AND created_ms < $before
                AND ($camera IS NULL OR EXISTS (SELECT 1 FROM objects o WHERE o.id = embeddings.owner_id AND o.camera_id = $camera))
                AND NOT {Named("embeddings.owner_id")};
                """;
            command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
            return command.ExecuteNonQuery();
        });
        Finish(rows, []);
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
    private void Finish(int rows, List<string> files)
    {
        if (files.Count > 0)
        {
            crops?.Delete([.. files.Distinct(StringComparer.Ordinal)]);
        }

        if (rows > 0)
        {
            WalCheckpoint.Truncate(database.Connect);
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
