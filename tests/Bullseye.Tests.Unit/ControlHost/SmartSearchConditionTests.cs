using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Control;
using Microsoft.Data.Sqlite;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 9: the <c>attribute</c> and <c>describes</c> filter conditions (D14) over what the appearance ingest really writes: a person track,
/// a job's answer, its appearance event, its rows and vectors, on a real log database. Each check runs both forms: the in-memory one as the
/// box reads an arriving event (<see cref="FilterEvents.Read"/>, with the object store and the box's sentence lookups) and the query one.
/// </summary>
public sealed class SmartSearchConditionTests : IDisposable
{
    private const string Camera = "gate";
    private const string Module = "smart_search";
    private const string Model = "siglip2-b16-224", Version = "1";
    private const string Sentence = "a person in a red jacket";

    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    /// <summary>The model's bands in this test (English): a cosine of 0.2 reads good, 0.5 strong.</summary>
    private static readonly ScoreBands Bands = ScoreBands.Parse(JsonNode.Parse("""{ "en": { "good": 0.2, "strong": 0.5 } }"""))!;

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.SmartSearchConditionTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly Tier2JobStore _jobs;
    private readonly AnalysisResultsIngest _ingest;
    private readonly AppearanceIngest _appearance;
    private readonly Tier2Enqueuer _enqueuer;
    private readonly TextVectorCache _texts;
    private readonly FilterVectors _vectors;
    private int _track;

