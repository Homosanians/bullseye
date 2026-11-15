using System.Security.Cryptography;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One vector a model made of an object or a scene (the spec's <c>embeddings</c>, plus its id and module): a face of a sighting (1h),
/// later a body (1i) or an image (1g), with the model and version that made it (VMS-5).
/// </summary>
/// <param name="OwnerKind"><c>object</c> or <c>scene</c>.</param>
public sealed record Embedding(
    string Id,
    string OwnerKind,
    string OwnerId,
    string Module,
    string Kind,
    string Model,
    string ModelVersion,
    IReadOnlyList<float> Vector,
    DateTimeOffset Created);

/// <summary>
/// The vectors of our objects and scenes: <c>embeddings</c> in <c>logs.sqlite</c> (1h Task 3, Q3). Every row carries the module that
/// made it, so a module's data delete takes its vectors (<see cref="Modules.ModuleData"/>); an object's vectors go with it in the events
/// purge (<see cref="EventStore.Purge"/>). A vector of an object is written only while its object is there, in the same writer as the
/// purge, so a late result leaves no vector the purge would never see. May be used from several threads at once.
/// </summary>
public sealed class EmbeddingStore(LogDatabase database, TimeProvider time)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    internal const string Columns = "id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms";

    /// <summary>A new embedding id: a global id (1d D30) that sorts by when it was made.</summary>
    public string NewId() => GlobalIds.New(time.GetUtcNow(), Random);

    /// <summary>Adds one vector; one of an object only while its object is there. False when it is gone: nothing is written.</summary>
    public bool Add(Embedding embedding)
    {
        ArgumentNullException.ThrowIfNull(embedding);
        byte[] vector = EmbeddingVectors.Encode(embedding.Vector);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO embeddings ({Columns})
                SELECT $id, $ownerKind, $owner, $module, $kind, $model, $version, $dim, $vector, $created
                WHERE $ownerKind <> 'object' OR EXISTS (SELECT 1 FROM objects WHERE id = $owner);
                """;
            command.Parameters.AddWithValue("$id", embedding.Id);
            command.Parameters.AddWithValue("$ownerKind", embedding.OwnerKind);
            command.Parameters.AddWithValue("$owner", embedding.OwnerId);
            command.Parameters.AddWithValue("$module", embedding.Module);
            command.Parameters.AddWithValue("$kind", embedding.Kind);
            command.Parameters.AddWithValue("$model", embedding.Model);
            command.Parameters.AddWithValue("$version", embedding.ModelVersion);
            command.Parameters.AddWithValue("$dim", embedding.Vector.Count);
            command.Parameters.AddWithValue("$vector", vector);
            command.Parameters.AddWithValue("$created", embedding.Created.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>
    /// Adds the vectors of one object in one transaction while it is there, a row whose id is there already left as it is: a job tried
    /// again after its rows committed adds nothing twice (1g Task 6). False when the object is gone: nothing is written.
    /// </summary>
    public bool AddAll(IReadOnlyList<Embedding> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return true;
        }

        OneObject(rows);
        return database.Write((connection, transaction) =>
        {
            if (!ObjectThere(connection, transaction, rows[0].OwnerId))
            {
                return false;
            }

            foreach (Embedding row in rows)
            {
                Insert(connection, transaction, row, orIgnore: true);
            }

            return true;
        });
    }

    /// <summary>
    /// Replaces an object's vectors of one module and kind by <paramref name="fresh"/> in one transaction (1f D15, 1g D18: a re-index).
    /// False when the object is gone: nothing is written.
    /// </summary>
    public bool Replace(string objectId, string module, string kind, IReadOnlyList<Embedding> fresh)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(fresh);
        if (fresh.Any(row => row.OwnerKind != "object" || row.OwnerId != objectId || row.Module != module || row.Kind != kind))
        {
            throw new ArgumentException("Every new vector must be of the object, module and kind it replaces.", nameof(fresh));
        }

        return database.Write((connection, transaction) =>
        {
            if (!ObjectThere(connection, transaction, objectId))
            {
                return false;
            }

            using (SqliteCommand delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM embeddings WHERE owner_kind = 'object' AND owner_id = $owner AND kind = $kind AND module = $module;";
                delete.Parameters.AddWithValue("$owner", objectId);
                delete.Parameters.AddWithValue("$kind", kind);
                delete.Parameters.AddWithValue("$module", module);
                delete.ExecuteNonQuery();
            }

            foreach (Embedding row in fresh)
            {
                Insert(connection, transaction, row, orIgnore: true);
            }

            return true;
        });
    }

    private static void OneObject(IReadOnlyList<Embedding> rows)
    {
        if (rows.Any(row => row.OwnerKind != "object" || row.OwnerId != rows[0].OwnerId))
        {
            throw new ArgumentException("Every vector must be of one object.", nameof(rows));
        }
    }

    private static bool ObjectThere(SqliteConnection connection, SqliteTransaction transaction, string objectId)
    {
        using SqliteCommand exists = connection.CreateCommand();
        exists.Transaction = transaction;
        exists.CommandText = "SELECT EXISTS (SELECT 1 FROM objects WHERE id = $object);";
        exists.Parameters.AddWithValue("$object", objectId);
        return Convert.ToInt64(exists.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    internal static void Insert(SqliteConnection connection, SqliteTransaction transaction, Embedding embedding, bool orIgnore)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT {(orIgnore ? "OR IGNORE " : string.Empty)}INTO embeddings ({Columns}) VALUES ($id, $ownerKind, $owner, $module, $kind, $model, $version, $dim, $vector, $created);";
        command.Parameters.AddWithValue("$id", embedding.Id);
        command.Parameters.AddWithValue("$ownerKind", embedding.OwnerKind);
        command.Parameters.AddWithValue("$owner", embedding.OwnerId);
        command.Parameters.AddWithValue("$module", embedding.Module);
        command.Parameters.AddWithValue("$kind", embedding.Kind);
        command.Parameters.AddWithValue("$model", embedding.Model);
        command.Parameters.AddWithValue("$version", embedding.ModelVersion);
        command.Parameters.AddWithValue("$dim", embedding.Vector.Count);
        command.Parameters.AddWithValue("$vector", EmbeddingVectors.Encode(embedding.Vector));
        command.Parameters.AddWithValue("$created", embedding.Created.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>The vectors of one owner, of one kind when <paramref name="kind"/> is given, oldest first.</summary>
    public IReadOnlyList<Embedding> ForOwner(string ownerKind, string ownerId, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM embeddings WHERE owner_kind = $ownerKind AND owner_id = $owner AND ($kind IS NULL OR kind = $kind)
            ORDER BY created_ms, id;
            """;
        command.Parameters.AddWithValue("$ownerKind", ownerKind);
        command.Parameters.AddWithValue("$owner", ownerId);
        command.Parameters.AddWithValue("$kind", (object?)kind ?? DBNull.Value);
        var rows = new List<Embedding>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new Embedding(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                EmbeddingVectors.Decode((byte[])reader.GetValue(8)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9))));
        }

        return rows;
    }
}
