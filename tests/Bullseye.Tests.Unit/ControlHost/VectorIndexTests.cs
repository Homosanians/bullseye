using System.Diagnostics;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 8 (D12): the int8 index of image vectors, by model and version, cameras and time, an owner scored by its best row; the
/// resident part capped, older rows read from SQLite; built only while the module is on. Vectors are synthetic.
/// </summary>
public sealed class VectorIndexTests : IDisposable
{
    private const string Module = "smart_search";
    private const string Model = "siglip2-b16-224";
    private const int Dim = 64;

    private readonly LogsHarness _logs = new();

    public void Dispose() => _logs.Dispose();

    private static DateTimeOffset At(int minute) => LogsHarness.Start.AddMinutes(minute);

    /// <summary>A unit vector pointing mostly along <paramref name="axis"/>, with a little of <paramref name="seed"/>'s noise.</summary>
    private static float[] Along(int axis, double weight = 1, int seed = 0, int dim = Dim)
    {
        var random = new Random(seed);
        float[] vector = [.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5) * 0.1f)];
        vector[axis] += (float)weight;
        return Unit(vector);
    }

    private static float[] Unit(float[] vector)
    {
        double norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        return [.. vector.Select(value => (float)(value / norm))];
    }

    private static VectorRow ObjectRow(string owner, string camera, DateTimeOffset at, float[] vector, string version = "1", string model = Model) =>
        new("object", owner, camera, model, version, at, at, at, vector);

    private static VectorQuery Ask(float[] vector, string version = "1", IReadOnlyCollection<string>? cameras = null, int k = 10,
        DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        new(vector, Model, version, cameras, from ?? At(-100_000), to ?? At(100_000), k);

    [Fact]
    public void Only_vectors_of_the_querys_model_version_are_compared()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("old", "gate", At(1), Along(0), version: "1"));
        index.Add(ObjectRow("new", "gate", At(2), Along(0), version: "2"));
        index.Add(ObjectRow("other", "gate", At(3), Along(0, dim: 32), model: "mobileclip2-s0"));

        Assert.Equal(["old"], index.Query(Ask(Along(0), version: "1")).Select(hit => hit.OwnerId));
        Assert.Equal(1, index.LastScanned);
        Assert.Equal(["new"], index.Query(Ask(Along(0), version: "2")).Select(hit => hit.OwnerId));
        Assert.Empty(index.Query(Ask(Along(0), version: "3")));
        Assert.Equal(0, index.LastScanned);
    }

    [Fact]
    public void A_query_of_another_length_is_refused()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("a", "gate", At(1), Along(0)));

        Assert.Throws<ArgumentException>(() => index.Query(Ask(Along(0, dim: 32))));
    }

    [Fact]
    public void Rows_outside_the_asked_cameras_are_never_scored()
    {
        var index = new QuantizedVectorIndex();
        for (int n = 0; n < 50; n++)
        {
            index.Add(ObjectRow("gate" + n, "gate", At(n), Along(n % Dim, seed: n)));
            index.Add(ObjectRow("door" + n, "door", At(n), Along(n % Dim, seed: n + 100)));
        }

        IReadOnlyList<RankedOwner> hits = index.Query(Ask(Along(3), cameras: ["gate"], k: 100));

        Assert.Equal(50, index.LastScanned);
        Assert.All(hits, hit => Assert.Equal("gate", hit.CameraId));
        Assert.Contains(hits, hit => hit.OwnerId == "gate3");
    }

    [Fact]
    public void Rows_outside_the_asked_time_are_never_scored_and_a_scene_counts_by_its_span()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("early", "gate", At(1), Along(0)));
        index.Add(ObjectRow("inside", "gate", At(30), Along(0)));
        // A parked car: one scene from 14:05 to 16:30, made at its start.
        index.Add(new VectorRow("scene", "parked", "gate", Model, "1", At(5), At(5), At(150), Along(0)));

        IReadOnlyList<RankedOwner> hits = index.Query(Ask(Along(0), from: At(20), to: At(60)));

        Assert.Equal(["inside", "parked"], hits.Select(hit => hit.OwnerId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Int8_order_agrees_with_float_order_on_the_top_10()
    {
        const int dim = 768;
        var random = new Random(7);
        float[] query = Unit([.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5))]);
        var rows = new List<(string Owner, float[] Vector)>();
        for (int n = 0; n < 2000; n++)
        {
            // Ten rows on a ladder of closeness to the query (about 0.006 of cosine apart, under the 0.016 between a band's good and strong), the rest further.
            float[] noise = [.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5))];
            // The noise is made square to the query, so a row's closeness is its share alone.
            double along = noise.Zip(query, (e, q) => (double)e * q).Sum();
            noise = Unit([.. noise.Zip(query, (e, q) => (float)(e - (along * q)))]);
            double share = n < 10 ? 0.3 + (0.004 * n) : random.NextDouble() * 0.25;
            rows.Add(("o" + n, Unit([.. query.Zip(noise, (q, e) => (float)((share * q) + ((1 - share) * e)))])));
        }

        var index = new QuantizedVectorIndex();
        foreach ((string owner, float[] vector) in rows)
        {
            index.Add(new VectorRow("object", owner, "gate", Model, "1", At(1), At(1), At(1), vector));
        }

        var exact = rows.Select(row => (row.Owner, Score: row.Vector.Zip(query, (a, b) => (double)a * b).Sum()))
            .OrderByDescending(row => row.Score).Take(10).ToList();
        IReadOnlyList<RankedOwner> top = index.Query(new VectorQuery(query, Model, "1", null, At(0), At(2), 10));

        Assert.Equal(exact.Select(row => row.Owner), top.Select(hit => hit.OwnerId));
        Assert.All(top.Zip(exact), pair => Assert.InRange(pair.First.Score - pair.Second.Score, -0.005, 0.005));
    }

    [Fact]
    public void Past_its_cap_the_index_keeps_the_newest_rows_and_never_takes_an_older_one()
    {
        // Room for about ten rows of 64 dimensions.
        var index = new QuantizedVectorIndex(residentBytes: 10 * QuantizedVectorIndex.BytesPerRow(Dim, ownerIdLength: 3));
        for (int n = 0; n < 30; n++)
        {
            index.Add(ObjectRow("o" + n, "gate", At(n), Along(0, seed: n)));
        }

        Assert.InRange(index.Rows, 1, 10);
        Assert.True(index.ResidentFrom > At(19));
        index.Add(ObjectRow("late", "gate", At(2), Along(0)));
        Assert.DoesNotContain(index.Query(Ask(Along(0), k: 100)), hit => hit.OwnerId == "late");
    }

    [Fact]
    public void A_removed_owner_leaves_the_index_with_all_its_rows()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("a", "gate", At(1), Along(0)));
        index.Add(ObjectRow("a", "gate", At(2), Along(1)));
        index.Add(new VectorRow("scene", "a", "gate", Model, "1", At(3), At(3), At(3), Along(0)));

        index.Remove("object", ["a"]);

        Assert.Equal([("scene", "a")], index.Query(Ask(Along(0))).Select(hit => (hit.OwnerKind, hit.OwnerId)));
        Assert.Equal(1, index.Rows);
    }

    [Fact]
    public void A_rows_owner_id_counts_toward_the_cap()
    {
        // A row is its int8 vector, its scale, time, span and references, and its owner id's string: a million SigLIP 2 rows of global
        // ids are counted at about 850 MiB, more than their 732 MiB of vectors.
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow(new string('a', 26), "gate", At(1), Along(0)));
        Assert.Equal(QuantizedVectorIndex.BytesPerRow(Dim), index.Bytes);
        Assert.InRange(1_000_000L * QuantizedVectorIndex.BytesPerRow(768) / (1024 * 1024), 800, 900);

        index.Remove("object", [new string('a', 26)]);
        Assert.Equal(0, index.Bytes);
    }

    // --- The index on the logs database: built lazily, only while the module is on; older hours from SQLite. ---

    private void AnObject(string id, string camera, string? eventId = null) =>
        Run($"INSERT INTO objects (id, camera_id, source, label, start_ms, event_id, updated_ms) VALUES ('{id}', '{camera}', 'server_analytics', 'person', 1, {(eventId is null ? "NULL" : $"'{eventId}'")}, 1);");

    private void AVector(string objectId, DateTimeOffset at, float[] vector, string version = "1")
    {
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", objectId, Module, "image", Model, version, vector, at)));
    }

    private Scene AScene(string camera, DateTimeOffset from, DateTimeOffset to, float[] vector)
    {
        var scenes = new SceneStore(_logs.Database, _logs.Time, Module);
        var scene = new Scene(scenes.NewId(), camera, from, to, SceneTriggers.Interval, null, string.Empty, 105, Model, "1", from);
        Assert.True(scenes.Add(scene, vector));
        return scene;
    }

    [Fact]
    public void The_index_is_not_built_while_the_module_is_off()
    {
        AnObject("a", "gate");
        AVector("a", At(1), Along(0));
        bool on = false;
        var search = new VectorSearch(_logs.Database, Module, () => on);

        Assert.Empty(search.Query(Ask(Along(0))));
        Assert.False(search.IsBuilt);
        Assert.Equal(0, search.Builds);
        search.Refresh("object", ["a"]);
        Assert.False(search.IsBuilt);

        on = true;
        Assert.Equal(["a"], search.Query(Ask(Along(0))).Select(hit => hit.OwnerId));
        Assert.True(search.IsBuilt);
        Assert.Equal(1, search.ResidentRows);

        // Switched off: the settings' change drops it at once, and a query answers nothing.
        on = false;
        search.Recheck();
        Assert.False(search.IsBuilt);
        Assert.Equal(0, search.ResidentRows);
        Assert.Empty(search.Query(Ask(Along(0))));
        Assert.Equal(1, search.Builds);
    }

    [Fact]
    public void A_purged_object_leaves_the_index()
    {
        Run("""
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, updated_ms) VALUES ('000000000001aaaa', 'server_analytics', 'object', 'gate', 'info', 1, 2, 'm', 2);
            """);
        AnObject("old", "gate", "000000000001aaaa");
        AVector("old", At(1), Along(0));
        AnObject("kept", "gate");
        AVector("kept", At(2), Along(0, weight: 0.5, seed: 3));
        var search = new VectorSearch(_logs.Database, Module, () => true);
        _logs.Events.ObjectsGone += ids => search.Remove("object", ids);
        Assert.Equal(["old", "kept"], search.Query(Ask(Along(0))).Select(hit => hit.OwnerId));

        Assert.Equal(1, _logs.Events.Purge(LogsHarness.Start, keepAtMost: 1000));

        Assert.Equal(["kept"], search.Query(Ask(Along(0))).Select(hit => hit.OwnerId));
        Assert.Equal(1, search.ResidentRows);
    }

    [Fact]
    public void A_vector_stored_after_the_build_is_found_once_refreshed()
    {
        AnObject("a", "gate");
        AVector("a", At(1), Along(1));
        var search = new VectorSearch(_logs.Database, Module, () => true);
        Assert.Equal(["a"], search.Query(Ask(Along(0))).Select(hit => hit.OwnerId));

        AnObject("b", "door");
        AVector("b", At(2), Along(0));
        search.Refresh("object", ["b"]);

        IReadOnlyList<RankedOwner> hits = search.Query(Ask(Along(0)));
        Assert.Equal(["b", "a"], hits.Select(hit => hit.OwnerId));
        Assert.Equal("door", hits[0].CameraId);
    }

    [Fact]
    public void Older_hours_are_read_from_sqlite_and_an_owner_across_the_line_scores_once_by_its_best()
    {
        // Room for about four rows: the build keeps the newest.
        for (int n = 0; n < 8; n++)
        {
            AnObject("o" + n, "gate");
            AVector("o" + n, At(10 * n), Along(5, seed: n));
        }

        // One track whose best crop is old, past the resident line, and whose newer crop is weak.
        AnObject("both", "gate");
        AVector("both", At(1), Along(0));
        AVector("both", At(75), Along(9));
        var search = new VectorSearch(_logs.Database, Module, () => true, residentBytes: 4 * QuantizedVectorIndex.BytesPerRow(Dim, ownerIdLength: 4));

        IReadOnlyList<RankedOwner> hits = search.Query(Ask(Along(0), k: 3));

        Assert.True(search.ResidentRows <= 4);
        Assert.True(search.ColdRowsRead > 0);
        Assert.Equal("both", hits[0].OwnerId);
        Assert.Equal(At(1), hits[0].At);
        Assert.Single(hits, hit => hit.OwnerId == "both");

        // A window after the line reads nothing from SQLite.
        search.Query(Ask(Along(0), from: At(70)));
        Assert.Equal(0, search.ColdRowsRead);
    }

    [Fact]
    public void An_old_row_is_found_in_sqlite_by_its_camera_and_model_version()
    {
        for (int n = 0; n < 6; n++)
        {
            AnObject("o" + n, n % 2 == 0 ? "gate" : "door");
            AVector("o" + n, At(10 * n), Along(0, seed: n), version: n == 0 ? "2" : "1");
        }

        var search = new VectorSearch(_logs.Database, Module, () => true, residentBytes: 2 * QuantizedVectorIndex.BytesPerRow(Dim, ownerIdLength: 2));

        IReadOnlyList<RankedOwner> hits = search.Query(Ask(Along(0), cameras: ["gate"]));

        Assert.Equal(["o2", "o4"], hits.Select(hit => hit.OwnerId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_sweep_that_takes_some_of_an_objects_vectors_keeps_the_rest_and_drops_its_scenes()
    {
        AnObject("a", "gate");
        AVector("a", At(1), Along(0));
        AVector("a", At(5), Along(0, weight: 0.8, seed: 2));
        Scene scene = AScene("gate", At(2), At(3), Along(0, seed: 4));
        var search = new VectorSearch(_logs.Database, Module, () => true);
        Assert.Equal(2, search.Query(Ask(Along(0))).Count);

        // The sweep deleted the older crop and the scene.
        Run($"DELETE FROM embeddings WHERE owner_id = 'a' AND created_ms = {At(1).ToUnixTimeMilliseconds()};");
        new SceneStore(_logs.Database, _logs.Time, Module).DeleteEndedBefore("gate", At(4));
        search.Swept(new SceneSweepResult([scene.Id], ["a"], 1));

        IReadOnlyList<RankedOwner> hits = search.Query(Ask(Along(0)));
        Assert.Equal(["a"], hits.Select(hit => hit.OwnerId));
        Assert.Equal(At(5), hits[0].At);
        Assert.Equal(1, search.ResidentRows);
    }

    [Fact]
    public void An_extended_scene_is_found_in_its_new_span_once_refreshed()
    {
        Scene scene = AScene("gate", At(5), At(10), Along(0));
        var search = new VectorSearch(_logs.Database, Module, () => true);
        Assert.Empty(search.Query(Ask(Along(0), from: At(60), to: At(90))));

        Assert.True(new SceneStore(_logs.Database, _logs.Time, Module).Extend(scene.Id, At(150)));
        search.Refresh("scene", [scene.Id]);

        Assert.Equal([("scene", scene.Id)], search.Query(Ask(Along(0), from: At(60), to: At(90))).Select(hit => (hit.OwnerKind, hit.OwnerId)));
    }

    [Fact]
    public void Another_modules_vectors_are_never_indexed()
    {
        AnObject("a", "gate");
        var vectors = new EmbeddingStore(_logs.Database, _logs.Time);
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", "a", "other", "image", Model, "1", Along(0), At(1))));
        Assert.True(vectors.Add(new Embedding(vectors.NewId(), "object", "a", Module, "face", Model, "1", Along(0), At(1))));
        var search = new VectorSearch(_logs.Database, Module, () => true, residentBytes: 0);

        Assert.Empty(search.Query(Ask(Along(0))));
        Assert.Equal(0, search.ResidentRows);
    }

    [Fact]
    public void A_zero_query_finds_nothing()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("a", "gate", At(1), Along(0)));
        AnObject("a", "gate");
        AVector("a", At(1), Along(0));
        var search = new VectorSearch(_logs.Database, Module, () => true);

        Assert.Empty(index.Query(Ask(new float[Dim])));
        Assert.Empty(search.Query(Ask(new float[Dim])));
    }

    [Fact]
    public void Replacing_an_owners_rows_swaps_them_in_one_step_and_an_owner_with_none_needs_no_removal()
    {
        var index = new QuantizedVectorIndex();
        index.Add(ObjectRow("a", "gate", At(1), Along(0)));
        index.Add(ObjectRow("b", "gate", At(1), Along(3)));

        index.Replace("object", ["a"], [ObjectRow("a", "gate", At(2), Along(1)), ObjectRow("a", "gate", At(3), Along(2))]);
        index.Replace("object", ["new"], [ObjectRow("new", "door", At(4), Along(0))]);

        Assert.Equal(4, index.Rows);
        RankedOwner a = Assert.Single(index.Query(Ask(Along(1), k: 10)), hit => hit.OwnerId == "a");
        Assert.Equal(At(2), a.At);
        Assert.Equal("new", index.Query(Ask(Along(0), k: 1))[0].OwnerId);
    }

    [Fact]
    public void Older_scenes_are_read_by_their_end_so_a_query_of_the_last_hour_reads_no_scene_that_ended_before_it()
    {
        foreach (bool cameras in new[] { false, true })
        {
            string plan = Plan(VectorSearch.OlderScenes(cameras));
            Assert.Contains("SEARCH s USING INDEX smart_search_scenes_by_end (to_ms>?)", plan, StringComparison.Ordinal);
            Assert.True(plan.Contains("SEARCH e USING INDEX embeddings_by_owner (owner_kind=? AND owner_id=? AND kind=?)", StringComparison.Ordinal), plan);
            Assert.DoesNotContain("SCAN s", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("SCAN e", plan, StringComparison.Ordinal);
        }

        // And it answers: a scene of the hour is found past the line, one that ended before the hour is not.
        AScene("gate", At(-600), At(-590), Along(0, seed: 1));
        Scene recent = AScene("gate", At(-50), At(-5), Along(0, seed: 2));
        AnObject("newest", "gate");
        AVector("newest", At(0), Along(5));
        var search = new VectorSearch(_logs.Database, Module, () => true, residentBytes: QuantizedVectorIndex.BytesPerRow(Dim, ownerIdLength: 6));

        IReadOnlyList<RankedOwner> hits = search.Query(Ask(Along(0), from: At(-60), to: At(0)));

        Assert.Contains(hits, hit => hit.OwnerId == recent.Id);
        Assert.Equal(1, search.ColdRowsRead);
    }

    /// <summary>The query plan of a statement, its parameters bound, one step a line.</summary>
    private string Plan(string sql)
    {
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach ((string name, object value) in new (string, object)[]
        {
            ("$module", Module), ("$kind", "image"), ("$from", 1L), ("$to", 2L), ("$before", 3L), ("$model", Model), ("$version", "1"), ("$cameras", "[\"gate\"]"),
        })
        {
            if (sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, value);
            }
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var steps = new List<string>();
        while (reader.Read())
        {
            steps.Add(reader.GetString(3));
        }

        return string.Join('\n', steps);
    }

    [Fact]
    public void The_catalogue_gives_a_models_bands_by_its_embed_model_and_version()
    {
        var catalogue = new ModelCatalogue("""
            { "models": [
              { "name": "siglip2-b16-224-image", "version": "v1", "task": "image_embed", "family": "embed-image", "embedModel": "siglip2-b16-224",
                "scoreBands": { "en": { "good": 0.137, "strong": 0.153 }, "ru": { "good": 0.114, "strong": 0.133 } } },
              { "name": "siglip2-b16-224-text", "version": "v1", "task": "text_embed", "family": "embed-text", "embedModel": "siglip2-b16-224" }
            ] }
            """);

        Assert.Equal(new ScoreBand(0.137, 0.153), catalogue.ScoreBands("siglip2-b16-224", "v1")!.For("red car"));
        Assert.Null(catalogue.ScoreBands("siglip2-b16-224", "v2"));
        Assert.Null(catalogue.ScoreBands("mobileclip2-s0", "v1"));
    }

    [Fact]
    public void The_real_catalogue_gives_siglip2_its_measured_bands_and_a_russian_query_the_russian_band()
    {
        ModelCatalogue catalogue = ModelCatalogue.Builtin();
        string version = catalogue.Find("siglip2-b16-224-image")!.Version;
        ScoreBands bands = catalogue.ScoreBands("siglip2-b16-224", version)!;

        Assert.Equal(new ScoreBand(0.137, 0.153), bands.ByLanguage[QueryLanguage.English]);
        Assert.Equal(new ScoreBand(0.114, 0.133), bands.ByLanguage[QueryLanguage.Russian]);
        Assert.Equal(new ScoreBand(0.114, 0.133), bands.For("человек в красной куртке"));
        Assert.Equal(new ScoreBand(0.137, 0.153), bands.For("a person in a red jacket"));
    }

    [Fact]
    public void The_answer_is_scored_in_float_from_the_stored_vectors()
    {
        const int dim = 768;
        var random = new Random(5);
        float[] query = Unit([.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5))]);
        var exact = new Dictionary<string, double>();
        for (int n = 0; n < 40; n++)
        {
            // Rows all about as close to the query: the int8 scores alone would order them by their rounding.
            float[] noise = [.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5))];
            float[] row = Unit([.. query.Zip(noise, (q, e) => (float)((0.05 * q) + e))]);
            AnObject("o" + n, "gate");
            AVector("o" + n, At(n), row);
            // The stored vector is float16: the float answer is the cosine of what is stored.
            float[] stored = Unit(EmbeddingVectors.Decode(EmbeddingVectors.Encode(row)));
            exact["o" + n] = stored.Zip(query, (a, b) => (double)a * b).Sum();
        }

        var search = new VectorSearch(_logs.Database, Module, () => true);
        IReadOnlyList<RankedOwner> top = search.Query(new VectorQuery(query, Model, "1", null, At(0), At(100), 5));

        Assert.Equal(exact.OrderByDescending(pair => pair.Value).Take(5).Select(pair => pair.Key), top.Select(hit => hit.OwnerId));
        Assert.All(top, hit => Assert.InRange(hit.Score - exact[hit.OwnerId], -1e-5, 1e-5));
    }

    // Wall-clock time: CI's unit stage leaves Category=Measurement out. Task 18 runs it (tools/gate/measure-1g.sh bench) with the spike's
    // V7 figure in BULLSEYE_INDEX_100K_MS (the plan records no figure yet, so none is guessed here).
    [SpikeFigureFact]
    [Trait("Category", "Measurement")]
    public void Query_on_100k_rows_answers_within_the_spike_figure()
    {
        const int dim = 768;
        var random = new Random(11);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        var index = new QuantizedVectorIndex(residentBytes: long.MaxValue);
        float[] vector = new float[dim];
        for (int n = 0; n < 100_000; n++)
        {
            for (int d = 0; d < dim; d++)
            {
                vector[d] = (float)(random.NextDouble() - 0.5);
            }

            index.Add(new VectorRow("object", (n / 6).ToString("D26", System.Globalization.CultureInfo.InvariantCulture), "cam" + (n % 8), Model, "1", At(n / 100), At(n / 100), At(n / 100), Unit(vector)));
        }

        long perRow = (GC.GetTotalMemory(forceFullCollection: true) - before) / 100_000;
        GC.KeepAlive(index);
        float[] query = Unit([.. Enumerable.Range(0, dim).Select(_ => (float)(random.NextDouble() - 0.5))]);
        string[] cameras = ["cam0", "cam1", "cam2", "cam3"];
        var times = new List<double>();
        for (int run = 0; run < 30; run++)
        {
            long started = Stopwatch.GetTimestamp();
            index.Query(new VectorQuery(query, Model, "1", cameras, At(0), At(1000), 100));
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        times.Sort();
        double p95 = times[(int)(times.Count * 0.95)];
        string? figure = Environment.GetEnvironmentVariable("BULLSEYE_INDEX_100K_MS");
        BenchOutput.Record("index_100k", ("rows", 100_000), ("p50_ms", times[times.Count / 2]), ("p95_ms", p95), ("bytes_a_row", perRow), ("counted_a_row", QuantizedVectorIndex.BytesPerRow(dim)));
        if (figure is null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BULLSEYE_BENCH_OUT")))
        {
            // tools/gate/measure-1g.sh bench: the figures are recorded, and there is no figure to check them against yet.
            return;
        }

        Assert.True(figure is not null, $"p50 {times[times.Count / 2]:F1} ms, p95 {p95:F1} ms, {perRow} bytes a row (counted {QuantizedVectorIndex.BytesPerRow(dim)}); set BULLSEYE_INDEX_100K_MS to the spike's figure to check it.");
        Assert.True(p95 <= double.Parse(figure, System.Globalization.CultureInfo.InvariantCulture), $"p95 {p95:F1} ms is over the spike's {figure} ms.");
    }

    private void Run(string sql)
    {
        using SqliteConnection connection = _logs.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>
/// The 100k timing is opt-in: it runs when BULLSEYE_INDEX_100K_MS holds the spike's figure, or under the bench (BULLSEYE_BENCH_OUT), and is
/// skipped otherwise, since a wall-clock figure from one machine says nothing on another.
/// </summary>
internal sealed class SpikeFigureFactAttribute : FactAttribute
{
    public SpikeFigureFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BULLSEYE_INDEX_100K_MS"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BULLSEYE_BENCH_OUT")))
        {
            Skip = "Wall-clock timing: set BULLSEYE_INDEX_100K_MS to the spike's figure to check it.";
        }
    }
}