    public SmartSearchConditionTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { SmartSearch = true, SmartSearchMinConfidence = 0.5 }).IsSaved);
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        var enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _enqueuer = new Tier2Enqueuer(registry.All, _jobs, enrichments, _objects, _settings, _harness.Time, _harness.Loggers);
        _appearance = new AppearanceIngest(registry.Find(Module)!, enrichments, _objects, _harness.Open, _settings, _harness.Time, _harness.Loggers);
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, new BestFrameStore(_harness.Directory.Path, _harness.Loggers), new FakeAiHost(),
            "0123456789abcdef", _harness.Time, _harness.Loggers, settings: _settings)
        {
            Tracks = new TrackListeners([_enqueuer, _appearance]),
        };
        _texts = new TextVectorCache(_harness.Database, _harness.Time);
        _vectors = new FilterVectors(Module, _texts, new VectorSearch(_harness.Database, Module, () => true),
            (model, version) => model == Model && version == Version ? Bands : null);
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    /// <summary>A confirmed track of <paramref name="label"/> (its detection event and object), its one smart search job, and the object's id.</summary>
    private (Tier2QueuedJob Job, string ObjectId, string DetectionId) Confirmed(string label = DetectorLabels.Person)
    {
        _track++;
        TrackChange change = AnalysisResultsIngestTests.Track("confirmed", trackId: $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:{_track}", label: label, start: B,
            jpeg: [0xFF, 0xD8, 1]);
        _ingest.Apply(new AnalysisResult { Track = change });
        _enqueuer.ProcessPending();
        _appearance.ProcessPending();
        Tier2QueuedJob job = _jobs.Claim(Assert.Single(_jobs.Ready(), ready => ready.Module == Module).Id)!;
        ObjectRow row = _objects.Find(job.ObjectId!)!;
        return (job, row.Id, row.EventId!);
    }

    private void Answer(Tier2QueuedJob job, Dictionary<string, Dictionary<string, double>> attributes, params float[][] crops)
    {
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1 };
        for (int n = 0; n < Math.Max(1, crops.Length); n++)
        {
            reply.Enrichments.Add(new WireEnrichment
            {
                Kind = "appearance",
                Model = Model,
                ModelVersion = Version,
                ValueJson = JsonSerializer.Serialize(new { attributes }),
                Confidence = 0.9,
                AtUnixMs = B.AddSeconds(n + 1).ToUnixTimeMilliseconds(),
                Vector = { crops.Length > 0 ? crops[n] : Axis(7) },
                VectorModel = Model,
                VectorModelVersion = Version,
            });
        }

        _appearance.Accept(job, reply);
    }

    private static Dictionary<string, Dictionary<string, double>> Top(string colour, double p) => new() { ["upper_color"] = new() { [colour] = p } };

    private static float[] Axis(int axis)
    {
        float[] vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    /// <summary>A unit vector at this cosine to <see cref="Axis"/>(0).</summary>
    private static float[] At(double cosine)
    {
        float[] vector = new float[8];
        vector[0] = (float)cosine;
        vector[1] = (float)Math.Sqrt(1 - (cosine * cosine));
        return vector;
    }

    /// <summary>The object's own event: what its description is told on.</summary>
    private string AppearanceOf(string objectId) => _objects.Find(objectId)!.EventId!;

    private void Entered(string objectId, params string[] zones) => _harness.Database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE objects SET zones_entered = $zones WHERE id = $id;";
        command.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(zones));
        command.Parameters.AddWithValue("$id", objectId);
        return command.ExecuteNonQuery();
    });

    /// <summary>The events that pass, by the in-memory form as the box reads each arriving event.</summary>
    private string[] InMemory(FilterConditions conditions) =>
        [.. _harness.Events.List(new EventQuery(null, null, null, null, null, null, 500))
            .Where(e => FilterEvents.Read(e, _objects, null, _settings, _vectors) is var (read, context) && conditions.Passes(read, context))
            .Select(e => e.Id).Order(StringComparer.Ordinal)];

    /// <summary>The events that pass, by the query form.</summary>
    private string[] ByQuery(FilterConditions conditions)
    {
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSqlWriter();
        command.CommandText = $"SELECT e.id FROM events e WHERE {conditions.Sql(sql, _vectors.Over(new FilterContext([], TimeZoneInfo.Utc)))} ORDER BY e.id;";
        FilterSqlFunctions.Bind(command, sql);
        var ids = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return [.. ids.Order(StringComparer.Ordinal)];
    }

    private string[] Both(FilterConditions conditions)
    {
        string[] inMemory = InMemory(conditions);
        Assert.Equal(inMemory, ByQuery(conditions));
        return inMemory;
    }

    private static FilterConditions Of(params FilterCondition[] all) => new(all);

    [Fact]
    public void Label_zone_and_attribute_conditions_apply_to_one_event_in_both_forms()
    {
        (Tier2QueuedJob red, string person, string detection) = Confirmed();
        Answer(red, Top("red", 0.8));
        Entered(person, "z-gate");
        (Tier2QueuedJob outside, string other, _) = Confirmed();
        Answer(outside, Top("red", 0.8));
        Entered(other, "z-yard");

        // Person AND red top AND zone Gate: the detection of the person in the Gate, and nothing of the one in the yard.
        Assert.Equal([detection], Both(Of(new LabelCondition(Pick.Only(DetectorLabels.Person), null), new AttributeCondition("upper_color", ["red"]),
            new ZoneCondition(Pick.Only(ZonePick.ById("z-gate"))))));
        // A person's description never makes a car.
        Assert.Empty(Both(Of(new LabelCondition(Pick.Only("vehicle"), null), new AttributeCondition("upper_color", ["red"]))));
        // The same event without the description's condition.
        Assert.Equal([detection], Both(Of(new LabelCondition(Pick.Only(DetectorLabels.Person), null), new ZoneCondition(Pick.Only(ZonePick.ById("z-gate"))))));
    }

    [Fact]
    public void An_object_described_before_events_were_enriched_is_found_by_its_stored_rows_in_both_forms()
    {
        (Tier2QueuedJob job, string person, string detection) = Confirmed();
        Answer(job, new() { ["upper_color"] = new() { ["red"] = 0.8, ["blue"] = 0.6 }, ["lower_color"] = new() { ["black"] = 0.4 } });
        _harness.Open.Enrich(detection, EnrichedEvents.Key, null);
        Assert.DoesNotContain(_harness.Events.List(new EventQuery(null, null, null, null, null, null, 500)), e => e.Data.ContainsKey(EnrichedEvents.Key));
        var stored = new EnrichmentStore(_harness.Database, _harness.Time);
        FilterVectors withRows = new(Module, _texts, new VectorSearch(_harness.Database, Module, () => true), (_, _) => Bands)
        {
            StoredAttributes = id => AppearanceAttributes.Stored(stored.ForObject(id, Module)),
            AttributeLeast = _ => 0.5,
        };
        FilterContext context = withRows.Over(new FilterContext([], TimeZoneInfo.Utc, [new FilterCamera(Camera, true, [])]));
        string[] Found(FilterConditions conditions)
        {
            string[] inMemory = [.. _harness.Events.List(new EventQuery(null, null, null, null, null, null, 500))
                .Where(e => conditions.Passes(FilterEvents.Read(e, _objects, null, _settings).Event, context)).Select(e => e.Id)];
            using SqliteConnection connection = _harness.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            var sql = new FilterSqlWriter();
            command.CommandText = $"SELECT e.id FROM events e WHERE {conditions.Sql(sql, context)};";
            FilterSqlFunctions.Bind(command, sql);
            var byQuery = new List<string>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                byQuery.Add(reader.GetString(0));
            }

            Assert.Equal(inMemory, byQuery);
            return inMemory;
        }

        // Its surest top at the bar is found; a less sure one, and one under the bar, are not.
        Assert.Equal([detection], Found(Of(new AttributeCondition("upper_color", ["red"]))));
        Assert.Empty(Found(Of(new AttributeCondition("upper_color", ["blue"]))));
        Assert.Empty(Found(Of(new AttributeCondition("lower_color", ["black"]))));
        Assert.Empty(Found(Of(new AttributeCondition("upper_color", ["red"], 0.9))));

        // The rows are read by their keys, never by a scan of the objects or the enrichments.
        using (SqliteConnection connection = _harness.Database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            var sql = new FilterSqlWriter();
            command.CommandText = $"EXPLAIN QUERY PLAN SELECT e.id FROM events e WHERE {Of(new AttributeCondition("upper_color", ["red"])).Sql(sql, context)};";
            FilterSqlFunctions.Bind(command, sql);
            using SqliteDataReader plan = command.ExecuteReader();
            while (plan.Read())
            {
                Assert.False(plan.GetString(3).StartsWith("SCAN fo", StringComparison.Ordinal), plan.GetString(3));
            }
        }

        // What can alert never reads the rows: it waits for the enrichment.
        Assert.False(Of(new AttributeCondition("upper_color", ["red"])).Passes(FilterEvents.Read(_harness.Events.Find(detection)!, _objects, null, _settings).Event, context with { Alerting = true }));
    }

    [Fact]
    public void A_retired_appearance_event_passes_no_filter_in_either_form()
    {
        (_, string person, string detection) = Confirmed();
        var old = new BoxEvent("000000000001aaaa", AnalysisSources.ServerAnalytics, "appearance", Camera, EventSeverity.Info, B, B.AddSeconds(5), "Smart search: seen",
            new Dictionary<string, string> { [FilterEvent.ObjectKey] = person });
        _harness.Events.Insert(old);
        var filter = new Filter("f", "All", null, FilterVisibility.Public, null, Of(new CameraCondition(Pick.Only(Camera))), 1, null, B, B);

        Assert.False(filter.Passes(new FilterEvent(old.Id, Camera, old.Source, old.Kind, old.StartUtc, [], old.Data), FilterReader.Admin, new FilterContext([], TimeZoneInfo.Utc)));
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSqlWriter();
        command.CommandText = $"SELECT e.id FROM events e WHERE {filter.Sql(sql, FilterReader.Admin, new FilterContext([], TimeZoneInfo.Utc))};";
        FilterSqlFunctions.Bind(command, sql);
        Assert.Equal(detection, command.ExecuteScalar());
    }

    [Fact]
    public void A_plate_read_binds_to_its_vehicle_in_both_forms()
    {
        (_, string vehicle, string detection) = Confirmed("vehicle");
        Entered(vehicle, "z-drive");
        string readId = "n-1";
        var read = new BoxEvent("plate-read-1", AnalysisSources.ServerAnalytics, "plate", Camera, EventSeverity.Info, B.AddSeconds(3), null, "Licence plates: read",
            new Dictionary<string, string>
            {
                [EnrichmentIngest.TextData] = "QX7KZ93",
                [EnrichmentIngest.EnrichmentData] = readId,
                [EnrichmentIngest.ObjectData] = vehicle,
            });
        _harness.Events.Insert(read);
        _harness.Database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                VALUES ($id, $object, 'plates', 'text', 'recorded', 'ocr', 'v1', '{}', 0.95, $key, 0, 0);
                """;
            command.Parameters.AddWithValue("$id", readId);
            command.Parameters.AddWithValue("$object", vehicle);
            command.Parameters.AddWithValue("$key", EnrichmentText.Fold("QX7KZ93"));
            return command.ExecuteNonQuery();
        });

        // A vehicle in the Dune zone AND this plate: its read.
        Assert.Equal([read.Id], Both(Of(new LabelCondition(Pick.Only("vehicle"), null), new ZoneCondition(Pick.Only(ZonePick.ById("z-drive"))),
            new TextMatchCondition("QX7KZ93"))));
        Assert.Empty(Both(Of(new ZoneCondition(Pick.Only(ZonePick.ById("z-gate"))), new TextMatchCondition("QX7KZ93"))));
        Assert.Equal([detection], Both(Of(new LabelCondition(Pick.Only("vehicle"), null))));
    }

    [Fact]
    public void A_condition_can_only_raise_min_confidence()
    {
        // The camera's bar is 0.5: red at 0.8 is named; orange at 0.4 is kept as a row but never named by the event.
        (Tier2QueuedJob job, string person, _) = Confirmed();
        Answer(job, new() { ["upper_color"] = new() { ["red"] = 0.8 }, ["lower_color"] = new() { ["orange"] = 0.4 } });

        Assert.Equal([AppearanceOf(person)], Both(Of(new AttributeCondition("upper_color", ["red"], 0.7))));
        Assert.Empty(Both(Of(new AttributeCondition("upper_color", ["red"], 0.9))));
        // A least below the camera's bar never lowers it.
        Assert.Empty(Both(Of(new AttributeCondition("lower_color", ["orange"], 0.1))));
        Assert.Empty(Both(Of(new AttributeCondition("lower_color", ["orange"]))));
    }

    [Fact]
    public void Describes_passes_by_the_best_crop_at_the_band_of_its_strength_in_both_forms()
    {
        _texts.Put(Sentence, Model, Version, Axis(0));
        (Tier2QueuedJob strong, string close, _) = Confirmed();
        Answer(strong, Top("red", 0.8), At(0.9), Axis(3));
        // Its best crop is good (0.3); the mean of its crops (0.15) would read nothing.
        (Tier2QueuedJob good, string near, _) = Confirmed();
        Answer(good, Top("blue", 0.8), At(0.3), Axis(2));
        (Tier2QueuedJob none, _, _) = Confirmed();
        Answer(none, Top("red", 0.8), Axis(4));

        Assert.Equal(new[] { AppearanceOf(close), AppearanceOf(near) }.Order(StringComparer.Ordinal), Both(Of(new DescribesCondition(Sentence, StrengthWords.Good))));
        Assert.Equal([AppearanceOf(close)], Both(Of(new DescribesCondition(Sentence, StrengthWords.Strong))));
        Assert.Equal([AppearanceOf(close)], Both(Of(new DescribesCondition(Sentence, StrengthWords.Good), new AttributeCondition("upper_color", ["red"]))));
    }

    [Fact]
    public void A_track_with_crops_but_no_attribute_at_the_bar_still_matches_describes()
    {
        _texts.Put(Sentence, Model, Version, Axis(0));
        (Tier2QueuedJob job, string person, _) = Confirmed();
        Answer(job, Top("red", 0.3), At(0.9));

        Assert.Equal([AppearanceOf(person)], Both(Of(new DescribesCondition(Sentence, StrengthWords.Strong), new LabelCondition(Pick.Only(DetectorLabels.Person), null))));
        Assert.Empty(Both(Of(new AttributeCondition("upper_color", ["red"]))));
    }

    [Fact]
    public void Or_groups_read_the_one_event()
    {
        (Tier2QueuedJob red, string inGate, _) = Confirmed();
        Answer(red, new() { ["upper_color"] = new() { ["red"] = 0.8 }, ["lower_color"] = new() { ["blue"] = 0.7 } });
        Entered(inGate, "z-gate");
        (Tier2QueuedJob blue, string atDoor, _) = Confirmed();
        Answer(blue, new() { ["lower_color"] = new() { ["blue"] = 0.7 } });
        Entered(atDoor, "z-door");
        (Tier2QueuedJob green, string inYard, _) = Confirmed();
        Answer(green, Top("red", 0.9));
        Entered(inYard, "z-yard");
        var person = new LabelCondition(Pick.Only(DetectorLabels.Person), null);

        // person AND (red top OR blue bottom)
        Assert.Equal(new[] { AppearanceOf(inGate), AppearanceOf(atDoor), AppearanceOf(inYard) }.Order(StringComparer.Ordinal), Both(Of(person,
            new AnyOfCondition([[new AttributeCondition("upper_color", ["red"])], [new AttributeCondition("lower_color", ["blue"])]]))));
        // person AND red top AND (zone Gate OR zone Door)
        Assert.Equal([AppearanceOf(inGate)], Both(Of(person, new AttributeCondition("upper_color", ["red"]),
            new AnyOfCondition([[new ZoneCondition(Pick.Only(ZonePick.ById("z-gate")))], [new ZoneCondition(Pick.Only(ZonePick.ById("z-door")))]]))));
        // (person at the Door) OR (red top): the person at the Door passes by the first group, the one in red by the second, each as its one event.
        string[] passed = Both(Of(new AnyOfCondition([[person, new ZoneCondition(Pick.Only(ZonePick.ById("z-door")))], [new AttributeCondition("upper_color", ["red"])]])));
        Assert.Equal(new[] { AppearanceOf(inGate), AppearanceOf(atDoor), AppearanceOf(inYard) }.Order(StringComparer.Ordinal), passed);
    }

    [Fact]
    public void Describes_without_a_cached_vector_fails_both_forms_and_is_a_problem()
    {
        (Tier2QueuedJob job, _, _) = Confirmed();
        Answer(job, Top("red", 0.8), Axis(0));
        var never = new DescribesCondition("a sentence the worker never read", StrengthWords.Good);

        Assert.Empty(Both(Of(never)));
        Assert.Empty(Both(Of(never, new AttributeCondition("upper_color", ["red"]))));
        RuleProblemOf(Of(never), "conditions[0].text");

        // Read by another model or version only: its vector is never compared with these.
        _texts.Put(never.Text, Model, "2", Axis(0));
        Assert.Empty(Both(Of(never)));
        Assert.Empty(FilterConditions.Check(Of(never), _vectors.IsRead));
    }

    private void RuleProblemOf(FilterConditions conditions, string path) =>
        Assert.Contains(FilterConditions.Check(conditions, _vectors.IsRead), problem => problem.Path == path && problem.Message.Contains("not been read", StringComparison.Ordinal));

    [Fact]
    public void Explain_gives_the_attribute_value_and_its_score()
    {
        (Tier2QueuedJob job, string person, _) = Confirmed();
        Answer(job, new() { ["upper_color"] = new() { ["red"] = 0.85 }, ["lower_color"] = new() { ["blue"] = 0.6 } });
        (FilterEvent read, FilterContext context) = FilterEvents.Read(_harness.Events.Find(AppearanceOf(person))!, _objects, null, _settings, _vectors);

        IReadOnlyList<ConditionExplained> lines = FilterExplain.Check(
            Of(new AttributeCondition("upper_color", ["red"]), new AttributeCondition("lower_color", ["black"]), new LabelCondition(Pick.Only(DetectorLabels.Person), null)),
            read, context);

        Assert.Equal((ConditionCheck.Matched, "red", 0.85, StrengthWords.Strong), (lines[0].State, lines[0].Value, Math.Round(lines[0].Score!.Value, 3), lines[0].Word));
        Assert.Equal((ConditionCheck.NotMatched, "blue", 0.6, StrengthWords.Good), (lines[1].State, lines[1].Value, Math.Round(lines[1].Score!.Value, 3), lines[1].Word));
        // The event's own person: the label is matched, with the person's score.
        Assert.Equal(ConditionCheck.Matched, lines[2].State);
        Assert.NotNull(lines[2].Score);
    }

    [Fact]
    public void Explain_gives_the_describes_score_and_word()
    {
        _texts.Put(Sentence, Model, Version, Axis(0));
        (Tier2QueuedJob job, string person, _) = Confirmed();
        Answer(job, Top("red", 0.8), At(0.3), Axis(5));
        (FilterEvent read, FilterContext context) = FilterEvents.Read(_harness.Events.Find(AppearanceOf(person))!, _objects, null, _settings, _vectors);

        IReadOnlyList<ConditionExplained> lines = FilterExplain.Check(
            Of(new DescribesCondition(Sentence, StrengthWords.Good), new DescribesCondition(Sentence, StrengthWords.Strong)), read, context);

        Assert.Equal((ConditionCheck.Matched, 0.3, StrengthWords.Good), (lines[0].State, Math.Round(lines[0].Score!.Value, 2), lines[0].Word));
        Assert.Equal((ConditionCheck.NotMatched, 0.3, StrengthWords.Good), (lines[1].State, Math.Round(lines[1].Score!.Value, 2), lines[1].Word));
    }

    [Fact]
    public void A_bound_object_is_found_by_its_keys_never_by_a_scan_of_the_objects()
    {
        var sql = new FilterSqlWriter();
        FilterConditions bound = Of(new LabelCondition(Pick.Only(DetectorLabels.Person), null), new AttributeCondition("upper_color", ["red"]));
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN SELECT e.id FROM events e WHERE {bound.Sql(sql, new FilterContext([], TimeZoneInfo.Utc))};";
        FilterSqlFunctions.Bind(command, sql);
        var plan = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            plan.Add(reader.GetString(3));
        }

        Assert.DoesNotContain(plan, step => step.StartsWith("SCAN fo", StringComparison.Ordinal));
    }

    [Fact]
    public void The_sql_cosine_is_the_vector_searchs_own_number()
    {
        float[] q = [0.3f, 0.1f, -0.2f, 0.9f];
        float[] row = [0.25f, -0.4f, 0.1f, 0.7f];
        byte[] stored = EmbeddingVectors.Encode(row);
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {FilterSqlWriter.CosineFunction}($row, $q), {FilterSqlWriter.CosineFunction}($row, $short), {FilterSqlWriter.CosineFunction}(NULL, $q);";
        command.Parameters.AddWithValue("$row", stored);
        command.Parameters.AddWithValue("$q", EmbeddingVectors.Encode(q));
        command.Parameters.AddWithValue("$short", EmbeddingVectors.Encode([1f, 0f]));
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());

        Assert.Equal(VectorSearch.CosineOfStored(stored, EmbeddingVectors.Encode(q)), reader.GetDouble(0));
        Assert.True(reader.IsDBNull(1));
        Assert.True(reader.IsDBNull(2));
    }
}
