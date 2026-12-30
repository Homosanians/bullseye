using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Control;
using Google.Protobuf;
using StoredEnrichment = Bullseye.Control.Host.Store.Enrichment;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A person or vehicle track's smart search jobs are queued as the results ingest stores it, and a done job's answer (a fake
/// family's: one enrichment per crop with its vector and its attribute probabilities) becomes one vector per crop, attribute rows at each
/// value's best crop, the direction at the track's end, and one appearance event per track, on a real log database, event store and settings.
/// </summary>
public sealed class AppearanceIngestTests : IDisposable
{
    private const string Camera = "gate";
    private const string Module = "smart_search";

    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.AppearanceIngestTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly Tier2JobStore _jobs;
    private readonly AnalysisResultsIngest _ingest;
    private readonly AppearanceIngest _appearance;
    private readonly Tier2Enqueuer _enqueuer;
    private bool _rulesOn;

    public AppearanceIngestTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        new CameraStore(_control, new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential), _harness.Time).Add(
            new CameraRecord(Camera, "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _harness.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
        Assert.True(_settings.SaveGlobal(new SettingsLayer { SmartSearch = true, SmartSearchMinConfidence = 0.5 }).IsSaved);
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _embeddings = new EmbeddingStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _enqueuer = new Tier2Enqueuer(registry.All, _jobs, _enrichments, _objects, _settings, _harness.Time, _harness.Loggers)
        {
            RulesOn = (_, module) => _rulesOn && module == Module,
        };
        _appearance = new AppearanceIngest(registry.Find(Module)!, _enrichments, _objects, _harness.Open, _settings,
            _harness.Time, _harness.Loggers);
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, new BestFrameStore(_harness.Directory.Path, _harness.Loggers), new FakeAiHost(),
            "0123456789abcdef", _harness.Time, _harness.Loggers, settings: _settings)
        {
            Tracks = new TrackListeners([_enqueuer, _appearance]),
        };
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    /// <summary>A change through the ingest, then the listeners' loops: both work off the ingest's lock.</summary>
    private void Apply(TrackChange change)
    {
        _ingest.Apply(new AnalysisResult { Track = change });
        _enqueuer.ProcessPending();
        _appearance.ProcessPending();
    }

    private static TrackChange Person(string phase, bool weak = false, DateTimeOffset? end = null, byte[]? box = null, string label = DetectorLabels.Person)
    {
        TrackChange change = AnalysisResultsIngestTests.Track(phase, trackId: $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:1", label: label, start: B, end: end,
            box: box, jpeg: [0xFF, 0xD8, 1]);
        change.Weak = weak;
        return change;
    }

    private Tier2QueuedJob[] Jobs()
    {
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            jobs.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        return [.. jobs];
    }

    private Tier2QueuedJob ConfirmedPerson()
    {
        Apply(Person("confirmed"));
        return Assert.Single(Jobs(), job => job.Module == Module);
    }

    /// <summary>One crop of a job's answer: its moment (seconds after the track's start), its vector and its attributes' probabilities.</summary>
    private static WireEnrichment Crop(double second, float[] vector, Dictionary<string, Dictionary<string, double>> attributes, double confidence = 0.9,
        string model = "siglip2-b16-224", string version = "1") => new()
        {
            Kind = "appearance",
            Model = model,
            ModelVersion = version,
            ValueJson = JsonSerializer.Serialize(new { attributes }),
            Confidence = confidence,
            AtUnixMs = B.AddSeconds(second).ToUnixTimeMilliseconds(),
            Vector = { vector },
            VectorModel = model,
            VectorModelVersion = version,
        };

    private static Dictionary<string, Dictionary<string, double>> Top(string colour, double p) => new() { ["upper_color"] = new() { [colour] = p } };

    private static Tier2Reply Reply(Tier2QueuedJob job, params WireEnrichment[] crops)
    {
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1 };
        reply.Enrichments.Add(crops);
        return reply;
    }

    private static float[] Unit(int axis)
    {
        float[] vector = new float[8];
        vector[axis] = 1;
        return vector;
    }

    /// <summary>The events the module has added to: only ever the tracks' own.</summary>
    private BoxEvent[] AppearanceEvents() =>
        [.. _harness.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)).Where(e => e.Data.ContainsKey(EnrichedEvents.Key))];

    private static Dictionary<string, string> Attributes(BoxEvent e) => EnrichedEvents.Attributes(e);

    [Fact]
    public void The_module_makes_no_event_of_its_own_and_leaves_the_detections_own_facts_alone()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        BoxEvent before = _harness.Events.Find(_objects.Find(job.ObjectId!)!.EventId!)!;

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        BoxEvent only = Assert.Single(_harness.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)));
        Assert.Equal(before.Id, only.Id);
        Assert.Equal((before.Source, before.Kind, before.StartUtc, before.EndUtc, before.Message), (only.Source, only.Kind, only.StartUtc, only.EndUtc, only.Message));
        Assert.All(before.Data, fact => Assert.Equal(fact.Value, only.Data[fact.Key]));
        Assert.Equal(1, EnrichedEvents.Vectors(only));
    }

    [Fact]
    public void A_reindex_marks_what_it_writes_quiet_and_a_live_answer_does_not()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));
        Assert.False(EventEnrichment.IsQuiet(Assert.Single(AppearanceEvents()).Data));

        Tier2QueuedJob reindex = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Reindex, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(reindex, Reply(reindex, Crop(2, Unit(3), Top("green", 0.7), version: "2")));

        Assert.True(EventEnrichment.IsQuiet(Assert.Single(AppearanceEvents()).Data));
    }

    [Fact]
    public void A_catch_up_answer_replaces_like_a_reindex_and_tells_no_one()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        Tier2QueuedJob catchUp = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Catchup, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(catchUp, Reply(catchUp, Crop(2, Unit(3), Top("green", 0.7), version: "2")));

        Assert.True(EventEnrichment.IsQuiet(Assert.Single(AppearanceEvents()).Data));
    }

    [Theory]
    [InlineData(Tier2Classes.Reindex)]
    [InlineData(Tier2Classes.Catchup)]
    public void What_old_footage_adds_to_an_event_is_no_live_change_of_the_journal(string klass)
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));
        string id = Assert.Single(AppearanceEvents()).Id;
        long live = Assert.Single(_harness.Events.ChangedAfter(0, 100, live: true).Items, item => item.Event.Id == id).Change;
        Assert.Equal(live, _harness.Events.Changes().Last);

        Tier2QueuedJob again = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, klass, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(again, Reply(again, Crop(2, Unit(3), Top("green", 0.7), version: "2")));
        Assert.Empty(_harness.Events.ChangedAfter(live, 100, live: true).Items);
        long revised = Assert.Single(_harness.Events.ChangedAfter(live, 100, live: false).Items).Change;

        // Nor is what a mask drawn later takes away.
        Assert.True(_appearance.Clear(job.ObjectId!));
        Assert.Empty(_harness.Events.ChangedAfter(live, 100, live: true).Items);
        Assert.Equal(id, Assert.Single(_harness.Events.ChangedAfter(revised, 100, live: false).Items).Event.Id);
    }

    [Fact]
    public void A_live_answer_that_comes_while_a_mask_drawn_later_clears_the_object_still_tells()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));
        Tier2QueuedJob live = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Detection, B, B.AddSeconds(5)).Id)!;
        bool clearing = false;

        // The index is told between the rows' deletion and the event's change: the answer is stored just there.
        var index = new VectorSearch(_harness.Database, Module, () =>
        {
            if (clearing)
            {
                clearing = false;
                _appearance.Accept(live, Reply(live, Crop(2, Unit(3), Top("green", 0.7))));
            }

            return true;
        });
        Assert.Single(index.Query(Ask(0)));
        using AppearanceIngest appearance = WithIndex(index);
        clearing = true;

        Assert.True(appearance.Clear(job.ObjectId!));

        Assert.False(clearing);
        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.Equal("green", Attributes(e)["upper_color"]);
        Assert.False(EventEnrichment.IsQuiet(e.Data));
    }

    [Fact]
    public void The_detectors_later_changes_keep_what_the_module_added()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        Apply(Person("updated"));
        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.NotNull(e.EndUtc);
        Assert.Equal("red", Attributes(e)["upper_color"]);
    }

    private StoredEnrichment[] AttributeRows(string objectId) =>
        [.. _enrichments.ForObject(objectId, Module).Where(row => row.Kind == AppearanceIngest.AttributeKind)];

    [Fact]
    public void A_person_track_gets_one_vector_per_crop_and_its_attribute_rows()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        // The clock is half an hour past the crops: a vector is dated by its crop, never by when it was stored.
        _harness.Time.Advance(TimeSpan.FromHours(3));

        _appearance.Accept(job, Reply(job,
            Crop(1, Unit(0), Top("red", 0.8)),
            Crop(2, Unit(1), new() { ["upper_color"] = new() { ["red"] = 0.7, ["blue"] = 0.1 }, ["lower_color"] = new() { ["black"] = 0.6 } }),
            Crop(3, Unit(2), Top("red", 0.75))));

        Embedding[] vectors = [.. _embeddings.ForOwner("object", job.ObjectId!, "image")];
        Assert.Equal(3, vectors.Length);
        Assert.Equal([B.AddSeconds(1), B.AddSeconds(2), B.AddSeconds(3)], vectors.Select(v => v.Created));
        Assert.All(vectors, v => Assert.Equal(Module, v.Module));
        Assert.Equal([1f, 0, 0, 0, 0, 0, 0, 0], vectors[0].Vector.Select(x => MathF.Round(x, 2)));

        // One row per value at or above the floor (0.2): blue at 0.1 is not kept.
        Assert.Equal(["lower_color:black", "upper_color:red"], AttributeRows(job.ObjectId!).Select(row => row.SearchKey).Order());
    }

    private AppearanceIngest WithIndex(VectorSearch index) =>
        new(ModuleRegistry.Builtin().Find(Module)!, _enrichments, _objects, _harness.Open, _settings, _harness.Time, _harness.Loggers)
        {
            Index = index,
        };

    private static VectorQuery Ask(int axis) =>
        new(Unit(axis), "siglip2-b16-224", "1", null, B.AddHours(-1), B.AddHours(1), 10);

    [Fact]
    public void A_stored_answers_vectors_are_read_into_the_index()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        var index = new VectorSearch(_harness.Database, Module, () => true);
        Assert.Empty(index.Query(Ask(1)));
        using AppearanceIngest appearance = WithIndex(index);

        appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("blue", 0.6)), Crop(2, Unit(1), Top("red", 0.83))));

        RankedOwner hit = Assert.Single(index.Query(Ask(1)));
        Assert.Equal(job.ObjectId, hit.OwnerId);
        Assert.Equal(B.AddSeconds(2), hit.At);
        Assert.Equal(2, index.ResidentRows);
    }

    [Fact]
    public void An_index_that_cannot_read_the_vectors_again_never_fails_the_stored_answer()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        bool broken = false;
        var index = new VectorSearch(_harness.Database, Module, () => broken ? throw new InvalidOperationException("settings unreadable") : true);
        Assert.Empty(index.Query(Ask(0)));
        using AppearanceIngest appearance = WithIndex(index);
        broken = true;

        appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.83))));

        Assert.Single(_enrichments.ByKey(AppearanceIngest.AttributeKind, "upper_color:red", 10));
        Assert.Single(AppearanceEvents());
        Assert.Contains("vector index could not read", _harness.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_red_top_seen_on_one_crop_of_three_is_found_at_that_crops_score()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("blue", 0.6)), Crop(2, Unit(1), Top("red", 0.83)), Crop(3, Unit(2), Top("blue", 0.62))));

        StoredEnrichment red = Assert.Single(_enrichments.ByKey(AppearanceIngest.AttributeKind, "upper_color:red", 10));
        Assert.Equal(job.ObjectId, red.ObjectId);
        Assert.Equal(0.83, red.Confidence!.Value, 3);
        Assert.Equal(B.AddSeconds(2), red.At);
        StoredEnrichment blue = Assert.Single(_enrichments.ByKey(AppearanceIngest.AttributeKind, "upper_color:blue", 10));
        Assert.Equal(0.62, blue.Confidence!.Value, 3);
    }

    [Fact]
    public void Each_attribute_row_carries_module_model_and_version()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8), model: "zs-attr", version: "7")));

        StoredEnrichment row = Assert.Single(AttributeRows(job.ObjectId!));
        Assert.Equal((Module, "zs-attr", "7", Tier2Tracks.Source), (row.Module, row.Model, row.ModelVersion, row.Source));
        Embedding vector = Assert.Single(_embeddings.ForOwner("object", job.ObjectId!));
        Assert.Equal(("zs-attr", "7"), (vector.Model, vector.ModelVersion));
        using JsonDocument value = JsonDocument.Parse(row.Value);
        Assert.Equal("upper_color", value.RootElement.GetProperty("attribute").GetString());
        Assert.Equal("red", value.RootElement.GetProperty("value").GetString());
    }

    [Fact]
    public void Values_outside_the_vocabulary_and_crops_of_another_kind_are_not_stored()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        WireEnrichment plate = Crop(1, Unit(0), Top("red", 0.9));
        plate.Kind = "plate";

        _appearance.Accept(job, Reply(job, plate,
            Crop(2, Unit(1), new() { ["upper_color"] = new() { ["teal"] = 0.9 }, ["color"] = new() { ["red"] = 0.9 }, ["bag"] = new() { ["backpack"] = 0.9 } })));

        Assert.Empty(AttributeRows(job.ObjectId!));
        Assert.Single(_embeddings.ForOwner("object", job.ObjectId!));
        // Its one kept vector makes an event that names nothing.
        Assert.Empty(Attributes(Assert.Single(AppearanceEvents())));
    }

    [Fact]
    public void The_tracks_event_is_enriched_once_and_revised_by_reindex()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.Equal(_objects.Find(job.ObjectId!)!.EventId, e.Id);
        Assert.Equal((AnalysisSources.ServerAnalytics, DetectorLabels.Person), (e.Source, e.Kind));
        Assert.Equal("red", Attributes(e)["upper_color"]);
        Assert.Single(_embeddings.ForOwner("object", job.ObjectId!));

        // A re-index replaces the module's rows and vectors of the object, and rewrites the event from them.
        Tier2QueuedJob reindex = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Reindex, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(reindex, Reply(reindex, Crop(2, Unit(3), Top("green", 0.7), version: "2")));

        e = Assert.Single(AppearanceEvents());
        Assert.Equal(new Dictionary<string, string> { ["upper_color"] = "green" }, Attributes(e));
        Assert.Equal(["upper_color:green"], AttributeRows(job.ObjectId!).Select(row => row.SearchKey));
        Embedding vector = Assert.Single(_embeddings.ForOwner("object", job.ObjectId!));
        Assert.Equal("2", vector.ModelVersion);
        string[] ids = EnrichedEvents.Rows(e);
        Assert.Equal(AttributeRows(job.ObjectId!).Select(row => row.Id), ids);

        // A re-index that finds nothing at the bar empties the event: it never names a row that is gone.
        Tier2QueuedJob again = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Reindex, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(again, Reply(again, Crop(2, Unit(3), Top("green", 0.3), version: "2")));

        e = Assert.Single(AppearanceEvents());
        Assert.Empty(Attributes(e));
        Assert.Empty(EnrichedEvents.Rows(e));
    }

    [Fact]
    public void The_enrichment_names_only_values_at_or_above_min_confidence()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        _appearance.Accept(job, Reply(job,
            Crop(1, Unit(0), new() { ["upper_color"] = new() { ["red"] = 0.5, ["orange"] = 0.45 }, ["lower_color"] = new() { ["black"] = 0.3 } })));

        // Every value at or above the floor is kept, so a lower bar finds it later; the event names only those at the bar.
        Assert.Equal(3, AttributeRows(job.ObjectId!).Length);
        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.Equal(new Dictionary<string, string> { ["upper_color"] = "red" }, Attributes(e));
        Assert.Equal(0.500, EnrichedEvents.Confidence(e), 3);
    }

    [Fact]
    public void A_job_with_nothing_at_min_confidence_writes_an_event_naming_nothing_for_its_vectors()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.4))));

        // The track's crops are a read a sentence can match, so its event is written though it names no value.
        Assert.Single(AttributeRows(job.ObjectId!));
        Assert.Empty(Attributes(Assert.Single(AppearanceEvents())));
    }

    [Fact]
    public void A_camera_override_of_min_confidence_wins()
    {
        Assert.True(_settings.SaveCamera(Camera, new SettingsLayer { SmartSearchMinConfidence = 0.3 }).IsSaved);
        Tier2QueuedJob job = ConfirmedPerson();

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.4))));

        Assert.Equal("red", Attributes(Assert.Single(AppearanceEvents()))["upper_color"]);
    }

    [Fact]
    public void A_track_walking_towards_the_camera_is_towards()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));
        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        StoredEnrichment direction = Assert.Single(AttributeRows(job.ObjectId!), row => row.SearchKey!.StartsWith("direction:", StringComparison.Ordinal));
        Assert.Equal("direction:towards", direction.SearchKey);
        Assert.Equal((AppearanceIngest.DirectionModel, AppearanceIngest.DirectionModelVersion), (direction.Model, direction.ModelVersion));
        Assert.Equal(new Dictionary<string, string> { ["upper_color"] = "red", ["direction"] = "towards" }, Attributes(Assert.Single(AppearanceEvents())));
    }

    [Fact]
    public void A_track_whose_jobs_all_fell_short_names_no_direction_alone()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.3))));

        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        Assert.Contains(AttributeRows(job.ObjectId!), row => row.SearchKey == "direction:towards");
        Assert.Empty(Attributes(Assert.Single(AppearanceEvents())));
    }

    [Fact]
    public void A_track_with_only_its_direction_adds_nothing_to_its_event()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        Assert.Contains(AttributeRows(job.ObjectId!), row => row.SearchKey == "direction:towards");
        Assert.Empty(AppearanceEvents());
    }

    [Fact]
    public void A_track_with_a_passing_colour_names_its_direction_at_the_colours_confidence()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.7))));

        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.Equal(new Dictionary<string, string> { ["upper_color"] = "red", ["direction"] = "towards" }, Attributes(e));
        Assert.Equal(0.700, EnrichedEvents.Confidence(e), 3);
    }

    [Fact]
    public void A_reindex_whose_answer_has_no_crop_clears_the_old_models_rows_and_vectors()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));

        Tier2QueuedJob reindex = _jobs.Claim(_jobs.Enqueue(job.ObjectId, Camera, Module, Tier2Classes.Reindex, B, B.AddSeconds(5)).Id)!;
        _appearance.Accept(reindex, Reply(reindex));

        Assert.Empty(AttributeRows(job.ObjectId!));
        Assert.Empty(_embeddings.ForOwner("object", job.ObjectId!));
        Assert.Empty(AppearanceEvents());
    }

    [Fact]
    public void A_job_writes_its_attributes_and_vectors_in_one_transaction_or_not_at_all()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        // A vector the log refuses rolls the job's attributes back with it: the job is tried again whole.
        using (Microsoft.Data.Sqlite.SqliteConnection connection = _harness.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER refuse_vectors BEFORE INSERT ON embeddings BEGIN SELECT RAISE(ABORT, 'refused'); END;";
            command.ExecuteNonQuery();
        }

        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8)))));

        Assert.Empty(AttributeRows(job.ObjectId!));
        Assert.Empty(AppearanceEvents());
    }

    [Fact]
    public void A_track_with_a_job_that_reached_min_confidence_gets_no_end_of_track_job()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.8))));
        _jobs.Complete(job.Id);

        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        Assert.DoesNotContain(Jobs(), each => each.Module == Module);
    }

    [Fact]
    public void A_track_whose_jobs_fell_short_gets_its_end_of_track_jobs_though_its_direction_is_written()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), Top("red", 0.3))));
        _jobs.Complete(job.Id);

        // The direction (made from the path, probability 1) lands before the enqueuer looks: it is no job's answer.
        _ingest.Apply(new AnalysisResult { Track = Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()) });
        _appearance.ProcessPending();
        _enqueuer.ProcessPending();

        Assert.Contains(AttributeRows(job.ObjectId!), row => row.SearchKey == "direction:towards");
        Assert.Contains(Jobs(), each => each.Module == Module);
    }

    [Fact]
    public void A_track_on_a_camera_with_smart_search_off_gets_no_job_and_no_direction()
    {
        Assert.True(_settings.SaveCamera(Camera, new SettingsLayer { SmartSearch = false }).IsSaved);

        Apply(Person("confirmed"));
        Apply(Person("ended", end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        Assert.DoesNotContain(Jobs(), job => job.Module == Module);
        Assert.Empty(_harness.Rows("enrichments"));
    }

    [Fact]
    public void A_weak_track_gets_no_job()
    {
        Apply(Person("confirmed", weak: true));
        Apply(Person("ended", weak: true, end: B.AddSeconds(4), box: SmartSearchDirectionTests.Towards()));

        Assert.Empty(Jobs());
        Assert.Empty(_harness.Rows("enrichments"));
    }

    [Fact]
    public void A_track_is_alert_class_where_an_attribute_subscription_could_fire()
    {
        _rulesOn = true;

        Tier2QueuedJob job = ConfirmedPerson();

        Assert.Equal(Tier2Classes.Alert, job.Klass);
    }

    [Fact]
    public void Each_job_adds_one_vector_per_crop_and_a_surer_job_revises_the_event()
    {
        Tier2QueuedJob first = ConfirmedPerson();
        _appearance.Accept(first, Reply(first, Crop(1, Unit(0), Top("red", 0.6)), Crop(2, Unit(1), Top("red", 0.55))));
        Assert.Equal(0.600, EnrichedEvents.Confidence(Assert.Single(AppearanceEvents())), 3);

        // A later job (the ended pass's moment) adds its own crops; a surer red revises the event, an unsure blue does not name it.
        Tier2QueuedJob second = _jobs.Claim(_jobs.Enqueue(first.ObjectId, Camera, Module, Tier2Classes.Detection, B.AddSeconds(3), B.AddSeconds(3.001), [B.AddSeconds(3)]).Id)!;
        _appearance.Accept(second, Reply(second, Crop(3, Unit(2), new() { ["upper_color"] = new() { ["red"] = 0.9, ["blue"] = 0.3 } })));

        Assert.Equal(3, _embeddings.ForOwner("object", first.ObjectId!).Count);
        BoxEvent e = Assert.Single(AppearanceEvents());
        Assert.Equal(0.900, EnrichedEvents.Confidence(e), 3);
        Assert.Equal(new Dictionary<string, string> { ["upper_color"] = "red" }, Attributes(e));
        string best = Assert.Single(EnrichedEvents.Rows(e));
        Assert.Equal(0.9, AttributeRows(first.ObjectId!).Single(row => row.Id == best).Confidence!.Value, 3);
    }

    [Fact]
    public void A_job_keeps_at_most_three_crops_and_a_track_at_most_twelve_vectors()
    {
        Tier2QueuedJob first = ConfirmedPerson();
        _appearance.Accept(first, Reply(first,
            Crop(1, Unit(0), Top("red", 0.6), confidence: 0.4), Crop(1.5, Unit(1), Top("red", 0.6), confidence: 0.9),
            Crop(2, Unit(2), Top("red", 0.6), confidence: 0.8), Crop(2.5, Unit(3), Top("red", 0.6), confidence: 0.7)));
        Assert.Equal([B.AddSeconds(1.5), B.AddSeconds(2), B.AddSeconds(2.5)], _embeddings.ForOwner("object", first.ObjectId!).Select(v => v.Created));

        for (int pass = 0; pass < 3; pass++)
        {
            Tier2QueuedJob job = _jobs.Claim(_jobs.Enqueue(first.ObjectId, Camera, Module, Tier2Classes.Detection, B, B.AddSeconds(5)).Id)!;
            _appearance.Accept(job, Reply(job,
                Crop(3 + pass, Unit(4), Top("red", 0.6)), Crop(3.2 + pass, Unit(5), Top("red", 0.6)),
                Crop(3.4 + pass, Unit(6), Top("red", 0.6)), Crop(3.6 + pass, Unit(7), Top("red", 0.6))));
        }

        Assert.Equal(12, _embeddings.ForOwner("object", first.ObjectId!).Count);
    }

    [Fact]
    public void A_job_tried_again_after_its_answer_was_stored_stores_nothing_twice()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        Tier2Reply reply = Reply(job, Crop(1, Unit(0), Top("red", 0.8)), Crop(2, Unit(1), Top("red", 0.7)));

        _appearance.Accept(job, reply);
        _appearance.Accept(job, reply);

        Assert.Equal(2, _embeddings.ForOwner("object", job.ObjectId!).Count);
        Assert.Single(AttributeRows(job.ObjectId!));
    }

    [Fact]
    public void A_crop_without_its_moment_is_dated_by_the_jobs_moment_never_by_now()
    {
        Tier2QueuedJob job = _jobs.Claim(_jobs.Enqueue(ConfirmedPerson().ObjectId, Camera, Module, Tier2Classes.Detection, B.AddSeconds(3), B.AddSeconds(3.001), [B.AddSeconds(3)]).Id)!;
        WireEnrichment crop = Crop(1, Unit(0), Top("red", 0.8));
        crop.AtUnixMs = 0;

        _appearance.Accept(job, Reply(job, crop));

        Assert.Equal(B.AddSeconds(3), Assert.Single(_embeddings.ForOwner("object", job.ObjectId!)).Created);
    }

    [Fact]
    public void A_purged_object_keeps_nothing_of_a_late_answer()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        Tier2QueuedJob gone = job with { ObjectId = "000000000000ffffffffffffffffffff" };

        _appearance.Accept(gone, Reply(gone, Crop(1, Unit(0), Top("red", 0.8))));

        Assert.Empty(_harness.Rows("enrichments"));
        Assert.Empty(_harness.Rows("embeddings"));
        Assert.Empty(AppearanceEvents());
    }

    [Fact]
    public void A_vehicle_gets_its_colour_and_a_person_attribute_on_it_is_not_kept()
    {
        Apply(Person("confirmed", label: DetectorLabels.Vehicle));
        Tier2QueuedJob job = Assert.Single(Jobs(), each => each.Module == Module);

        _appearance.Accept(job, Reply(job, Crop(1, Unit(0), new() { ["color"] = new() { ["white"] = 0.9 }, ["upper_color"] = new() { ["red"] = 0.9 } })));

        Assert.Equal(["color:white"], AttributeRows(job.ObjectId!).Select(row => row.SearchKey));
    }
}
