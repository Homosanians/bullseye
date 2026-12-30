using System.Security.Cryptography;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One vector a model made of an object or a scene (the designed <c>embeddings</c>, plus its id and module): a face of a sighting,
/// a body or an image, with the model and version that made it.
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
    DateTimeOffset Created)
{
    /// <summary>The recorded stream the vector was read from, <c>main</c> or <c>sub</c>; null when it was not said.</summary>
    public string? Stream { get; init; }
}

/// <summary>
/// The vectors of our objects and scenes: <c>embeddings</c> in <c>logs.sqlite</c>. Every row carries the module that
/// made it, so a module's data delete takes its vectors (<see cref="Modules.ModuleData"/>); an object's vectors go with it in the events
/// purge (<see cref="EventStore.Purge"/>). A vector of an object is written only while its object is there, in the same writer as the
/// purge, so a late result leaves no vector the purge would never see. May be used from several threads at once.
/// </summary>
public sealed class EmbeddingStore(LogDatabase database, TimeProvider time)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    internal const string Columns = "id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms";

    /// <summary>A new embedding id: a global id that sorts by when it was made.</summary>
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

    /// <summary>Writes one vector in the caller's transaction (<see cref="EnrichmentStore.WriteAnswer"/>); with <paramref name="orIgnore"/> one already there is left as it is.</summary>
    internal static void Insert(SqliteConnection connection, SqliteTransaction transaction, Embedding embedding, bool orIgnore)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"INSERT {(orIgnore ? "OR IGNORE " : string.Empty)}INTO embeddings ({Columns}, stream) VALUES ($id, $ownerKind, $owner, $module, $kind, $model, $version, $dim, $vector, $created, $stream);";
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
        command.Parameters.AddWithValue("$stream", (object?)embedding.Stream ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    // The index is named: for the order asked, SQLite would else read every vector of the kind.
    internal const string NewestModelSql = """
        SELECT model, model_version, created_ms, id FROM embeddings INDEXED BY embeddings_by_owner
        WHERE owner_kind = $ownerKind AND owner_id = $owner AND kind = $kind
        ORDER BY created_ms DESC, id DESC LIMIT 1;
        """;

    /// <summary>
    /// The model and version of the newest vector of <paramref name="kind"/> (by its made time, then id) among the owners'; null when
    /// none has one. Reads no vector.
    /// </summary>
    public (string Model, string ModelVersion)? NewestModel(string ownerKind, IEnumerable<string> ownerIds, string kind)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerIds);
        ArgumentNullException.ThrowIfNull(kind);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = NewestModelSql;
        command.Parameters.AddWithValue("$ownerKind", ownerKind);
        command.Parameters.AddWithValue("$kind", kind);
        SqliteParameter owner = command.Parameters.Add("$owner", SqliteType.Text);
        (string Model, string ModelVersion, long Created, string Id)? newest = null;
        foreach (string ownerId in ownerIds)
        {
            owner.Value = ownerId;
            using SqliteDataReader reader = command.ExecuteReader();
            if (reader.Read() && (newest is not { } best || reader.GetInt64(2) > best.Created
                || (reader.GetInt64(2) == best.Created && string.CompareOrdinal(reader.GetString(3), best.Id) > 0)))
            {
                newest = (reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3));
            }
        }

        return newest is { } found ? (found.Model, found.ModelVersion) : null;
    }

    /// <summary>The vectors of one owner, of one kind when <paramref name="kind"/> is given, oldest first.</summary>
    public IReadOnlyList<Embedding> ForOwner(string ownerKind, string ownerId, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns}, stream FROM embeddings WHERE owner_kind = $ownerKind AND owner_id = $owner AND ($kind IS NULL OR kind = $kind)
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
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)))
            {
                Stream = reader.IsDBNull(10) ? null : reader.GetString(10),
            });
        }

        return rows;
    }
}
