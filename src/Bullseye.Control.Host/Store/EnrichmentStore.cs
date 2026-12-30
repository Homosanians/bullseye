using System.Security.Cryptography;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One enrichment of one of our objects: what a module's model said about it, with the model and its version, the
/// value as JSON per kind, and the folded search key and crop when the kind has them.
/// </summary>
/// <param name="Source">What the enrichment was made from, e.g. <c>recorded</c> for the recorded main stream.</param>
/// <param name="At">The moment of the footage it was read at, when it was one.</param>
/// <param name="Windows">Where its crop and context picture were cut from, as <c>{"crop":[x,y,w,h],"context":[x,y,w,h]}</c> in fractions of the
/// frame (<see cref="EnrichmentWindows"/>); null from an older AI host. A camera's privacy masks are laid over the pictures by it.</param>
public sealed record Enrichment(
    string Id,
    string ObjectId,
    string Module,
    string Kind,
    string Source,
    string Model,
    string ModelVersion,
    string Value,
    double? Confidence,
    string? SearchKey,
    string? CropRef,
    DateTimeOffset? At,
    DateTimeOffset Created,
    string? Windows = null);

/// <summary>Where the crops an enrichment names are deleted, after the rows naming them are gone (the crop store).</summary>
public interface IEnrichmentCrops
{
    void Delete(IReadOnlyList<string> cropRefs);

    /// <summary>
    /// Removes the folders of one owner under one top folder (a module's, or its gallery's) that hold no file (a deleted person's gallery folder).
    /// Never a file, and never another owner's folder. A store without folders has nothing to do.
    /// </summary>
    void DeleteEmptyFolders(string folder, string owner)
    {
    }

    /// <summary>
    /// The refs of the crops in one owner's folder under one top folder (a deleted person's gallery), so
    /// files a stop left after their rows went can be found by the owner. A store without folders has none.
    /// </summary>
    IReadOnlyList<string> CropsOf(string folder, string owner) => [];

    /// <summary>
    /// Copies one crop into another owner's folder under the same top folder (a merged person's sample into the person who absorbs them)
    /// and returns the copy's ref; null when the crop is not there. A store without folders keeps the ref as it is.
    /// </summary>
    string? CopyTo(string reference, string owner) => reference;
}

