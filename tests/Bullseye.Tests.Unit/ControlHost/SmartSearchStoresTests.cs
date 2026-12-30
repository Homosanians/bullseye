using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Smart search's scenes and text vectors, and every path that deletes its rows: the scene sweep (footage gone,
/// <c>smart_search.vector_days</c>), the events purge and the module's data delete. Vectors are synthetic.
/// </summary>
public sealed class SmartSearchStoresTests : IDisposable
{
    private const string Module = "smart_search";

    private readonly LogsHarness _logs = new();
    private readonly TempDirectory _directory = new();
    private readonly ControlDatabase _control;
    private readonly Meter _meter = new("Bullseye.Control.SmartSearchStoresTests." + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly SceneStore _scenes;

    public SmartSearchStoresTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        _scenes = new SceneStore(_logs.Database, _logs.Time, ModuleRegistry.Builtin().All.Single(module => module.Scenes is not null).Id);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _control.Dispose();
        _directory.Dispose();
        _logs.Dispose();
    }

    private static float[] Vector(int seed) => [.. Enumerable.Range(0, 8).Select(n => (float)Math.Sin(seed + (n * 0.7)))];

    private Scene AScene(string camera, DateTimeOffset from, DateTimeOffset to, int seed = 1)
    {
        var scene = new Scene(_scenes.NewId(), camera, from, to, SceneTriggers.Interval, null, string.Empty, 105, "siglip2-b16-224", "1", from);
        Assert.True(_scenes.Add(scene, Vector(seed)));
        return scene;
    }

    private void ACamera(string id) =>
        Run(_control, $"INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ('{id}', '{id}', 'Sim', 'H264', '192.0.2.80', x'00', 0);");

    private void AnObject(string id, string camera, string? eventId = null) =>
        Run(_logs.Database, $"INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('{id}', '{camera}', 'server_analytics', 'person', 1, {(eventId is null ? "NULL" : $"'{eventId}'")}, 1);");

    /// <summary>An image vector of an object, made by smart search at <paramref name="at"/>.</summary>
    private void AnImageVector(string objectId, DateTimeOffset at, string module = Module, string kind = "image")
    {
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", objectId, module, kind, "siglip2-b16-224", "1", Vector(2), at)));
    }

    private void AnAttribute(string objectId, string value = "upper_color:red")
    {
        var enrichments = new EnrichmentStore(_logs.Database, _logs.Time);
        Assert.True(enrichments.Add(new Enrichment(enrichments.NewId(), objectId, Module, "attribute", "recorded", "siglip2-b16-224", "1",
            "{}", 0.8, value, null, LogsHarness.Start, LogsHarness.Start)));
    }

    private static Wire.ExtentReply Footage(DateTimeOffset from) => new()
    {
        Streams =
        {
            new Wire.StreamExtent
            {
                Role = Wire.StreamRole.Main,
                Range = new Wire.TimeRange { StartUnixMs = from.ToUnixTimeMilliseconds(), EndUnixMs = LogsHarness.Start.ToUnixTimeMilliseconds() },
            },
        },
    };

    private SceneSweep Sweep(FakeMediaCore media) => new(_scenes, _logs.Database, _settings, media, _logs.Time, _logs.Loggers);

    private string? VectorsOf(string ownerKind, string ownerId) =>
        Scalar(_logs.Database, $"SELECT COUNT(*) FROM embeddings WHERE owner_kind = '{ownerKind}' AND owner_id = '{ownerId}';");

