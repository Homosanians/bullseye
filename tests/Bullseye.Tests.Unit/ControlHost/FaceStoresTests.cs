using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 3: the face migrations and stores, and every path that deletes a face's crop and vector: the events purge, a person's
/// delete, sample replacement and removal, the module delete and both retentions. Vectors are synthetic; crop files are placeholder bytes.
/// After each delete the crop file is gone from the disk and no row holds the vector.
/// </summary>
public sealed class FaceStoresTests : IDisposable
{
    private readonly LogsHarness _logs = new();
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly CropFiles _crops;

    public FaceStoresTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _crops = new CropFiles(Path.Combine(_directory.Path, "faces"));
    }

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
        _logs.Dispose();
    }

    /// <summary>A crop store over real files, so a test sees what is left on the disk.</summary>
    private sealed class CropFiles(string root) : IEnrichmentCrops
    {
        public string Write(string name)
        {
            string path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xD9]);
            return name;
        }

        public bool Exists(string name) => File.Exists(Path.Combine(root, name));

        public void Delete(IReadOnlyList<string> cropRefs)
        {
            foreach (string name in cropRefs)
            {
                File.Delete(Path.Combine(root, name));
            }
        }
    }

    /// <summary>A synthetic unit-free vector, different per seed.</summary>
    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    /// <summary>The sightings' crops are kept under <c>s/</c> here: the store deletes files in its folder only.</summary>
    private FaceSightingStore Sightings() => new(_logs.Database, _crops, "s");

    private FaceSampleStore Samples() => new(_control, "faces", _logs.Time, _crops, _logs.Database);

    private void AnObject(string id, string camera = "door", string? eventId = null) =>
        Run(_logs.Database, $"INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('{id}', '{camera}', 'server_analytics', 'person', 1, {(eventId is null ? "NULL" : $"'{eventId}'")}, 1);");

    /// <summary>A face of an object: one crop's enrichment, naming <paramref name="identity"/> or unknown, and its vector.</summary>
    private void AFace(string objectId, string crop, string? identity = null, DateTimeOffset? at = null, int seed = 1)
    {
        DateTimeOffset when = at ?? LogsHarness.Start;
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), objectId, "faces", "face", "recorded", "face_embed", "v1",
            """{"quality":0.8}""", 0.8, identity, _crops.Write(crop), when, when)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", objectId, "faces", "face", "face_embed", "v1", Vector(seed), when)));
    }

    private FaceSample? ASample(FaceSampleStore store, string identity, string crop, double quality, string? fromObject = null, int seed = 7) =>
        store.Add(identity, _crops.Write(crop), fromObject is null ? "upload" : "sighting", fromObject, quality, "face_embed", "v1", Vector(seed), "admin");

    private string FaceVectors(string objectId) =>
        Scalar(_logs.Database, $"SELECT count(*) FROM embeddings WHERE owner_kind = 'object' AND owner_id = '{objectId}';")!;

    private string FaceRows(string objectId) =>
        Scalar(_logs.Database, $"SELECT count(*) FROM enrichments WHERE object_id = '{objectId}' AND kind = 'face';")!;

    [Fact]
    public void Purging_an_object_removes_its_face_enrichments_and_unenrolled_vectors()
    {
        Run(_logs.Database, """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'door', 'info', 1, 2, 'm', 2);
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000002bbbb', 'server_analytics', 'object', 'door', 'info', 2, NULL, 'm', 2);
            """);
        AnObject("old", eventId: "000000000001aaaa");
        AnObject("open", eventId: "000000000002bbbb");
        AFace("old", "2026-10-24/old.jpg");
        AFace("open", "2026-10-24/open.jpg");

        Assert.Equal(1, new EventStore(_logs.Database, _logs.Time, crops: _crops).Purge(LogsHarness.Start, keepAtMost: 1000));

        Assert.Equal("0", FaceRows("old"));
        Assert.Equal("0", FaceVectors("old"));
        Assert.False(_crops.Exists("2026-10-24/old.jpg"));
        Assert.Equal("1", FaceVectors("open"));
        Assert.True(_crops.Exists("2026-10-24/open.jpg"));
    }

    [Fact]
    public void Gallery_vectors_survive_the_purge_of_the_sighting_they_came_from()
    {
        Run(_logs.Database, "INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'door', 'info', 1, 2, 'm', 2);");
        AnObject("seen", eventId: "000000000001aaaa");
        AFace("seen", "sightings/seen.jpg");
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", "Person A", "admin");
        FaceSample sample = ASample(Samples(), person.Id, "gallery/a.jpg", 0.9, fromObject: "seen", seed: 3)!;

        new EventStore(_logs.Database, _logs.Time, crops: _crops).Purge(LogsHarness.Start, keepAtMost: 1000);

        Assert.Equal("0", FaceVectors("seen"));
        FaceSample kept = Assert.Single(Samples().Samples(person.Id));
        Assert.Equal(sample.Id, kept.Id);
        Assert.Equal(Vector(3).Select(Half16), kept.Vector);
        Assert.True(_crops.Exists("gallery/a.jpg"));
    }

    [Fact]
    public void More_than_20_samples_replace_the_lowest_quality()
    {
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", "Person A", "admin");
        FaceSampleStore store = Samples();
        for (int n = 0; n < FaceSampleStore.MostPerIdentity; n++)
        {
            Assert.NotNull(ASample(store, person.Id, $"g/{n}.jpg", 0.5 + (n * 0.01), seed: n));
        }

        // Full: a better sample replaces the lowest (quality 0.5), whose row, vector and crop file go.
        Assert.NotNull(ASample(store, person.Id, "g/better.jpg", 0.95, seed: 99));
        IReadOnlyList<FaceSample> samples = store.Samples(person.Id);
        Assert.Equal(FaceSampleStore.MostPerIdentity, samples.Count);
        Assert.Equal("g/better.jpg", samples[0].CropRef);
        Assert.DoesNotContain(samples, sample => sample.CropRef == "g/0.jpg");
        Assert.False(_crops.Exists("g/0.jpg"));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM faces_samples WHERE crop_ref = 'g/0.jpg';"));

        // One no better than the lowest is not added, and its own crop is deleted.
        Assert.Null(ASample(store, person.Id, "g/worse.jpg", 0.5));
        Assert.False(_crops.Exists("g/worse.jpg"));
        Assert.Equal(FaceSampleStore.MostPerIdentity, store.Samples(person.Id).Count);
    }

    [Fact]
    public void Removing_a_sample_deletes_its_vector_and_crop_file()
    {
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", null, "admin");
        FaceSampleStore store = Samples();
        FaceSample sample = ASample(store, person.Id, "g/one.jpg", 0.7)!;

        Assert.True(store.Remove(sample.Id));

        Assert.Empty(store.Samples(person.Id));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM faces_samples;"));
        Assert.False(_crops.Exists("g/one.jpg"));
        Assert.False(store.Remove(sample.Id));
    }

    [Fact]
    public void A_sample_needs_a_person_of_the_faces_module()
    {
        Identity car = new IdentityStore(_control, _logs.Time).Create("plates", "plate", null, "admin");

        Assert.Null(ASample(Samples(), car.Id, "g/car.jpg", 0.9));
        Assert.Null(ASample(Samples(), "nobody", "g/nobody.jpg", 0.9));
        Assert.False(_crops.Exists("g/car.jpg"));
        Assert.Throws<SqliteException>(() => Run(_control, """
            INSERT INTO faces_samples (id, identity_id, crop_ref, source, quality, model, model_version, dim, vector, added_by, added_ms)
            VALUES ('s', 'nobody', 'c', 'upload', 1, 'm', 'v', 1, x'0000', 'a', 1);
            """));
    }

    [Fact]
    public void Deleting_a_person_deletes_their_gallery_sightings_lists_and_verdicts_with_every_crop_file()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        var lists = new ListStore(_control, _logs.Time);
        Identity person = identities.Create("faces", "person", "Person A", "admin");
        Identity other = identities.Create("faces", "person", "Person B", "admin");
        IdentityList watch = lists.Create("faces", "Watch")!;
        lists.AddMember("faces", watch.Id, person.Id, "admin");
        identities.AddMember("faces", person.Id, "face", "sample", null);
        Run(_control, $"""
            INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{watch.Id}', '{person.Id}', 'door', 'faces', 1);
            INSERT INTO faces_verdicts (sighting_id, identity_id, user_id, verdict, score, at_ms) VALUES ('s1', '{person.Id}', 'admin', 'right', 0.8, 1);
            INSERT INTO faces_verdicts (sighting_id, identity_id, user_id, verdict, score, at_ms) VALUES ('s2', '{other.Id}', 'admin', 'wrong', 0.7, 1);
            """);
        FaceSampleStore samples = Samples();
        ASample(samples, person.Id, "g/a1.jpg", 0.9);
        ASample(samples, person.Id, "g/a2.jpg", 0.8);
        ASample(samples, other.Id, "g/b1.jpg", 0.9);
        AnObject("named");
        AnObject("unknown");
        AFace("named", "s/named.jpg", identity: person.Id);
        AFace("named", "s/named2.jpg", identity: person.Id, seed: 2);
        AFace("unknown", "s/unknown.jpg");

        // D11's two halves: the sightings that named the person in logs.sqlite, then the person in control.sqlite.
        FaceSightingStore sightings = Sightings();
        Assert.Equal(["named"], sightings.NamingObjects(person.Id));
        Assert.Equal(4, sightings.DeleteObjects(sightings.NamingObjects(person.Id)));
        Assert.True(samples.DeleteIdentity(person.Id));

        Assert.Null(identities.Get(person.Id));
        Assert.Empty(samples.Samples(person.Id));
        Assert.Equal("0", Scalar(_control, $"SELECT count(*) FROM faces_samples WHERE identity_id = '{person.Id}';"));
        Assert.Empty(lists.Members(watch.Id));
        Assert.Equal("0", Scalar(_control, "SELECT count(*) FROM list_cooldowns;"));
        Assert.Equal("0", Scalar(_control, $"SELECT count(*) FROM identity_members WHERE identity_id = '{person.Id}';"));
        Assert.Equal("s2", Scalar(_control, "SELECT group_concat(sighting_id) FROM faces_verdicts;"));
        Assert.Equal("0", FaceRows("named"));
        Assert.Equal("0", FaceVectors("named"));
        Assert.All(["g/a1.jpg", "g/a2.jpg", "s/named.jpg", "s/named2.jpg"], crop => Assert.False(_crops.Exists(crop)));

        // Everyone else's stays, and the objects themselves stay (that a face was seen is kept).
        Assert.Single(samples.Samples(other.Id));
        Assert.True(_crops.Exists("g/b1.jpg"));
        Assert.Equal("1", FaceVectors("unknown"));
        Assert.True(_crops.Exists("s/unknown.jpg"));
        Assert.Equal("2", Scalar(_logs.Database, "SELECT count(*) FROM objects;"));
        Assert.False(samples.DeleteIdentity(person.Id));
    }

    [Fact]
    public void A_person_with_samples_cannot_be_deleted_by_the_identity_row_alone()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        Identity person = identities.Create("faces", "person", null, "admin");
        ASample(Samples(), person.Id, "g/kept.jpg", 0.9);

        // A cascade would drop the sample's row and leave its crop file behind, so the generic delete is refused.
        Assert.Throws<SqliteException>(() => identities.Delete(person.Id));

        Assert.NotNull(identities.Get(person.Id));
        Assert.Single(Samples().Samples(person.Id));
        Assert.True(_crops.Exists("g/kept.jpg"));
    }

    [Fact]
    public void The_faces_module_delete_takes_samples_vectors_and_crop_files_and_leaves_plates()
    {
        var identities = new IdentityStore(_control, _logs.Time);
        Identity person = identities.Create("faces", "person", "Person A", "admin");
        Identity car = identities.Create("plates", "plate", "Car", "admin");
        ASample(Samples(), person.Id, "g/a.jpg", 0.9);
        Run(_control, $"INSERT INTO faces_verdicts (sighting_id, identity_id, user_id, verdict, score, at_ms) VALUES ('s1', '{person.Id}', 'admin', 'right', 0.8, 1);");
        Run(_control, $"INSERT INTO faces_identity_deletions (identity_id, started_ms, step) VALUES ('{person.Id}', 1, 'started');");
        AnObject("o");
        AFace("o", "s/o.jpg", identity: person.Id);
        AFace("o", "s/o2.jpg", seed: 5);
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        enrichments.Add(new Enrichment(enrichments.NewId(), "o", "plates", "plate", "recorded", "ocr", "v1", "{}", 0.9, "A1", _crops.Write("p/plate.jpg"), null, LogsHarness.Start));

        ModuleDataDeletion deletion = new ModuleData(_control, _logs.Database, _crops).Delete(ModuleRegistry.Builtin().Find("faces")!);

        Assert.Null(deletion.Failure);
        // The children are named before the identities, so each counts its own rows and none goes by a cascade without its crop.
        Assert.Equal(1, deletion.Deleted["control.faces_samples"]);
        Assert.Equal(1, deletion.Deleted["control.faces_verdicts"]);
        Assert.Equal(1, deletion.Deleted["control.identities"]);
        Assert.Equal(2, deletion.Deleted["logs.embeddings"]);
        Assert.Equal(2, deletion.Deleted["logs.enrichments"]);
        Assert.All(["faces_samples", "faces_verdicts", "faces_identity_deletions"], table => Assert.Equal("0", Scalar(_control, $"SELECT count(*) FROM {table};")));
        Assert.Equal("0", Scalar(_logs.Database, "SELECT count(*) FROM embeddings;"));
        Assert.All(["g/a.jpg", "s/o.jpg", "s/o2.jpg"], crop => Assert.False(_crops.Exists(crop)));
        Assert.NotNull(identities.Get(car.Id));
        Assert.True(_crops.Exists("p/plate.jpg"));
        Assert.Single(enrichments.ForObject("o", "plates"));
    }

    [Fact]
    public void Unknown_face_retention_deletes_the_crops_and_vectors_of_unknown_faces_only()
    {
        DateTimeOffset old = LogsHarness.Start.AddDays(-10);
        AnObject("unknown_old");
        AnObject("unknown_new");
        AnObject("named_old");
        AnObject("yard_old", camera: "yard");
        AFace("unknown_old", "s/uo.jpg", at: old);
        AFace("unknown_new", "s/un.jpg");
        AFace("named_old", "s/no.jpg", identity: "someone", at: old);
        AFace("yard_old", "s/yo.jpg", at: old);
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", null, "admin");
        ASample(Samples(), person.Id, "g/a.jpg", 0.9, fromObject: "unknown_old");

        Assert.Equal(2, Sightings().SweepUnknown("door", LogsHarness.Start.AddDays(-1)));

        Assert.Equal("0", FaceRows("unknown_old"));
        Assert.Equal("0", FaceVectors("unknown_old"));
        Assert.False(_crops.Exists("s/uo.jpg"));
        Assert.All(["unknown_new", "named_old", "yard_old"], kept => Assert.Equal("1", FaceVectors(kept)));
        Assert.All(["s/un.jpg", "s/no.jpg", "s/yo.jpg", "g/a.jpg"], crop => Assert.True(_crops.Exists(crop)));
        Assert.Single(Samples().Samples(person.Id));

        // Any camera, when none is named.
        Assert.Equal(2, Sightings().SweepUnknown(null, LogsHarness.Start.AddDays(-1)));
        Assert.False(_crops.Exists("s/yo.jpg"));
    }

    [Fact]
    public void Unknown_face_retention_keeps_an_objects_faces_until_its_newest_ages_out()
    {
        AnObject("mixed");
        AFace("mixed", "s/old.jpg", at: LogsHarness.Start.AddDays(-10));
        AFace("mixed", "s/new.jpg", seed: 2);

        Assert.Equal(0, Sightings().SweepUnknown("door", LogsHarness.Start.AddDays(-1)));
        Assert.Equal("2", FaceRows("mixed"));
        Assert.True(_crops.Exists("s/old.jpg"));

        Assert.Equal(4, Sightings().SweepUnknown("door", LogsHarness.Start.AddDays(1)));
        Assert.False(_crops.Exists("s/old.jpg"));
        Assert.False(_crops.Exists("s/new.jpg"));
    }

    [Fact]
    public void A_crop_a_sighting_still_names_is_never_deleted_by_a_sample()
    {
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", null, "admin");
        AnObject("o");
        AFace("o", "s/shared.jpg");
        FaceSampleStore store = Samples();

        // Wrongly given a sighting's crop instead of its own copy: removing it, or refusing it, leaves the sighting's file.
        FaceSample sample = store.Add(person.Id, "s/shared.jpg", "sighting", "o", 0.9, "face_embed", "v1", Vector(1), "admin")!;
        Assert.True(store.Remove(sample.Id));
        Assert.True(_crops.Exists("s/shared.jpg"));
        for (int n = 0; n < FaceSampleStore.MostPerIdentity; n++)
        {
            ASample(store, person.Id, $"g/{n}.jpg", 0.9, seed: n);
        }

        Assert.Null(store.Add(person.Id, "s/shared.jpg", "sighting", "o", 0.1, "face_embed", "v1", Vector(1), "admin"));
        Assert.True(_crops.Exists("s/shared.jpg"));
        Assert.True(store.DeleteIdentity(person.Id));
        Assert.True(_crops.Exists("s/shared.jpg"));
        Assert.False(_crops.Exists("g/0.jpg"));
    }

    [Fact]
    public void A_person_of_another_module_is_not_the_face_stores()
    {
        Identity other = new IdentityStore(_control, _logs.Time).Create("other", "person", null, "admin");

        Assert.Null(ASample(Samples(), other.Id, "g/other.jpg", 0.9));
        Assert.False(Samples().DeleteIdentity(other.Id));
        Assert.NotNull(new IdentityStore(_control, _logs.Time).Get(other.Id));
        Assert.Equal("faces", FaceSampleStore.ModuleOf(ModuleRegistry.Builtin()));
    }

    [Fact]
    public void Deleted_face_data_is_zeroed_in_the_file_and_the_log_is_emptied_after_a_person_delete_and_a_sweep()
    {
        using (SqliteConnection connection = _control.Connect())
        {
            Assert.Equal("1", Query(connection, "PRAGMA secure_delete;"));
        }

        using (SqliteConnection connection = _logs.Database.Connect())
        {
            Assert.Equal("2", Query(connection, "PRAGMA secure_delete;"));
        }

        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", null, "admin");
        ASample(Samples(), person.Id, "g/a.jpg", 0.9);
        AnObject("o");
        AFace("o", "s/o.jpg", at: LogsHarness.Start.AddDays(-10));
        string controlLog = Path.Combine(_directory.Path, ControlDatabase.FileName) + "-wal";
        string logsLog = _logs.Database.FilePath + "-wal";
        Assert.True(new FileInfo(controlLog).Length > 0);
        Assert.True(new FileInfo(logsLog).Length > 0);

        Assert.True(Samples().DeleteIdentity(person.Id));
        Assert.Equal(2, Sightings().SweepUnknown(null, LogsHarness.Start));

        Assert.Equal(0, new FileInfo(controlLog).Length);
        Assert.Equal(0, new FileInfo(logsLog).Length);
    }

    [Fact]
    public void Crop_files_no_row_names_are_swept()
    {
        // The crop store of 1f Task 12 over real files: one crop a sighting names, one a sample names, one nobody names (a crash
        // between a commit and its file delete).
        var store = new EnrichmentCropStore(_directory.Path, _logs.Loggers);
        string sighting = store.Write("faces", "door", LogsHarness.Start, "sighting", [0xFF, 0xD8]);
        string sample = store.Write("faces", "gallery", LogsHarness.Start, "sample", [0xFF, 0xD8]);
        string orphan = store.Write("faces", "door", LogsHarness.Start, "orphan", [0xFF, 0xD8]);
        foreach (string crop in new[] { sighting, sample, orphan })
        {
            File.SetLastWriteTimeUtc(store.PathOf(crop)!, _logs.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(1));
        }

        AnObject("o");
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time, store);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "o", "faces", "face", "recorded", "face_embed", "v1", "{}", 0.8, null, sighting,
            LogsHarness.Start, LogsHarness.Start)));
        Identity person = new IdentityStore(_control, _logs.Time).Create("faces", "person", null, "admin");
        Assert.NotNull(new FaceSampleStore(_control, "faces", _logs.Time, store, _logs.Database)
            .Add(person.Id, sample, "upload", null, 0.9, "face_embed", "v1", Vector(3), "admin"));

        Assert.Equal(1, new Bullseye.Control.Host.Tier2.EnrichmentCropSweep(store, _logs.Database, _control, _logs.Time, _logs.Loggers).SweepOnce());

        Assert.NotNull(store.PathOf(sighting));
        Assert.NotNull(store.PathOf(sample));
        Assert.Null(store.PathOf(orphan));
    }

    [Fact]
    public void Face_vector_retention_deletes_only_vectors_of_unnamed_faces_and_keeps_their_crops()
    {
        DateTimeOffset old = LogsHarness.Start.AddDays(-10);
        AnObject("unknown_old");
        AnObject("unknown_new");
        AnObject("named_old");
        AFace("unknown_old", "s/uo.jpg", at: old);
        AFace("unknown_new", "s/un.jpg");
        AFace("named_old", "s/no.jpg", identity: "someone", at: old);

        Assert.Equal(1, Sightings().SweepVectors("door", LogsHarness.Start.AddDays(-1)));

        Assert.Equal("0", FaceVectors("unknown_old"));
        Assert.Equal("1", FaceRows("unknown_old"));
        Assert.True(_crops.Exists("s/uo.jpg"));
        Assert.Equal("1", FaceVectors("unknown_new"));
        Assert.Equal("1", FaceVectors("named_old"));
    }

    [Fact]
    public void A_vector_whose_object_was_purged_is_not_written()
    {
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);

        Assert.False(vectors.Add(new Embedding(vectors.NewId(), "object", "gone", "faces", "face", "face_embed", "v1", Vector(1), LogsHarness.Start)));
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "scene", "door", "_core", "image", "clip", "v1", Vector(1), LogsHarness.Start)));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT count(*) FROM embeddings;"));
    }

    [Fact]
    public void Vectors_are_stored_as_little_endian_float16()
    {
        byte[] bytes = EmbeddingVectors.Encode([1f, -2f, 0.5f]);

        Assert.Equal(new byte[] { 0x00, 0x3C, 0x00, 0xC0, 0x00, 0x38 }, bytes);
        Assert.Equal(new[] { 1f, -2f, 0.5f }, EmbeddingVectors.Decode(bytes));
        Assert.Throws<ArgumentException>(() => EmbeddingVectors.Encode([float.NaN]));
        Assert.Throws<ArgumentException>(() => EmbeddingVectors.Encode([]));
        Assert.Throws<ArgumentException>(() => EmbeddingVectors.Decode(new byte[] { 1, 2, 3 }));

        // A stored vector's length is checked against its dimensions.
        AnObject("o");
        Assert.Throws<SqliteException>(() => Run(_logs.Database, """
            INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
            VALUES ('e', 'object', 'o', 'faces', 'face', 'm', 'v', 3, x'0000', 1);
            """));
    }

    [Fact]
    public void The_logs_migration_runs_on_an_existing_database_keeps_its_rows_and_runs_once()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        const int Before = 14;
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(Before)]))
        {
            Run(old, "INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ('a', 'door', 'server_analytics', 'person', 1, 1);");
            Run(old, "INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, created_ms) VALUES ('e', 'a', 'plates', 'plate', 'recorded', 'ocr', 'v1', '{}', 1);");
        }

        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Equal("1", Scalar(database, "SELECT count(*) FROM enrichments;"));
            Assert.Equal("1", Scalar(database, "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'embeddings';"));
            Assert.True(new EmbeddingStore(database, time).Add(new Embedding("v", "object", "a", "faces", "face", "m", "1", Vector(1), LogsHarness.Start)));
        }

        // The migration is safe to run again (it makes nothing that is there), and a second open migrates nothing.
        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            using SqliteConnection connection = database.Connect();
            Execute(connection, LogDatabase.Migrations[Before]);
            Assert.Equal("1", Scalar(database, "SELECT count(*) FROM embeddings;"));
        }
    }

    [Fact]
    public void The_control_migration_runs_on_an_existing_database_keeps_its_rows_and_runs_once()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        const int Before = 24;
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(Before)]))
        {
            Run(old, "INSERT INTO identities (id, module, kind, name, created_ms, created_by, updated_ms) VALUES ('p', 'faces', 'person', 'Person A', 1, 'admin', 1);");
        }

        using (ControlDatabase database = ControlDatabase.Open(path))
        {
            Assert.Equal("1", Scalar(database, "SELECT count(*) FROM identities;"));
            Assert.Equal("3", Scalar(database, "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('faces_samples', 'faces_verdicts', 'faces_identity_deletions');"));
            Assert.NotNull(new FaceSampleStore(database, "faces", _logs.Time).Add("p", "g/a.jpg", "upload", null, 0.9, "m", "1", Vector(1), "admin"));
        }

        using (ControlDatabase database = ControlDatabase.Open(path))
        {
            using SqliteConnection connection = database.Connect();
            Execute(connection, ControlDatabase.Migrations[Before]);
            Assert.Equal("1", Scalar(database, "SELECT count(*) FROM faces_samples;"));
        }
    }

    /// <summary>What a float becomes through float16, as a stored vector reads back.</summary>
    private static float Half16(float value) => (float)(Half)value;

    private static void Run(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        Execute(connection, sql);
    }

    private static void Run(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        Execute(connection, sql);
    }

    private static string? Scalar(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        return Query(connection, sql);
    }

    private static string? Scalar(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        return Query(connection, sql);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private static string? Query(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar()?.ToString();
    }
}
