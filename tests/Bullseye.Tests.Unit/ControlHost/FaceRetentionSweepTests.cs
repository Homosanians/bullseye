using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1h Task 8: face retention. Unknown faces' crops and vectors go after <c>analysis.unknown_face_days</c>, unnamed faces' vectors after
/// <c>analysis.face_embedding_days</c>, each with the camera's own value. What must never go is pinned: enrolled samples, named sightings,
/// other modules' data, events and objects, anything a case holds, and any file outside the faces folder. Crops are real files in a real
/// crop store; vectors are synthetic; no name is ever logged.
/// </summary>
public sealed class FaceRetentionSweepTests : IDisposable
{
    private static readonly DateTimeOffset Now = LogsHarness.Start;
    private static readonly DateTimeOffset Old = Now.AddDays(-20);

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.FaceRetentionSweepTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly CameraStore _cameras;
    private readonly CaseStore _cases;
    private readonly EnrichmentCropStore _crops;
    private readonly FaceSampleStore _samples;
    private readonly IdentityStore _people;

    public FaceRetentionSweepTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        _cameras = new CameraStore(_control, new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential), _logs.Time);
        foreach ((string camera, string address) in new[] { ("door", "192.0.2.10"), ("yard", "192.0.2.11") })
        {
            _cameras.Add(new CameraRecord(camera, camera, "Acme", "Dome", address, null, null, null, Now),
                new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://{address}/main"), null));
        }

        _cases = new CaseStore(_control, _logs.Time);
        _crops = new EnrichmentCropStore(_logs.Directory.Path, _logs.Loggers);
        _samples = new FaceSampleStore(_control, "faces", _logs.Time, _crops, _logs.Database);
        _people = new IdentityStore(_control, _logs.Time);
    }

    public void Dispose()
    {
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    private FaceRetentionSweep Sweep(IEnrichmentCrops? crops = null) =>
        new(new FaceSightingStore(_logs.Database, crops ?? _crops, "faces"), _samples, _settings, _cameras, _cases, _logs.Time, _logs.Loggers);

    private void Global(SettingsLayer layer) => Assert.True(_settings.SaveGlobal(layer).IsSaved);

    private void Camera(string camera, SettingsLayer layer) => Assert.True(_settings.SaveCamera(camera, layer).IsSaved);

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    private void AnObject(string id, string camera = "door", string? eventId = null, DateTimeOffset? start = null, DateTimeOffset? end = null)
    {
        long from = (start ?? Old).ToUnixTimeMilliseconds();
        long to = (end ?? (start ?? Old).AddSeconds(30)).ToUnixTimeMilliseconds();
        Run(_logs.Database, $"""
            INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, event_id, updated_ms)
            VALUES ('{id}', '{camera}', 'server_analytics', 'person', {from}, {to}, {(eventId is null ? "NULL" : $"'{eventId}'")}, 1);
            """);
    }

    /// <summary>A crop file in the real store, in <paramref name="module"/>'s folder.</summary>
    private string ACrop(string name, string module = "faces", string owner = "door") => _crops.Write(module, owner, Old, name, [0xFF, 0xD8, 0xFF, 0xD9]);

    /// <summary>A face of an object: one enrichment naming <paramref name="crop"/> (and <paramref name="identity"/>, or unknown) and its vector.</summary>
    private void AFace(string objectId, string crop, string? identity = null, DateTimeOffset? at = null, int seed = 1)
    {
        DateTimeOffset when = at ?? Old;
        // Written as any row could be, so a crop ref the stores would never make reaches the sweep.
        using (SqliteConnection connection = _logs.Database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, crop_ref, at_ms, created_ms)
                VALUES ($id, $object, 'faces', 'face', 'recorded', 'face_embed', 'v1', '{"quality":0.8}', 0.8, $identity, $crop, $at, $at);
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("$object", objectId);
            command.Parameters.AddWithValue("$identity", (object?)identity ?? DBNull.Value);
            command.Parameters.AddWithValue("$crop", crop);
            command.Parameters.AddWithValue("$at", when.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
        }

        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", objectId, "faces", "face", "face_embed", "v1", Vector(seed), when)));
    }

    private string FaceRows(string objectId) => Scalar(_logs.Database, $"SELECT count(*) FROM enrichments WHERE object_id = '{objectId}' AND kind = 'face';")!;

    private string FaceVectors(string objectId) =>
        Scalar(_logs.Database, $"SELECT count(*) FROM embeddings WHERE owner_kind = 'object' AND owner_id = '{objectId}' AND kind = 'face';")!;

    private bool Exists(string crop) => _crops.PathOf(crop) is not null;

    [Fact]
    public void Unknown_face_days_zero_keeps_no_crop_or_vector_of_an_unknown_face()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) });
        AnObject("unknown");
        string crop = ACrop("unknown");
        AFace("unknown", crop, at: Now - FaceRetentionSweep.Grace - TimeSpan.FromMinutes(1));

        FaceSweepResult result = Sweep().SweepNow();

        Assert.Equal(2, result.UnknownRows);
        Assert.Equal("0", FaceRows("unknown"));
        Assert.Equal("0", FaceVectors("unknown"));
        Assert.False(Exists(crop));
    }

    [Fact]
    public void Unknown_face_days_zero_leaves_a_face_within_the_grace_its_naming_may_still_be_on_the_way()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) });
        AnObject("fresh");
        string crop = ACrop("fresh");
        AFace("fresh", crop, at: Now - TimeSpan.FromMinutes(1));

        Assert.Equal(0, Sweep().SweepNow().UnknownRows);
        Assert.Equal("1", FaceRows("fresh"));
        Assert.True(Exists(crop));
    }

    [Fact]
    public void Face_embedding_days_deletes_old_vectors_of_unnamed_faces_and_keeps_their_crops()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.Indefinite, FaceEmbeddingDays = 14 });
        AnObject("old");
        AnObject("new");
        string oldCrop = ACrop("old");
        AFace("old", oldCrop);
        AFace("new", ACrop("new"), at: Now.AddDays(-1));

        FaceSweepResult result = Sweep().SweepNow();

        Assert.Equal(1, result.Vectors);
        Assert.Equal("0", FaceVectors("old"));
        Assert.Equal("1", FaceRows("old"));
        Assert.True(Exists(oldCrop));
        Assert.Equal("1", FaceVectors("new"));
    }

    [Fact]
    public void Face_embedding_days_zero_keeps_vectors_however_old()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.Indefinite, FaceEmbeddingDays = 0 });
        AnObject("ancient");
        AFace("ancient", ACrop("ancient"), at: Now.AddDays(-3000));

        Assert.Equal(default, Sweep().SweepNow());
        Assert.Equal("1", FaceVectors("ancient"));
    }

    [Fact]
    public void A_camera_s_own_values_win_over_the_global_ones()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(7), FaceEmbeddingDays = 7 });
        Camera("yard", new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(30), FaceEmbeddingDays = 30 });
        AnObject("at_door", camera: "door");
        AnObject("in_yard", camera: "yard");
        string door = ACrop("at_door");
        string yard = ACrop("in_yard", owner: "yard");
        AFace("at_door", door);
        AFace("in_yard", yard);

        Assert.Equal(2, Sweep().SweepNow().UnknownRows);

        Assert.False(Exists(door));
        Assert.True(Exists(yard));
        Assert.Equal("1", FaceRows("in_yard"));
        Assert.Equal("1", FaceVectors("in_yard"));
    }

    [Fact]
    public void A_camera_that_was_deleted_follows_the_global_values_and_one_with_faces_off_is_swept_too()
    {
        Global(new SettingsLayer { FaceRecognition = false });
        AnObject("gone_camera", camera: "removed");
        AnObject("faces_off", camera: "door");
        string gone = ACrop("gone", owner: "removed");
        string off = ACrop("off");
        AFace("gone_camera", gone);
        AFace("faces_off", off);

        Assert.Equal(4, Sweep().SweepNow().UnknownRows);
        Assert.False(Exists(gone));
        Assert.False(Exists(off));
    }

    [Fact]
    public void Enrolled_samples_are_never_swept()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0), FaceEmbeddingDays = 1 });
        Identity person = _people.Create("faces", "person", null, "admin");
        AnObject("source");
        AFace("source", ACrop("source"));

        // The sample's own copy in the real gallery folder, and a face row of the swept sighting that names it (a row gone wrong).
        string galleryCrop = ACrop("sample", module: "faces" + FaceCropStore.GallerySuffix, owner: "person");
        FaceSample sample = _samples.Add(person.Id, galleryCrop, "sighting", "source", 0.9, "face_embed", "v1", Vector(3), "admin")!;
        AFace("source", galleryCrop, seed: 2);
        _logs.Time.Advance(TimeSpan.FromDays(4000));

        Sweep().SweepNow();

        Assert.Equal("0", FaceRows("source"));
        FaceSample kept = Assert.Single(_samples.Samples(person.Id));
        Assert.Equal(sample.Id, kept.Id);
        Assert.Equal("1", Scalar(_control, $"SELECT count(*) FROM faces_samples WHERE id = '{sample.Id}' AND vector IS NOT NULL;"));
        Assert.True(Exists(galleryCrop));
        Assert.NotNull(_people.Get(person.Id));
    }

    [Fact]
    public void A_sighting_that_named_a_person_keeps_its_crops_and_vectors()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0), FaceEmbeddingDays = 1 });
        AnObject("named");
        string crop = ACrop("named");
        AFace("named", crop, identity: "someone");
        AFace("named", ACrop("named_2"), seed: 2);

        Assert.Equal(default, Sweep().SweepNow());
        Assert.Equal("2", FaceRows("named"));
        Assert.Equal("2", FaceVectors("named"));
        Assert.True(Exists(crop));
    }

    [Fact]
    public void Other_modules_data_events_and_objects_survive_every_sweep()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0), FaceEmbeddingDays = 1 });
        Run(_logs.Database, "INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'door', 'info', 1, 2, 'm', 2);");
        AnObject("o", eventId: "000000000001aaaa");
        AFace("o", ACrop("face"));
        string plate = ACrop("plate", module: "plates");
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time, _crops);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), "o", "plates", "plate", "recorded", "lpr", "v1", "{}", 0.9, "AB123", plate, Old, Old)));
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", "o", "smart_search", "image", "clip", "v1", Vector(5), Old)));

        Sweep().SweepNow();

        Assert.Equal("0", FaceRows("o"));
        Assert.True(Exists(plate));
        Assert.Single(enrichments.ForObject("o", "plates"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT count(*) FROM embeddings WHERE kind = 'image';"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT count(*) FROM events;"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT count(*) FROM objects;"));
    }

    [Fact]
    public void Faces_a_case_holds_are_kept_by_event_and_by_span_open_or_closed()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0), FaceEmbeddingDays = 1 });
        Run(_control, """
            INSERT INTO cases (id, title, summary, status, owner_id, owner_name, created_ms, updated_ms)
            VALUES ('open_case', 'Open', '', 'open', NULL, 'Admin', 1, 1), ('closed_case', 'Closed', '', 'closed', NULL, 'Admin', 1, 1);
            """);
        _cases.AddClip("open_case", "door", "main", Old.AddHours(-1), Old.AddHours(-1).AddMinutes(5), string.Empty, "admin", eventId: "000000000002bbbb");
        _cases.AddClip("closed_case", "door", "main", Old.AddMinutes(-1), Old.AddMinutes(1), string.Empty, "admin");
        AnObject("by_event", eventId: "000000000002bbbb", start: Old.AddDays(-2));
        AnObject("by_span", start: Old);
        AnObject("other_camera", camera: "yard", start: Old);
        AnObject("after_the_clip", start: Old.AddMinutes(1));
        string byEvent = ACrop("by_event");
        string bySpan = ACrop("by_span");
        string other = ACrop("other", owner: "yard");
        string after = ACrop("after");
        AFace("by_event", byEvent);
        AFace("by_span", bySpan);
        AFace("other_camera", other);
        AFace("after_the_clip", after);

        Sweep().SweepNow();

        Assert.True(Exists(byEvent));
        Assert.True(Exists(bySpan));
        Assert.Equal("1", FaceVectors("by_event"));
        Assert.Equal("1", FaceVectors("by_span"));
        Assert.False(Exists(other));
        Assert.False(Exists(after));
    }

    [Fact]
    public void A_face_row_naming_a_file_outside_the_faces_folder_never_deletes_it()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) });
        string plate = ACrop("plate", module: "plates");
        string sample = ACrop("shared", owner: "gallery");
        string gallery = ACrop("copy", module: "faces" + FaceCropStore.GallerySuffix, owner: "person");
        Identity person = _people.Create("faces", "person", null, "admin");
        Assert.NotNull(_samples.Add(person.Id, sample, "upload", null, 0.9, "face_embed", "v1", Vector(4), "admin"));
        Assert.NotNull(_samples.Add(person.Id, gallery, "sighting", "gallery_ref", 0.8, "face_embed", "v1", Vector(5), "admin"));
        string outside = Path.Combine(_logs.Directory.Path, "outside.jpg");
        File.WriteAllBytes(outside, [1, 2, 3]);
        string underData = Path.Combine(_logs.Directory.Path, "crops", "plates", "loose.jpg");
        File.WriteAllBytes(underData, [1, 2, 3]);
        AnObject("plate_ref");
        AnObject("sample_ref");
        AnObject("up_and_out");
        AnObject("through_faces");
        AnObject("gallery_ref");
        AFace("plate_ref", plate);
        AFace("sample_ref", sample);
        AFace("up_and_out", "../outside.jpg");
        AFace("through_faces", "faces/../plates/loose.jpg");
        AFace("gallery_ref", gallery);

        // Folders whose names only start like the faces folder, their files held by nothing: the folder is matched whole.
        string unheldGallery = ACrop("loose", module: "faces" + FaceCropStore.GallerySuffix, owner: "person");
        string lookalike = ACrop("other", module: "facesX");
        AnObject("unheld_gallery_ref");
        AnObject("lookalike_ref");
        AFace("unheld_gallery_ref", unheldGallery);
        AFace("lookalike_ref", lookalike);

        FaceSweepResult result = Sweep().SweepNow();

        Assert.Equal(14, result.UnknownRows);
        Assert.True(Exists(plate));
        Assert.True(Exists(sample));
        Assert.True(Exists(gallery));
        Assert.True(Exists(unheldGallery));
        Assert.True(Exists(lookalike));
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(underData));
    }

    [Fact]
    public void A_sweep_is_idempotent_and_a_failed_file_delete_is_finished_by_the_orphan_sweep()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) });
        AnObject("o");
        string crop = ACrop("o");
        AFace("o", crop);
        var failing = new FailOnce(_crops);

        FaceSweepResult first = Sweep(failing).SweepNow();

        // The rows went in their transaction; the file stayed when its delete threw. Nothing is left for the next run.
        Assert.Equal("0", FaceRows("o"));
        Assert.Equal("0", FaceVectors("o"));
        Assert.True(Exists(crop));
        Assert.Equal(1, first.CamerasFailed);
        Assert.Equal(default, Sweep().SweepNow());

        // The orphan sweep takes the file no row names.
        File.SetLastWriteTimeUtc(_crops.PathOf(crop)!, (Now - TimeSpan.FromHours(1)).UtcDateTime);
        Assert.Equal(1, new Bullseye.Control.Host.Tier2.EnrichmentCropSweep(_crops, _logs.Database, _control, _logs.Time, _logs.Loggers).SweepOnce());
        Assert.False(Exists(crop));
    }

    [Fact]
    public void A_sweep_logs_counts_only()
    {
        Global(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) });
        Identity person = _people.Create("faces", "person", "Pat Example", "admin");
        AnObject("stranger");
        AnObject("named");
        AFace("stranger", ACrop("stranger"));
        AFace("named", ACrop("named"), identity: person.Id);

        Sweep().SweepNow();

        string[] said = [.. _logs.Logs.Lines.Where(line => line.Message.Contains("Face retention", StringComparison.Ordinal)).Select(line => line.ToString())];
        Assert.NotEmpty(said);
        Assert.All(said, line =>
        {
            Assert.DoesNotContain(person.Id, line, StringComparison.Ordinal);
            Assert.DoesNotContain("Pat Example", line, StringComparison.Ordinal);
            Assert.DoesNotContain("stranger", line, StringComparison.Ordinal);
            Assert.DoesNotContain("door", line, StringComparison.Ordinal);
            Assert.DoesNotContain("faces/", line, StringComparison.Ordinal);
        });
        Assert.DoesNotContain(person.Id, _logs.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Pat Example", _logs.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_store_given_no_faces_folder_deletes_no_file()
    {
        AnObject("o");
        string crop = ACrop("o");
        AFace("o", crop);

        Assert.Equal(2, new FaceSightingStore(_logs.Database, _crops).SweepUnknown("door", Now));

        Assert.Equal("0", FaceRows("o"));
        Assert.True(Exists(crop));
    }

    [Fact]
    public void A_wall_clock_jump_forward_skips_that_sweep_and_the_next_one_runs()
    {
        AnObject("recent");
        string crop = ACrop("recent");
        AFace("recent", crop, at: Now.AddDays(-1));
        FaceRetentionSweep sweep = Sweep();
        Assert.Equal(default, sweep.SweepNow());

        // The wall clock leaps a month while an hour passes: nothing goes on that tick.
        _logs.Time.Advance(TimeSpan.FromHours(1));
        _logs.Time.StepWallClock(TimeSpan.FromDays(30));
        FaceSweepResult jumped = sweep.SweepNow();

        Assert.True(jumped.ClockJumped);
        Assert.Equal(0, jumped.UnknownRows);
        Assert.Equal("1", FaceRows("recent"));
        Assert.True(Exists(crop));

        // The next tick, with the clocks agreeing again, sweeps by the clock it now has.
        _logs.Time.Advance(TimeSpan.FromHours(1));
        FaceSweepResult next = sweep.SweepNow();
        Assert.False(next.ClockJumped);
        Assert.Equal(2, next.UnknownRows);
    }

    [Fact]
    public void An_unexpected_failure_in_a_tick_is_logged_and_the_next_tick_carries_on()
    {
        AnObject("at_door", camera: "door");
        AnObject("in_yard", camera: "yard");
        AFace("at_door", ACrop("at_door"));
        AFace("in_yard", ACrop("in_yard", owner: "yard"));
        FaceRetentionSweep sweep = Sweep(new FailOnce(_crops, new NotSupportedException("Not expected.")));

        sweep.Tick();

        Assert.Single(_logs.Logs.Lines, line => line.Message.Contains("NotSupportedException", StringComparison.Ordinal));
        Assert.Equal("1", FaceRows("in_yard"));

        sweep.Tick();

        Assert.Equal("0", FaceRows("in_yard"));
    }

    /// <summary>A crop store whose first delete throws after nothing was deleted: a disk error between a commit and its files.</summary>
    private sealed class FailOnce(IEnrichmentCrops inner, Exception? error = null) : IEnrichmentCrops
    {
        private bool _failed;

        public void Delete(IReadOnlyList<string> cropRefs)
        {
            if (!_failed)
            {
                _failed = true;
                throw error ?? new IOException("The disk said no.");
            }

            inner.Delete(cropRefs);
        }
    }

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