    [Fact]
    public async Task A_scene_whose_footage_is_gone_is_swept_with_its_vector()
    {
        DateTimeOffset footage = LogsHarness.Start.AddHours(-2);
        Scene gone = AScene("gate", footage.AddHours(-1), footage.AddMinutes(-1));
        Scene spans = AScene("gate", footage.AddMinutes(-5), footage.AddMinutes(5), seed: 2);
        Scene kept = AScene("gate", footage.AddMinutes(30), footage.AddMinutes(35), seed: 3);
        Scene unknown = AScene("door", footage.AddHours(-1), footage.AddMinutes(-1), seed: 4);
        var media = new FakeMediaCore
        {
            // The door's media core does not answer: not knowing is not a reason to delete.
            Extent = request => request.CameraId == "gate" ? Footage(footage) : throw new Bullseye.Control.Host.Media.MediaUnavailableException("away"),
        };
        using SceneSweep sweep = Sweep(media);

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Null(_scenes.Find(gone.Id));
        Assert.Equal("0", VectorsOf("scene", gone.Id));
        Assert.NotNull(_scenes.Find(spans.Id));
        Assert.Equal("1", VectorsOf("scene", spans.Id));
        Assert.NotNull(_scenes.Find(kept.Id));
        Assert.NotNull(_scenes.Find(unknown.Id));
        Assert.Equal("1", VectorsOf("scene", unknown.Id));
    }

