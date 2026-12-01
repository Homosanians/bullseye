using System.Security.Cryptography;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One face in a person's gallery (D8): the aligned crop's file, its vector with the model and version that made it, where it came
/// from (a sighting's object, or an uploaded photo) and its quality.
/// </summary>
/// <param name="Source"><c>sighting</c> or <c>upload</c>.</param>
/// <param name="CameraId">The camera the face was seen on; null for an upload and for a sample from before it was kept.</param>
public sealed record FaceSample(
    string Id,
    string IdentityId,
    string CropRef,
    string Source,
    string? SourceObjectId,
    double Quality,
    string Model,
    string ModelVersion,
    IReadOnlyList<float> Vector,
    string AddedBy,
    DateTimeOffset Added,
    string? CameraId = null);

/// <summary>
/// The galleries of the faces module's people: <c>faces_samples</c> in <c>control.sqlite</c> (1h Task 3), the module's own table. A
/// sample is kept until it is removed or replaced, or its person is deleted; the events purge never reaches it, so a gallery vector
/// outlives the sighting it came from. Every delete takes the rows in one transaction and the crop files they named after it commits.
/// A person with samples is deleted here (<see cref="DeleteIdentity"/>): the identity row alone cannot be deleted while it has samples,
/// so no crop file is left behind. May be used from several threads at once.
/// <para>
/// A sample's crop is its own file, a copy made when the face is added, never the <c>crop_ref</c> of a sighting's enrichment: the
/// sighting's crop follows its object and retention, the sample's its person. As a guard, a crop file still named by a sighting (in
/// <paramref name="sightings"/>) or by another sample is never deleted from here.
/// </para>
/// </summary>
/// <param name="module">The module whose people these are: the one that owns <see cref="Table"/> (<see cref="ModuleOf"/>).</param>
/// <param name="identities">The identities, whose name cache (<see cref="IdentityStore.Cached"/>) forgets a person <see cref="DeleteIdentity"/> deletes.</param>
public sealed class FaceSampleStore(ControlDatabase database, string module, TimeProvider time, IEnrichmentCrops? crops = null,
    LogDatabase? sightings = null, IdentityStore? identities = null)
{
    /// <summary>The table of the galleries, the module's own.</summary>
    public const string Table = "faces_samples";

    /// <summary>The id of the module that owns <see cref="Table"/>, by its manifest, so the core names no module.</summary>
    public static string ModuleOf(Modules.ModuleRegistry registry) =>
        OwnerOf(registry) ?? throw new InvalidOperationException($"No module's manifest owns {Table}.");

    /// <summary>
    /// The id of the module that owns <see cref="Table"/>, or null when the box has none (its manifest failed or is not there): what needs
    /// the module's people is then not run, and the host still starts.
    /// </summary>
    public static string? OwnerOf(Modules.ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return registry.All.SingleOrDefault(manifest => manifest.Tables.Any(table => !table.Shared && table.Database == "control" && table.Table == Table))?.Id;
    }

    /// <summary>The most samples one person has (D8); a better one replaces the lowest quality.</summary>
    public const int MostPerIdentity = 20;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string Columns = "id, identity_id, crop_ref, source, source_object_id, quality, model, model_version, dim, vector, added_by, added_ms, camera_id";

    /// <summary>
    /// Adds a sample to a person of the faces module. When the person already has <see cref="MostPerIdentity"/>, the lowest-quality
    /// sample is replaced and its crop deleted; a sample no better than that one is not added and its own crop is deleted. Null when it
    /// was not added, or when there is no such person (an identity of kind <c>person</c>). <paramref name="cameraId"/> is the camera a
    /// sighting's face was seen on (null for an upload).
    /// </summary>
    public FaceSample? Add(string identityId, string cropRef, string source, string? sourceObjectId, double quality, string model,
        string modelVersion, IReadOnlyList<float> vector, string addedBy, string? cameraId = null)
    {
        FaceSample sample = Unsaved(identityId, cropRef, source, sourceObjectId, quality, model, modelVersion, vector, addedBy, cameraId);
        var files = new List<string>();
        bool added = database.Write((connection, transaction) =>
        {
            files.Clear();
            return Insert(connection, transaction, sample, files);
        });

        if (!added)
        {
            files.Clear();
            files.Add(cropRef);
        }

        DeleteFiles(files);
        if (added)
        {
            Changed?.Invoke();
        }

        return added ? sample : null;
    }

    /// <summary>
    /// A sample made but not yet written, for <see cref="Move"/>: its crop is the caller's file until then, and goes when it is not
    /// written. The arguments are <see cref="Add"/>'s.
    /// </summary>
    internal FaceSample Unsaved(string identityId, string cropRef, string source, string? sourceObjectId, double quality, string model,
        string modelVersion, IReadOnlyList<float> vector, string addedBy, string? cameraId = null)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentException.ThrowIfNullOrEmpty(cropRef);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modelVersion);
        ArgumentNullException.ThrowIfNull(addedBy);
        if (source is not ("sighting" or "upload"))
        {
            throw new ArgumentException($"A sample comes from a sighting or an upload, not {source}.", nameof(source));
        }

        DateTimeOffset now = time.GetUtcNow();
        return new FaceSample(GlobalIds.New(now, Random), identityId, cropRef, source, sourceObjectId, quality, model, modelVersion,
            [.. vector], addedBy, now, cameraId);
    }

    /// <summary>
    /// Moves a track's face off one person as one change of <c>control.sqlite</c> (Move to…, 2026-12-02): <paramref name="newPerson"/>
    /// written when given (<see cref="IdentityStore.Unsaved"/>); <paramref name="sample"/> added to its person by <see cref="Add"/>'s rule
    /// (none when null: they hold the face already); every sample of <paramref name="fromId"/> cut from <paramref name="objectId"/>
    /// removed, by both ids; and last <paramref name="alongside"/>, the part kept in the other database, before the commit. Anything that
    /// throws undoes all of it and the sample's crop goes, so no person, sample or crop is left half made. Once committed, the crops of the
    /// samples removed or replaced go and the galleries are read again. False when the sample was not added (no such person, or not better
    /// than their <see cref="MostPerIdentity"/>): nothing is written then, and <paramref name="alongside"/> is not run.
    /// </summary>
    public bool Move(string fromId, string objectId, FaceSample? sample, Identity? newPerson, Action alongside)
    {
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(alongside);
        List<string> own = sample is null ? [] : [sample.CropRef];
        var files = new List<string>();
        bool moved;
        try
        {
            moved = database.Write((connection, transaction) =>
            {
                files.Clear();
                if (newPerson is not null)
                {
                    IdentityStore.Insert(connection, transaction, newPerson);
                }

                if (sample is not null && !Insert(connection, transaction, sample, files))
                {
                    // Undone by the throw, with a person written above.
                    throw new NotAdded();
                }

                DeleteCutFrom(connection, transaction, fromId, objectId, files);
                alongside();
                return true;
            });
        }
        catch (NotAdded)
        {
            moved = false;
        }
        catch
        {
            DeleteFiles(own);
            throw;
        }

        if (!moved)
        {
            DeleteFiles(own);
            return false;
        }

        DeleteFiles(files);
        Changed?.Invoke();
        return true;
    }

    /// <summary>A move's sample that was not added: its transaction is undone.</summary>
    private sealed class NotAdded : Exception;

    /// <summary>
    /// Writes a sample inside the caller's transaction by the cap's rule: a full gallery's lowest-quality sample replaced (its crop added
    /// to <paramref name="files"/>); false, nothing written, when the sample is no better or its person is no person of this module.
    /// </summary>
    private bool Insert(SqliteConnection connection, SqliteTransaction transaction, FaceSample sample, List<string> files)
    {
        using (SqliteCommand person = connection.CreateCommand())
        {
            person.Transaction = transaction;
            person.CommandText = "SELECT 1 FROM identities WHERE id = $identity AND module = $module AND kind = 'person';";
            person.Parameters.AddWithValue("$identity", sample.IdentityId);
            person.Parameters.AddWithValue("$module", module);
            if (person.ExecuteScalar() is null)
            {
                return false;
            }
        }

        using (SqliteCommand count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT count(*), min(quality) FROM faces_samples WHERE identity_id = $identity;";
            count.Parameters.AddWithValue("$identity", sample.IdentityId);
            using SqliteDataReader reader = count.ExecuteReader();
            reader.Read();
            if (reader.GetInt64(0) >= MostPerIdentity)
            {
                if (sample.Quality <= reader.GetDouble(1))
                {
                    return false;
                }

                reader.Close();
                using SqliteCommand lowest = connection.CreateCommand();
                lowest.Transaction = transaction;
                lowest.CommandText = """
                    DELETE FROM faces_samples WHERE id IN (
                        SELECT id FROM faces_samples WHERE identity_id = $identity ORDER BY quality, added_ms, id
                        LIMIT (SELECT count(*) FROM faces_samples WHERE identity_id = $identity) - $most + 1)
                    RETURNING crop_ref;
                    """;
                lowest.Parameters.AddWithValue("$identity", sample.IdentityId);
                lowest.Parameters.AddWithValue("$most", MostPerIdentity);
                ReadFiles(lowest, files);
            }
        }

        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO faces_samples ({Columns})
            VALUES ($id, $identity, $crop, $source, $object, $quality, $model, $version, $dim, $vector, $by, $at, $camera);
            """;
        insert.Parameters.AddWithValue("$id", sample.Id);
        insert.Parameters.AddWithValue("$identity", sample.IdentityId);
        insert.Parameters.AddWithValue("$crop", sample.CropRef);
        insert.Parameters.AddWithValue("$source", sample.Source);
        insert.Parameters.AddWithValue("$object", (object?)sample.SourceObjectId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$camera", (object?)sample.CameraId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$quality", sample.Quality);
        insert.Parameters.AddWithValue("$model", sample.Model);
        insert.Parameters.AddWithValue("$version", sample.ModelVersion);
        insert.Parameters.AddWithValue("$dim", sample.Vector.Count);
        insert.Parameters.AddWithValue("$vector", EmbeddingVectors.Encode(sample.Vector));
        insert.Parameters.AddWithValue("$by", sample.AddedBy);
        insert.Parameters.AddWithValue("$at", sample.Added.ToUnixTimeMilliseconds());
        insert.ExecuteNonQuery();
        return true;
    }

    /// <summary>
    /// Raised after a sample was added, removed or replaced, or a person's gallery deleted, once the change is committed: the face index
    /// reads the galleries again (1h Task 6, D4).
    /// </summary>
    public event Action? Changed;

    /// <summary>A person's samples, best quality first.</summary>
    public IReadOnlyList<FaceSample> Samples(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM faces_samples WHERE identity_id = $identity ORDER BY quality DESC, added_ms, id;";
        command.Parameters.AddWithValue("$identity", identityId);
        return Read(command);
    }

    /// <summary>
    /// Every enrolled person's samples, by person, best quality first: the galleries matching compares with (1h D4). Only people of this
    /// module, of kind <c>person</c>.
    /// </summary>
    public IReadOnlyList<FaceSample> All()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {Columns} FROM faces_samples
            WHERE identity_id IN (SELECT id FROM identities WHERE module = $module AND kind = 'person')
            ORDER BY identity_id, quality DESC, added_ms, id;
            """;
        command.Parameters.AddWithValue("$module", module);
        return Read(command);
    }

    /// <summary>
    /// The crop of every sample, of any person and any module: files face retention never deletes, whatever a sighting's row names (1h
    /// Task 8).
    /// </summary>
    public IReadOnlySet<string> CropRefs()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT crop_ref FROM faces_samples WHERE crop_ref IS NOT NULL;";
        var refs = new HashSet<string>(StringComparer.Ordinal);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            refs.Add(reader.GetString(0));
        }

        return refs;
    }

    private static List<FaceSample> Read(SqliteCommand command)
    {
        var samples = new List<FaceSample>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            samples.Add(new FaceSample(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetDouble(5),
                reader.GetString(6),
                reader.GetString(7),
                EmbeddingVectors.Decode((byte[])reader.GetValue(9)),
                reader.GetString(10),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(11)),
                reader.IsDBNull(12) ? null : reader.GetString(12)));
        }

        return samples;
    }

    /// <summary>Removes one sample with its vector, then its crop file. False when there was none.</summary>
    public bool Remove(string sampleId) => Remove(null, sampleId);

    /// <summary>
    /// Removes one sample of one person with its vector, then its crop file: by both ids, so a sample of another person is never reached
    /// through this person (the people API's delete). False when this person has no such sample.
    /// </summary>
    public bool Remove(string? identityId, string sampleId)
    {
        ArgumentNullException.ThrowIfNull(sampleId);
        var files = new List<string>();
        database.Write((connection, transaction) =>
        {
            files.Clear();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM faces_samples WHERE id = $id AND ($identity IS NULL OR identity_id = $identity) RETURNING crop_ref;";
            command.Parameters.AddWithValue("$id", sampleId);
            command.Parameters.AddWithValue("$identity", (object?)identityId ?? DBNull.Value);
            ReadFiles(command, files);
            return files.Count;
        });
        DeleteFiles(files);
        if (files.Count > 0)
        {
            Changed?.Invoke();
        }

        return files.Count > 0;
    }

    /// <summary>
    /// Deletes the samples of one person cut from one track, inside the caller's transaction (<see cref="Move"/>: the face a move takes off
    /// a person leaves their gallery too), naming their crops in <paramref name="files"/>. By both ids, so another person's sample or
    /// another track's is never reached; none there deletes nothing.
    /// </summary>
    private static void DeleteCutFrom(SqliteConnection connection, SqliteTransaction transaction, string identityId, string objectId, List<string> files)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM faces_samples WHERE identity_id = $identity AND source_object_id = $object RETURNING crop_ref;";
        command.Parameters.AddWithValue("$identity", identityId);
        command.Parameters.AddWithValue("$object", objectId);
        ReadFiles(command, files);
    }

    /// <summary>
    /// Deletes a person of the faces module from <c>control.sqlite</c> in one transaction: the gallery (samples and their vectors), then
    /// the identity with its members, list memberships, cooldowns and reviewed matches (ON DELETE CASCADE); then the gallery's crop files.
    /// The sightings in <c>logs.sqlite</c> are <see cref="FaceSightingStore.DeleteObjects"/>'s (<see cref="Faces.IdentityDeletion"/> runs both, D11).
    /// False when there was no such person.
    /// </summary>
    public bool DeleteIdentity(string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        var files = new List<string>();
        bool deleted = database.Write((connection, transaction) =>
        {
            files.Clear();
            using (SqliteCommand person = connection.CreateCommand())
            {
                // Only a person of this module: nothing of another module's goes.
                person.Transaction = transaction;
                person.CommandText = "SELECT 1 FROM identities WHERE id = $identity AND module = $module AND kind = 'person';";
                person.Parameters.AddWithValue("$identity", identityId);
                person.Parameters.AddWithValue("$module", module);
                if (person.ExecuteScalar() is null)
                {
                    return false;
                }
            }

            using (SqliteCommand samples = connection.CreateCommand())
            {
                samples.Transaction = transaction;
                samples.CommandText = "DELETE FROM faces_samples WHERE identity_id = $identity RETURNING crop_ref;";
                samples.Parameters.AddWithValue("$identity", identityId);
                ReadFiles(samples, files);
            }

            using SqliteCommand identity = connection.CreateCommand();
            identity.Transaction = transaction;
            identity.CommandText = "DELETE FROM identities WHERE id = $identity AND module = $module;";
            identity.Parameters.AddWithValue("$identity", identityId);
            identity.Parameters.AddWithValue("$module", module);
            return identity.ExecuteNonQuery() == 1;
        });

        // The identity row went with this write: its name leaves the audit's cache at once, whoever called.
        identities?.Forget(identityId);
        DeleteFiles(files);

        // The person's gallery folder is named by their id. A stop after the rows committed and before their files went left files no
        // row names: they are found by the id's folder and go (none another sample names), then the folder once empty, also when this
        // call found no person (a retry after that stop, 1h Task 16, PR 486 review).
        SweepGallery(identityId);

        if (deleted)
        {
            // The freed pages are zeroed (secure_delete); one try at emptying the log, never waiting: the person's delete empties it at
            // its end, and tries again off the request while a reader keeps it busy.
            WalCheckpoint.TryOnce(database.Connect);
            Changed?.Invoke();
        }

        return deleted;
    }

    /// <summary>
    /// The last step of a merge of two people (1h Task 16b), both people of this module: every sample of <paramref name="fromId"/> becomes
    /// one of <paramref name="intoId"/>'s and the person merged in goes. Each crop is copied into the kept person's gallery folder first (a
    /// second run copies over the first); then, in one transaction, the rows move by sample id, the kept person keeps at most
    /// <see cref="MostPerIdentity"/> (the lowest quality go, as in <see cref="Add"/>'s replace) and the merged person's identity row goes, with
    /// what is left of theirs (ON DELETE CASCADE). The merged person keeps their pictures until this write, so a manager who is shown them
    /// through those pictures can run the merge again after a stop. The crops the write left unnamed, for <see cref="FinishMerge"/> once the
    /// merge is audited; null when either is no such person, and nothing is written then.
    /// </summary>
    public IReadOnlyList<string>? MergeInto(string fromId, string intoId)
    {
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(intoId);
        IReadOnlyList<FaceSample> moving = Samples(fromId);

        // The copies first: a stop after them leaves the rows as they were and files the next run writes again (or the orphan sweep takes).
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (FaceSample sample in moving)
        {
            refs[sample.Id] = Moved(sample.CropRef, intoId) is { } target && !NamedByOther(target, sample.Id)
                && crops?.CopyTo(sample.CropRef, intoId) is { } copy ? copy : sample.CropRef;
        }

        var files = new List<string>();
        bool removed = database.Write((connection, transaction) =>
        {
            files.Clear();
            using (SqliteCommand people = connection.CreateCommand())
            {
                people.Transaction = transaction;
                people.CommandText = "SELECT count(*) FROM identities WHERE id IN ($from, $into) AND module = $module AND kind = 'person';";
                people.Parameters.AddWithValue("$from", fromId);
                people.Parameters.AddWithValue("$into", intoId);
                people.Parameters.AddWithValue("$module", module);
                if (Convert.ToInt64(people.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 2)
                {
                    return false;
                }
            }

            foreach (FaceSample sample in moving)
            {
                using SqliteCommand update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE faces_samples SET identity_id = $into, crop_ref = $crop WHERE id = $id AND identity_id = $from;";
                update.Parameters.AddWithValue("$into", intoId);
                update.Parameters.AddWithValue("$crop", refs[sample.Id]);
                update.Parameters.AddWithValue("$id", sample.Id);
                update.Parameters.AddWithValue("$from", fromId);
                if (update.ExecuteNonQuery() == 1)
                {
                    files.Add(sample.CropRef);
                }
            }

            long held;
            using (SqliteCommand total = connection.CreateCommand())
            {
                total.Transaction = transaction;
                total.CommandText = "SELECT count(*) FROM faces_samples WHERE identity_id = $into;";
                total.Parameters.AddWithValue("$into", intoId);
                held = Convert.ToInt64(total.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }

            // Only past the most: a LIMIT below zero would be no limit at all.
            if (held > MostPerIdentity)
            {
                using SqliteCommand lowest = connection.CreateCommand();
                lowest.Transaction = transaction;
                lowest.CommandText = """
                    DELETE FROM faces_samples WHERE id IN (
                        SELECT id FROM faces_samples WHERE identity_id = $into ORDER BY quality, added_ms, id LIMIT $over)
                    RETURNING crop_ref;
                    """;
                lowest.Parameters.AddWithValue("$into", intoId);
                lowest.Parameters.AddWithValue("$over", held - MostPerIdentity);
                ReadFiles(lowest, files);
            }

            // A sample added to the merged person since the read above still names their row: the delete fails, nothing is written, and
            // the merge can be run again.
            using SqliteCommand identity = connection.CreateCommand();
            identity.Transaction = transaction;
            identity.CommandText = "DELETE FROM identities WHERE id = $from AND module = $module;";
            identity.Parameters.AddWithValue("$from", fromId);
            identity.Parameters.AddWithValue("$module", module);
            return identity.ExecuteNonQuery() == 1;
        });

        if (!removed)
        {
            return null;
        }

        identities?.Forget(fromId);
        identities?.Forget(intoId);
        Changed?.Invoke();
        return files;
    }

    /// <summary>
    /// The file clean-up after <see cref="MergeInto"/>'s write, once its audit row is written: the crops <paramref name="files"/> names that
    /// no row names any more, then what is left in the merged person's gallery folder, never through a link, then one try at emptying the
    /// log. With no files, as a run that finds the merged person already gone does, it sweeps the folder alone.
    /// </summary>
    public void FinishMerge(string fromId, IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(files);
        DeleteFiles([.. files]);
        SweepGallery(fromId);
        WalCheckpoint.TryOnce(database.Connect);
    }

    /// <summary>The ref a crop has in another owner's folder of the same top folder; null for a ref of another shape.</summary>
    private static string? Moved(string cropRef, string owner)
    {
        string[] parts = cropRef.Split('/');
        return parts.Length == 4 ? string.Join('/', parts[0], owner, parts[2], parts[3]) : null;
    }

    /// <summary>Whether a sample other than <paramref name="sampleId"/> names the crop (a copy over it would change that sample's picture).</summary>
    private bool NamedByOther(string crop, string sampleId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM faces_samples WHERE crop_ref = $crop AND id <> $id LIMIT 1;";
        command.Parameters.AddWithValue("$crop", crop);
        command.Parameters.AddWithValue("$id", sampleId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>The files left in a person's gallery folder (named by their id) that no row names, then the folder once empty; never through a link.</summary>
    private void SweepGallery(string identityId)
    {
        string gallery = module + Faces.FaceCropStore.GallerySuffix;
        if (crops is not null)
        {
            DeleteFiles([.. crops.CropsOf(gallery, identityId)]);
            crops.DeleteEmptyFolders(gallery, identityId);
        }
    }

    private static void ReadFiles(SqliteCommand command, List<string> files)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            files.Add(reader.GetString(0));
        }
    }

    /// <summary>Deletes the crop files, but none that a sample or a sighting still names (the guard in the class remarks).</summary>
    private void DeleteFiles(List<string> files)
    {
        string[] gone = [.. files.Distinct(StringComparer.Ordinal).Where(crop => !StillNamed(crop))];
        if (gone.Length > 0)
        {
            crops?.Delete(gone);
        }
    }

    private bool StillNamed(string crop)
    {
        using (SqliteConnection connection = database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1 FROM faces_samples WHERE crop_ref = $crop LIMIT 1;";
            command.Parameters.AddWithValue("$crop", crop);
            if (command.ExecuteScalar() is not null)
            {
                return true;
            }
        }

        if (sightings is null)
        {
            return false;
        }

        using SqliteConnection logs = sightings.Connect();
        using SqliteCommand named = logs.CreateCommand();
        named.CommandText = "SELECT 1 FROM enrichments WHERE crop_ref = $crop LIMIT 1;";
        named.Parameters.AddWithValue("$crop", crop);
        return named.ExecuteScalar() is not null;
    }
}