/// <summary>
/// The enrichments of our objects: <c>enrichments</c> in <c>logs.sqlite</c>. Every row carries the module that made it
///, so a module's data is deleted by its manifest (<see cref="Modules.ModuleData"/>). Rows go with their objects in the events
/// purge (<see cref="EventStore.Purge"/>), so a read follows event retention. A row is written only while its object is there,
/// in the same writer as the purge, so a result that lands after its object was purged leaves no row the purge would never see; its
/// crop goes to <paramref name="crops"/>. May be used from several threads at once.
/// </summary>
public sealed class EnrichmentStore(LogDatabase database, TimeProvider time, IEnrichmentCrops? crops = null)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string Columns = "id, object_id, module, kind, source, model, model_version, value, confidence, search_key, crop_ref, at_ms, created_ms";

    /// <summary>A new enrichment id: a global id that sorts by when it was made.</summary>
    public string NewId() => GlobalIds.New(time.GetUtcNow(), Random);

    /// <summary>
    /// Adds one enrichment while its object is there. False when the object is gone (purged while the result was on its way): nothing
    /// is written and its crop is deleted.
    /// </summary>
    public bool Add(Enrichment enrichment)
    {
        ArgumentNullException.ThrowIfNull(enrichment);
        bool added = database.Write((connection, transaction) => Insert(connection, transaction, enrichment));
        if (!added && enrichment.CropRef is { } crop)
        {
            crops?.Delete([crop]);
        }

        return added;
    }

    /// <summary>
    /// Adds the enrichments of one object in one transaction while it is there, a row whose id is there already left as it is: a job tried
    /// again after its rows committed (its answer stored, its removal from the queue not) adds nothing twice. False when the object is
    /// gone: nothing is written and every crop of <paramref name="rows"/> is deleted.
    /// </summary>
    public bool AddAll(IReadOnlyList<Enrichment> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return true;
        }

        if (rows.Any(row => row.ObjectId != rows[0].ObjectId))
        {
            throw new ArgumentException("Every row must be of one object.", nameof(rows));
        }

        bool there = database.Write((connection, transaction) =>
        {
            using (SqliteCommand exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT EXISTS (SELECT 1 FROM objects WHERE id = $object);";
                exists.Parameters.AddWithValue("$object", rows[0].ObjectId);
                if (Convert.ToInt64(exists.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
                {
                    return false;
                }
            }

            foreach (Enrichment row in rows)
            {
                Insert(connection, transaction, row, orIgnore: true);
            }

            return true;
        });
        if (!there)
        {
            crops?.Delete([.. rows.Select(row => row.CropRef).OfType<string>()]);
        }

        return there;
    }

    /// <summary>
    /// Replaces the object's enrichments of one module and kind by <paramref name="fresh"/> in one transaction (a re-index, or a
    /// later pass that read better). Returns the crops the old rows named and the new ones do not, for the caller to delete after.
    /// When the object is gone nothing is written, and every crop of <paramref name="fresh"/> is returned with them.
    /// </summary>
    public IReadOnlyList<string> Replace(string objectId, string module, string kind, IReadOnlyList<Enrichment> fresh)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(fresh);
        if (fresh.Any(row => row.ObjectId != objectId || row.Module != module || row.Kind != kind))
        {
            throw new ArgumentException("Every new row must be of the object, module and kind it replaces.", nameof(fresh));
        }

        return database.Write((connection, transaction) =>
        {
            var gone = new List<string>();
            using (SqliteCommand delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM enrichments WHERE object_id = $object AND module = $module AND kind = $kind RETURNING crop_ref;";
                delete.Parameters.AddWithValue("$object", objectId);
                delete.Parameters.AddWithValue("$module", module);
                delete.Parameters.AddWithValue("$kind", kind);
                using SqliteDataReader reader = delete.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        gone.Add(reader.GetString(0));
                    }
                }
            }

            var kept = new HashSet<string>(StringComparer.Ordinal);
            foreach (Enrichment row in fresh)
            {
                if (Insert(connection, transaction, row) && row.CropRef is { } crop)
                {
                    kept.Add(crop);
                }
                else if (row.CropRef is { } orphan)
                {
                    gone.Add(orphan);
                }
            }

            return (IReadOnlyList<string>)[.. gone.Where(crop => !kept.Contains(crop)).Distinct(StringComparer.Ordinal)];
        });
    }

    // Both name their index: SQLite would else read all of the module's vectors to find one track's.
    internal const string VectorCountSql =
        "SELECT COUNT(*) FROM embeddings INDEXED BY embeddings_by_owner WHERE owner_kind = 'object' AND owner_id = $object AND kind = $kind AND module = $module;";

    internal const string DeleteVectorsSql =
        "DELETE FROM embeddings INDEXED BY embeddings_by_owner WHERE owner_kind = 'object' AND owner_id = $object AND kind = $vectorKind AND module = $module";

    /// <summary>How many vectors of this module and kind the object has (those <see cref="WriteAnswer"/> keeps beside its rows).</summary>
    public int VectorCount(string objectId, string module, string vectorKind)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = VectorCountSql;
        command.Parameters.AddWithValue("$object", objectId);
        command.Parameters.AddWithValue("$kind", vectorKind);
        command.Parameters.AddWithValue("$module", module);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The object's enrichments, of one module when <paramref name="module"/> is given, oldest first.</summary>
    public IReadOnlyList<Enrichment> ForObject(string objectId, string? module = null)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM enrichments WHERE object_id = $object AND ($module IS NULL OR module = $module) ORDER BY created_ms, id;";
        command.Parameters.AddWithValue("$object", objectId);
        command.Parameters.AddWithValue("$module", (object?)module ?? DBNull.Value);
        return Read(command);
    }

    /// <summary>The enrichments of one kind whose folded search key is exactly <paramref name="searchKey"/>, newest first.</summary>
    public IReadOnlyList<Enrichment> ByKey(string kind, string searchKey, int limit)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(searchKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM enrichments WHERE kind = $kind AND search_key = $key ORDER BY id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$key", searchKey);
        command.Parameters.AddWithValue("$limit", limit);
        return Read(command);
    }

    /// <summary>
    /// As <see cref="ByKey"/>, only the rows seen (made, when not said) from <paramref name="from"/> to <paramref name="to"/>, both included,
    /// newest first, at most <paramref name="limit"/>.
    /// </summary>
    public IReadOnlyList<Enrichment> ByKeyBetween(string kind, string searchKey, DateTimeOffset from, DateTimeOffset to, int limit)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(searchKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM enrichments INDEXED BY enrichments_by_key
            WHERE kind = $kind AND search_key = $key AND coalesce(at_ms, created_ms) BETWEEN $from AND $to
            ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$key", searchKey);
        command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$limit", limit);
        return Read(command);
    }

    /// <summary>
    /// Stores one job's answer about one object, its rows of <paramref name="kind"/> and its vectors of <paramref name="vectorKind"/>, in
    /// one transaction: added, a row or vector already there left as it is (a job tried again), or with
    /// <paramref name="replace"/> (a re-index) the object's rows and vectors of the module and those kinds replaced, none kept when the
    /// answer has none. False when the object is gone, checked in the same transaction: nothing is written. Rows with crops are not
    /// taken: their files are the caller's. With <paramref name="replaceSubVectors"/> only the object's vectors read from the sub stream go first:
    /// what an answer read from that stream may take the place of.
    /// </summary>
    public bool WriteAnswer(string objectId, string module, string kind, IReadOnlyList<Enrichment> rows, string vectorKind, IReadOnlyList<Embedding> vectors,
        bool replace, bool replaceSubVectors = false)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(vectorKind);
        ArgumentNullException.ThrowIfNull(vectors);
        if (rows.Any(row => row.ObjectId != objectId || row.Module != module || row.Kind != kind || row.CropRef is not null)
            || vectors.Any(vector => vector.OwnerKind != "object" || vector.OwnerId != objectId || vector.Module != module || vector.Kind != vectorKind))
        {
            throw new ArgumentException("Every row and vector must be of the object, module and kind given, and no row may name a crop.");
        }

        return database.Write((connection, transaction) =>
        {
            using (SqliteCommand exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText = "SELECT EXISTS (SELECT 1 FROM objects WHERE id = $object);";
                exists.Parameters.AddWithValue("$object", objectId);
                if (Convert.ToInt64(exists.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
                {
                    return false;
                }
            }

            if (replace)
            {
                using SqliteCommand delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM enrichments WHERE object_id = $object AND module = $module AND kind = $kind; " + DeleteVectorsSql + ";";
                delete.Parameters.AddWithValue("$object", objectId);
                delete.Parameters.AddWithValue("$module", module);
                delete.Parameters.AddWithValue("$kind", kind);
                delete.Parameters.AddWithValue("$vectorKind", vectorKind);
                delete.ExecuteNonQuery();
            }

            if (replaceSubVectors)
            {
                using SqliteCommand delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = DeleteVectorsSql + " AND stream = 'sub';";
                delete.Parameters.AddWithValue("$object", objectId);
                delete.Parameters.AddWithValue("$module", module);
                delete.Parameters.AddWithValue("$vectorKind", vectorKind);
                delete.ExecuteNonQuery();
            }

            foreach (Enrichment row in rows)
            {
                Insert(connection, transaction, row, orIgnore: true);
            }

            foreach (Embedding vector in vectors)
            {
                EmbeddingStore.Insert(connection, transaction, vector, orIgnore: true);
            }

            return true;
        });
    }

    /// <summary>Writes the row if its object is there; false when it is not.</summary>
    internal static bool Insert(SqliteConnection connection, SqliteTransaction transaction, Enrichment row, bool orIgnore = false)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT {(orIgnore ? "OR IGNORE " : string.Empty)}INTO enrichments ({Columns}, windows)
            SELECT $id, $object, $module, $kind, $source, $model, $version, $value, $confidence, $key, $crop, $at, $created, $windows
            WHERE EXISTS (SELECT 1 FROM objects WHERE id = $object);
            """;
        command.Parameters.AddWithValue("$id", row.Id);
        command.Parameters.AddWithValue("$object", row.ObjectId);
        command.Parameters.AddWithValue("$module", row.Module);
        command.Parameters.AddWithValue("$kind", row.Kind);
        command.Parameters.AddWithValue("$source", row.Source);
        command.Parameters.AddWithValue("$model", row.Model);
        command.Parameters.AddWithValue("$version", row.ModelVersion);
        command.Parameters.AddWithValue("$value", row.Value);
        command.Parameters.AddWithValue("$confidence", (object?)row.Confidence ?? DBNull.Value);
        command.Parameters.AddWithValue("$key", (object?)row.SearchKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$crop", (object?)row.CropRef ?? DBNull.Value);
        command.Parameters.AddWithValue("$at", (object?)row.At?.ToUnixTimeMilliseconds() ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", row.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$windows", (object?)row.Windows ?? DBNull.Value);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Where the enrichment's crop and context picture were cut from (<see cref="Enrichment.Windows"/>); none for no such row or an older one.</summary>
    public EnrichmentWindows WindowsOf(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT windows FROM enrichments WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return EnrichmentWindows.Parse(command.ExecuteScalar() as string);
    }

    private static List<Enrichment> Read(SqliteCommand command)
    {
        var rows = new List<Enrichment>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new Enrichment(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(11)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(12))));
        }

        return rows;
    }
}