    [Fact]
    public async Task Vector_days_sweeps_scenes_and_object_vectors_older_than_it_per_camera()
    {
        // The gate keeps them for a day, the door as long as their objects and footage (the global 0).
        ACamera("gate");
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { SmartSearchVectorDays = 1 }).IsSaved);
        DateTimeOffset old = LogsHarness.Start.AddDays(-3);
        DateTimeOffset fresh = LogsHarness.Start.AddHours(-1);
        Scene gateOld = AScene("gate", old, old.AddMinutes(5));
        Scene gateFresh = AScene("gate", fresh, fresh.AddMinutes(5), seed: 2);
        Scene doorOld = AScene("door", old, old.AddMinutes(5), seed: 3);
        AnObject("gate_old", "gate");
        AnObject("gate_fresh", "gate");
        AnObject("door_old", "door");
        AnImageVector("gate_old", old);
        AnImageVector("gate_fresh", fresh);
        AnImageVector("door_old", old);
        AnAttribute("gate_old");

        // Another module's vector and a face vector of the same old object are not smart search's to sweep.
        AnImageVector("gate_old", old, module: "other");
        AnImageVector("gate_old", old, module: "faces", kind: "face");
        using SceneSweep sweep = Sweep(new FakeMediaCore { Extent = _ => Footage(LogsHarness.Start.AddDays(-30)) });

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Null(_scenes.Find(gateOld.Id));
        Assert.Equal("0", VectorsOf("scene", gateOld.Id));
        Assert.NotNull(_scenes.Find(gateFresh.Id));
        Assert.NotNull(_scenes.Find(doorOld.Id));
        Assert.Equal("0", Scalar(_logs.Database, "SELECT COUNT(*) FROM embeddings WHERE owner_id = 'gate_old' AND module = 'smart_search';"));
        Assert.Equal("2", VectorsOf("object", "gate_old"));
        Assert.Equal("1", VectorsOf("object", "gate_fresh"));
        Assert.Equal("1", VectorsOf("object", "door_old"));

        // Attributes go with their objects, never by vector_days.
        Assert.Equal("1", Scalar(_logs.Database, "SELECT COUNT(*) FROM enrichments WHERE object_id = 'gate_old';"));
    }

    /// <summary><paramref name="count"/> objects on <paramref name="camera"/>, each with one smart search image vector made at <paramref name="at"/>.</summary>
    private void ManyVectors(string camera, int count, DateTimeOffset at)
    {
        byte[] vector = EmbeddingVectors.Encode(Vector(1));
        _logs.Database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i + 1 < $count)
                INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) SELECT $camera || '_' || i, $camera, 'server_analytics', 'person', 1, 1 FROM n;
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i + 1 < $count)
                INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                SELECT $camera || '_v' || i, 'object', $camera || '_' || i, 'smart_search', 'image', 'siglip2-b16-224', '1', 8, $vector, $at FROM n;
                """;
            command.Parameters.AddWithValue("$count", count);
            command.Parameters.AddWithValue("$camera", camera);
            command.Parameters.AddWithValue("$vector", vector);
            command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    private string? ImageVectorsOn(string camera) =>
        Scalar(_logs.Database, $"SELECT COUNT(*) FROM embeddings e JOIN objects o ON o.id = e.owner_id WHERE o.camera_id = '{camera}' AND e.kind = 'image';");

    [Fact]
    public async Task A_second_sweep_reads_no_object_vector_rows_with_one_camera_at_7_days()
    {
        ACamera("gate");
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { SmartSearchVectorDays = 7 }).IsSaved);
        DateTimeOffset old = LogsHarness.Start.AddDays(-10);
        ManyVectors("gate", SceneSweep.Batch + 50, old);
        ManyVectors("door", 300, old);
        using SceneSweep sweep = Sweep(new FakeMediaCore());

        SceneSweepResult first = await sweep.SweepOnceAsync(CancellationToken.None);
        _logs.Time.Advance(SceneSweep.Every);
        SceneSweepResult second = await sweep.SweepOnceAsync(CancellationToken.None);

        // Every one of the gate's goes, in more than one batch; the door's stay, and the next sweep reads none of them again.
        Assert.Equal(SceneSweep.Batch + 50, first.ObjectOwners.Count);
        Assert.Contains("gate_0", first.ObjectOwners);
        Assert.Equal("0", ImageVectorsOn("gate"));
        Assert.Equal("300", ImageVectorsOn("door"));
        Assert.Equal(0, second.ObjectVectorRowsRead);
        Assert.Empty(second.ObjectOwners);
    }

    [Fact]
    public async Task A_second_sweep_reads_no_object_vector_rows_with_the_box_at_30_days_and_one_camera_at_0()
    {
        Assert.True(_settings.SaveGlobal(new SettingsLayer { SmartSearchVectorDays = 30 }).IsSaved);
        ACamera("door");
        Assert.True(_settings.SaveCamera("door", new SettingsLayer { SmartSearchVectorDays = 0 }).IsSaved);
        DateTimeOffset old = LogsHarness.Start.AddDays(-40);
        ManyVectors("gate", 20, old);
        ManyVectors("door", 300, old);
        using SceneSweep sweep = Sweep(new FakeMediaCore());

        SceneSweepResult first = await sweep.SweepOnceAsync(CancellationToken.None);
        _logs.Time.Advance(SceneSweep.Every);
        SceneSweepResult second = await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(20, first.ObjectOwners.Count);
        Assert.Equal("0", ImageVectorsOn("gate"));
        Assert.Equal("300", ImageVectorsOn("door"));
        Assert.Equal(0, second.ObjectVectorRowsRead);
    }

    [Fact]
    public async Task A_clock_stepped_forward_and_back_does_not_stop_the_sweep()
    {
        ACamera("gate");
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { SmartSearchVectorDays = 7 }).IsSaved);
        using SceneSweep sweep = Sweep(new FakeMediaCore());
        _logs.Time.StepWallClock(TimeSpan.FromDays(365));
        await sweep.SweepOnceAsync(CancellationToken.None);
        _logs.Time.StepWallClock(TimeSpan.FromDays(-365));
        ManyVectors("gate", 5, LogsHarness.Start.AddDays(-10));

        SceneSweepResult after = await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(5, after.ObjectOwners.Count);
        Assert.Equal("0", ImageVectorsOn("gate"));
    }

    [Fact]
    public async Task Owners_of_a_rolled_back_batch_are_not_reported()
    {
        ACamera("gate");
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { SmartSearchVectorDays = 7 }).IsSaved);
        ManyVectors("gate", 150, LogsHarness.Start.AddDays(-10));

        // The second chunk of the batch's deletes fails, so the whole batch rolls back.
        Run(_logs.Database, "CREATE TRIGGER fail_one BEFORE DELETE ON embeddings WHEN old.id = 'gate_v99' BEGIN SELECT RAISE(ABORT, 'no'); END;");
        using SceneSweep sweep = Sweep(new FakeMediaCore());

        SceneSweepResult result = await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Empty(result.ObjectOwners);
        Assert.Equal("150", ImageVectorsOn("gate"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_object_vector_sweep_reads_only_indexes(bool oneCamera)
    {
        foreach (bool resume in new[] { false, true })
        {
            string plan = Plan(SceneSweep.ObjectVectorCandidates(oneCamera, resume));

            Assert.Contains("COVERING INDEX embeddings_by_module_time", plan, StringComparison.Ordinal);
            Assert.Contains("COVERING INDEX objects_by_camera", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("TEMP B-TREE", plan, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_scene_of_an_unknown_trigger_is_refused()
    {
        var scene = new Scene(_scenes.NewId(), "gate", LogsHarness.Start, LogsHarness.Start, "bogus", null, string.Empty, 1, "m", "1", LogsHarness.Start);

        Assert.Throws<ArgumentException>(() => _scenes.Add(scene, Vector(1)));
        Assert.Null(_scenes.Find(scene.Id));
    }

    /// <summary>The query plan of a candidates statement, its details one per line.</summary>
    private string Plan(string sql)
    {
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // The sweep's own statement.
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
#pragma warning restore CA2100
        foreach (string name in new[] { "$module", "$kind", "$from", "$to", "$batch", "$camera", "$except", "$c", "$o", "$r" })
        {
            command.Parameters.AddWithValue(name, name is "$from" or "$to" or "$batch" or "$c" or "$r" ? 1L : "x");
        }

        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return string.Join("\n", lines);
    }

    [Fact]
    public async Task Vector_days_on_the_box_reaches_cameras_without_their_own_layer()
    {
        Assert.True(_settings.SaveGlobal(new SettingsLayer { SmartSearchVectorDays = 1 }).IsSaved);
        ACamera("door");
        Assert.True(_settings.SaveCamera("door", new SettingsLayer { SmartSearchVectorDays = 0 }).IsSaved);
        DateTimeOffset old = LogsHarness.Start.AddDays(-3);
        AnObject("gate_old", "gate");
        AnObject("door_old", "door");
        AnImageVector("gate_old", old);
        AnImageVector("door_old", old);
        using SceneSweep sweep = Sweep(new FakeMediaCore());

        await sweep.SweepOnceAsync(CancellationToken.None);

        Assert.Equal("0", VectorsOf("object", "gate_old"));
        Assert.Equal("1", VectorsOf("object", "door_old"));
    }

    [Fact]
    public void Purging_an_object_removes_its_image_vector_and_attributes()
    {
        Run(_logs.Database, """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'gate', 'info', 1, 2, 'm', 2);
            """);
        AnObject("old", "gate", "000000000001aaaa");
        AnImageVector("old", LogsHarness.Start);
        AnAttribute("old");

        Assert.Equal(1, _logs.Events.Purge(LogsHarness.Start, keepAtMost: 1000));

        Assert.Equal("0", VectorsOf("object", "old"));
        Assert.Equal("0", Scalar(_logs.Database, "SELECT COUNT(*) FROM enrichments WHERE object_id = 'old';"));
    }

    [Fact]
    public void Module_delete_all_leaves_no_row_of_smart_search_in_any_table()
    {
        ModuleManifest manifest = ModuleRegistry.Builtin().Find(Module)!;
        AnObject("o", "gate");
        AnImageVector("o", LogsHarness.Start);
        AnImageVector("o", LogsHarness.Start, module: "other");
        AnAttribute("o");
        AScene("gate", LogsHarness.Start, LogsHarness.Start.AddMinutes(1));
        new TextVectorCache(_logs.Database, _logs.Time).Put("a red car", "siglip2-b16-224", "1", Vector(5));
        Run(_logs.Database, """
            INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j1', 'o', 'gate', 'smart_search', 'detection', 1, 2, 'queued', 1);
            INSERT INTO tier2_jobs (id, object_id, camera_id, module, klass, from_ms, to_ms, state, enqueued_ms) VALUES ('j2', 'o', 'gate', 'other', 'detection', 1, 2, 'queued', 1);
            INSERT INTO tier2_usage (hour_ms, camera_id, module, accelerator_s, wall_s) VALUES (0, 'gate', 'smart_search', 1, 1);
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ('000000000002aaaa', 'server_analytics', 'person', 'gate', 'info', 1, 2, 'p', '{"enrichment.smart_search":"{}"}', 1);
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'appearance', 'gate', 'info', 1, 2, 'm', 2);
            """);
        Run(_control, """
            INSERT INTO reindex_runs (id, camera_id, module, from_ms, to_ms, model_version, state, requested_by, requested_ms) VALUES ('r1', 'gate', 'smart_search', 1, 2, '1', 'done', 'admin', 1);
            """);

        long changes = _logs.Events.Changes().Last;

        ModuleDataDeletion deletion = new ModuleData(_control, _logs.Database).Delete(manifest);

        // One statement over the whole log: no event of it is a change with a number.
        Assert.Equal(changes, _logs.Events.Changes().Last);
        Assert.Empty(_logs.Events.ChangedAfter(0, 100, live: false).Items);
        Assert.Null(deletion.FailedDatabase);
        foreach (ModuleTable table in manifest.Tables)
        {
            string where = table.Shared ? " WHERE module = 'smart_search'" : string.Empty;
            string sql = $"SELECT COUNT(*) FROM {table.Table}{where};";
            Assert.Equal("0", table.Database == "logs" ? Scalar(_logs.Database, sql) : Scalar(_control, sql));
        }

        Assert.Equal("0", Scalar(_logs.Database, "SELECT COUNT(*) FROM events WHERE kind = 'appearance';"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT COUNT(*) FROM events WHERE kind = 'person';"));
        Assert.Equal("0", Scalar(_logs.Database, "SELECT COUNT(*) FROM events WHERE json_extract(data, '$.\"enrichment.smart_search\"') IS NOT NULL;"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT COUNT(*) FROM embeddings WHERE module = 'other';"));
        Assert.Equal("1", Scalar(_logs.Database, "SELECT COUNT(*) FROM tier2_jobs WHERE module = 'other';"));
    }

    [Fact]
    public void The_text_cache_keeps_1000_rows_least_recently_used_first_out()
    {
        var cache = new TextVectorCache(_logs.Database, _logs.Time);
        for (int n = 0; n < TextVectorCache.Capacity; n++)
        {
            cache.Put($"query {n}", "siglip2-b16-224", "1", Vector(n));
            _logs.Time.Advance(TimeSpan.FromSeconds(1));
        }

        // The oldest is read, so the second oldest is now the least recently used.
        Assert.NotNull(cache.Get("query 0", "siglip2-b16-224", "1"));
        _logs.Time.Advance(TimeSpan.FromSeconds(1));
        cache.Put("one more", "siglip2-b16-224", "1", Vector(-1));

        Assert.Equal(TextVectorCache.Capacity, cache.Count());
        Assert.NotNull(cache.Get("query 0", "siglip2-b16-224", "1"));
        Assert.Null(cache.Get("query 1", "siglip2-b16-224", "1"));
        Assert.NotNull(cache.Get("one more", "siglip2-b16-224", "1"));

        // The same text of another model version is another row; the text itself is never stored.
        Assert.Null(cache.Get("query 0", "siglip2-b16-224", "2"));
        Assert.Equal("0", Scalar(_logs.Database, "SELECT COUNT(*) FROM smart_search_text_vectors WHERE text_hash LIKE '%query%';"));
        float[] read = cache.Get("one more", "siglip2-b16-224", "1")!;
        Assert.Equal(8, read.Length);
        Assert.Equal(Vector(-1)[3], read[3], 2);
    }

    [Fact]
    public void A_still_scene_is_extended_and_the_latest_scene_is_found_by_model_version()
    {
        Scene first = AScene("gate", LogsHarness.Start, LogsHarness.Start.AddMinutes(5));
        Scene second = AScene("gate", LogsHarness.Start.AddMinutes(10), LogsHarness.Start.AddMinutes(15), seed: 2);

        Assert.Equal(second.Id, _scenes.Latest("gate", "siglip2-b16-224", "1")!.Id);
        Assert.Null(_scenes.Latest("gate", "siglip2-b16-224", "2"));
        Assert.True(_scenes.Extend(second.Id, LogsHarness.Start.AddMinutes(30)));

        Assert.Equal(LogsHarness.Start.AddMinutes(30), _scenes.Find(second.Id)!.To);
        Assert.Equal(first.To, _scenes.Find(first.Id)!.To);
        Assert.Single(new EmbeddingStore(_logs.Database, _logs.Time).ForOwner("scene", second.Id));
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
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
