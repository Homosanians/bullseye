using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using StoredEnrichment = Bullseye.Control.Host.Store.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A vehicle track's plate jobs are queued as the results ingest stores it, and a done job's reads become enrichments, crops
/// and one plate event per track, on a real log database, event store, bus, settings and crop folder. Plates are synthetic strings in a
/// made-up format; crops are placeholder bytes.
/// </summary>
public sealed class PlateIngestTests : IDisposable
{
    private const string Camera = "gate";
    private const string Plate = "QX7KZ93";

    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.PlateIngestTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EnrichmentCropStore _crops;
    private readonly EnrichmentStore _enrichments;
    private readonly Tier2JobStore _jobs;
    private readonly AnalysisResultsIngest _ingest;
    private readonly EnrichmentIngest _plates;
    private readonly Tier2Enqueuer _enqueuer;
    private readonly ListStore _lists;
    private readonly IdentityStore _people;
    private readonly StaticPlaceStore _places;
    private bool _rulesOn;
    private bool _modelsPresent = true;

    public PlateIngestTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { Plates = true }).IsSaved);
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _crops = new EnrichmentCropStore(_harness.Directory.Path, _harness.Loggers);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time, _crops);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _enqueuer = new Tier2Enqueuer(registry.All, _jobs, _enrichments, _objects, _settings, _harness.Time, _harness.Loggers) { RulesOn = (_, _) => _rulesOn, ModelsPresent = _ => _modelsPresent };
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, new BestFrameStore(_harness.Directory.Path, _harness.Loggers), new FakeAiHost(),
            "0123456789abcdef", _harness.Time, _harness.Loggers, settings: _settings)
        {
            Tracks = _enqueuer,
        };
        _lists = new ListStore(_control, _harness.Time);
        _people = new IdentityStore(_control, _harness.Time);
        _places = new StaticPlaceStore(_control, _harness.Time);
        _plates = new EnrichmentIngest(registry.Find("plates")!, _enrichments, _crops, _objects, _harness.Events, _harness.Open, _settings, _harness.Time, _harness.Loggers)
        {
            Lists = _lists,
            Identities = _people,
            Places = _places,
        };
    }

    /// <summary>A known vehicle on no list.</summary>
    private string Known(string text)
    {
        Identity vehicle = _people.Create("plates", "plate", "Family car", "admin");
        Assert.NotNull(_people.AddMember("plates", vehicle.Id, "plate_text", text, EnrichmentText.Fold(text)));
        return vehicle.Id;
    }

    /// <summary>A list "Banned" holding a vehicle known by <paramref name="text"/>: the list's id and the vehicle's.</summary>
    private (string List, string Vehicle) Listed(string text, string name = "Banned")
    {
        IdentityList list = _lists.Create("plates", name)!;
        Identity vehicle = _people.Create("plates", "plate", null, "admin");
        Assert.NotNull(_people.AddMember("plates", vehicle.Id, "plate_text", text, EnrichmentText.Fold(text)));
        Assert.True(_lists.AddMember("plates", list.Id, vehicle.Id, "admin"));
        return (list.Id, vehicle.Id);
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    /// <summary>A change through the ingest, then the enqueuer's loop: the queue is written off the ingest's lock.</summary>
    private void Apply(TrackChange change)
    {
        _ingest.Apply(new AnalysisResult { Track = change });
        _enqueuer.ProcessPending();
    }

    private static TrackChange Car(string phase, bool weak = false, string label = DetectorLabels.Vehicle, DateTimeOffset? end = null, int track = 1)
    {
        TrackChange change = AnalysisResultsIngestTests.Track(phase, trackId: $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:{track}", label: label, start: B, end: end, jpeg: [0xFF, 0xD8, 1]);
        change.Weak = weak;
        return change;
    }

    /// <summary>Every queued job, claimed: what the dispatcher would hand the AI host, one after another.</summary>
    private Tier2QueuedJob[] Jobs()
    {
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            jobs.AddRange(ready.Select(each => _jobs.Claim(each.Id)!));
        }

        return [.. jobs];
    }

    private static Tier2Reply Reply(Tier2QueuedJob job, params (string Text, double Confidence)[] reads) => Reply(job, calibrated: true, reads);

    /// <summary>The reads, as a reader whose gate is not yet calibrated sends them (<c>"calibrated": false</c>) when not <paramref name="calibrated"/>.</summary>
    private static Tier2Reply Reply(Tier2QueuedJob job, bool calibrated, params (string Text, double Confidence)[] reads)
    {
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1 };
        byte n = 2;
        foreach ((string text, double confidence) in reads)
        {
            reply.Enrichments.Add(new Bullseye.Contracts.Ai.Enrichment
            {
                Kind = "plate",
                Model = "fpo-cct-xs",
                ModelVersion = "v1",
                ValueJson = calibrated ? JsonSerializer.Serialize(new { text }) : JsonSerializer.Serialize(new { text, reader = "ctc", readerVersion = "1", calibrated = false }),
                Confidence = confidence,
                CropJpeg = ByteString.CopyFrom([0xFF, 0xD8, n++]),
                ContextJpeg = ByteString.CopyFrom([0xFF, 0xD8, 3]),
                AtUnixMs = B.AddSeconds(1).ToUnixTimeMilliseconds(),
                CropWindow = { 0.5f, 0.6f, 0.1f, 0.05f },
                ContextWindow = { 0.25f, 0.3f, 0.5f, 0.6f },
            });
        }

        return reply;
    }

    /// <summary>A confirmed car whose first job is claimed: what the dispatcher hands the AI host.</summary>
    private Tier2QueuedJob ConfirmedCar()
    {
        Apply(Car("confirmed"));
        return Assert.Single(Jobs());
    }

    private BoxEvent[] PlateEvents() =>
        [.. _harness.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)).Where(e => e.Kind == "plate")];

    [Fact]
    public void A_confirmed_car_on_a_camera_with_plates_on_enqueues_one_job()
    {
        Apply(Car("confirmed"));
        Apply(Car("updated"));
        Apply(Car("confirmed"));

        Tier2QueuedJob job = Assert.Single(Jobs());
        Assert.Equal("plates", job.Module);
        Assert.Equal(Camera, job.CameraId);
        Assert.Equal(Tier2Classes.Detection, job.Klass);
        Assert.Equal(B - TimeSpan.FromMilliseconds(500), job.From);
        Assert.Equal(_harness.Time.GetUtcNow() + TimeSpan.FromSeconds(1), job.To);
        Assert.Empty(job.Moments);
        Assert.NotNull(_objects.Find(job.ObjectId!));
    }

    [Fact]
    public void A_module_without_its_models_queues_nothing_says_so_once_and_queues_again_once_they_come()
    {
        _modelsPresent = false;
        Apply(Car("confirmed"));
        Apply(Car("ended", end: B.AddSeconds(5)));
        Apply(Car("confirmed", track: 2));

        Assert.Empty(Jobs());
        Assert.Single(_harness.Logs.Lines, line => line.Message.Contains("lacks its models", StringComparison.Ordinal));

        _modelsPresent = true;
        Apply(Car("confirmed", track: 3));
        Assert.Equal("plates", Assert.Single(Jobs()).Module);
    }

    [Fact]
    public void A_person_track_enqueues_nothing()
    {
        Apply(Car("confirmed", label: DetectorLabels.Person));
        Apply(Car("ended", label: DetectorLabels.Person, end: B.AddSeconds(5)));

        Assert.Empty(Jobs());
    }

    [Fact]
    public void A_weak_vehicle_track_enqueues_nothing()
    {
        Apply(Car("confirmed", weak: true));
        Apply(Car("ended", weak: true, end: B.AddSeconds(5)));

        Assert.Empty(Jobs());
    }

    [Fact]
    public void A_plate_read_of_a_vehicle_found_later_tells_no_one_and_keeps_no_footage()
    {
        Apply(Car("confirmed"));
        Tier2QueuedJob job = Assert.Single(Jobs());
        BoxEvent track = _harness.Events.Find(_objects.Find(job.ObjectId!)!.EventId!)!;
        _harness.Events.Update(track with { Data = new Dictionary<string, string>(track.Data) { [FoundLater.Data] = FoundLater.Yes } });

        _plates.Accept(job, Reply(job, (Plate, 0.9)));

        BoxEvent read = Assert.Single(PlateEvents());
        Assert.True(FoundLater.Of(read.Data));
        Assert.False(Bullseye.Control.Host.Alerts.EventRules.Reads(new EventChange(read, EventPhase.Started)));
        Assert.DoesNotContain(_harness.Events.FootageRows(null, [(read.Source, read.Kind)]), row => row.Kind == read.Kind);
    }

    [Fact]
    public void A_plate_read_of_a_track_kept_late_is_marked_so_and_stays_read_by_the_rules()
    {
        // The track was reported only as it ended: its read tells no one and takes no critical urgency (the mark), but its lists are not quiet and the
        // rules still read it, so a list's footage keeping applies as to any read. Not found later.
        (string banned, _) = Listed(Plate);
        Apply(Car("confirmed"));
        Tier2QueuedJob job = Assert.Single(Jobs());
        BoxEvent track = _harness.Events.Find(_objects.Find(job.ObjectId!)!.EventId!)!;
        _harness.Events.Update(track with { Data = new Dictionary<string, string>(track.Data) { [LateKept.Data] = LateKept.Yes } });

        _plates.Accept(job, Reply(job, (Plate, 0.9)));

        BoxEvent read = Assert.Single(PlateEvents());
        Assert.True(LateKept.Of(read.Data));
        Assert.False(FoundLater.Of(read.Data));
        Assert.Contains(banned, read.Data[EnrichmentIngest.ListsData], StringComparison.Ordinal);
        Assert.False(read.Data.ContainsKey(Bullseye.Control.Domain.Filters.ListMatchCondition.QuietKey));
        Assert.True(Bullseye.Control.Host.Alerts.EventRules.Reads(new EventChange(read, EventPhase.Started)));
    }

    [Fact]
    public void A_camera_with_plates_off_enqueues_nothing()
    {
        Assert.True(_settings.SaveGlobal(new SettingsLayer { Plates = false }).IsSaved);

        Apply(Car("confirmed"));

        Assert.Empty(Jobs());
    }

    [Fact]
    public void A_track_a_rule_could_alert_on_is_queued_ahead_as_alert_work()
    {
        _rulesOn = true;

        Assert.Equal(Tier2Classes.Alert, ConfirmedCar().Klass);
    }

    [Fact]
    public void An_ended_car_without_a_good_read_gets_a_second_pass_on_its_best_moments()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, (Plate, 0.5)));
        _jobs.Complete(first.Id);

        Apply(Car("ended", end: B.AddSeconds(8)));

        // One job: the best moment, pooled with the first window's frames replayed.
        Tier2QueuedJob second = Assert.Single(Jobs());
        Assert.Contains(B.AddSeconds(1), second.Moments);
        Assert.Equal(first.ObjectId, second.ObjectId);
    }

    [Fact]
    public void The_second_pass_reads_where_the_car_was_largest_inside_the_picture_not_its_best_frame()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, (Plate, 0.1)));
        _jobs.Complete(first.Id);

        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        // The first pass read up to a second past its confirmation (here the harness clock, half an hour on). Past it: far (small),
        // nearer, nearest inside the picture, and nearest of all but cut by the bottom edge; and one large box inside the first window.
        const int After = 1_810_000;
        TrackChange ended = Car("ended", end: B.AddSeconds(8));
        ended.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([
            (1000, new Bullseye.Ai.Domain.Detection.Box(0.10f, 0.10f, 0.90f, 0.90f)),
            (After + 1000, new Bullseye.Ai.Domain.Detection.Box(0.40f, 0.20f, 0.50f, 0.30f)),
            (After + 3000, new Bullseye.Ai.Domain.Detection.Box(0.30f, 0.30f, 0.60f, 0.70f)),
            (After + 4000, new Bullseye.Ai.Domain.Detection.Box(0.20f, 0.40f, 0.70f, 0.95f)),
            (After + 5000, new Bullseye.Ai.Domain.Detection.Box(0.10f, 0.40f, 0.80f, 1.00f)),
        ]));
        Apply(ended);

        // Within half a minute of the first window: one job, pooled with its replayed frames.
        Tier2QueuedJob second = Assert.Single(Jobs());
        Assert.Equal([B.AddMilliseconds(After + 1000), B.AddMilliseconds(After + 3000), B.AddMilliseconds(After + 4000)], second.Moments.Where(moment => moment > first.To));
    }

    [Fact]
    public void A_job_tried_again_after_its_reads_were_stored_stores_nothing_twice()
    {
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Reply(job, (Plate, 0.95), ("QX7KZ98", 0.7));

        _plates.Accept(job, reply);
        _plates.Accept(job, reply);

        Assert.Equal(2, _enrichments.ForObject(job.ObjectId!).Count);
        Assert.Single(PlateEvents());
        Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(_crops.Folder, "plates"), "*.jpg", SearchOption.AllDirectories).Count(file => !file.EndsWith(EnrichmentCropStore.ContextSuffix, StringComparison.Ordinal)));
    }

    [Fact]
    public void Deleting_the_plates_data_takes_its_events_with_their_text_and_counts_them()
    {
        Tier2QueuedJob job = ConfirmedCar();
        _plates.Accept(job, Reply(job, (Plate, 0.95)));
        Bullseye.Control.Domain.Modules.ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;

        ModuleDataDeletion deletion = new ModuleData(_control, _harness.Database, _crops).Delete(plates);

        Assert.Null(deletion.Failure);
        Assert.Equal(1, deletion.Deleted["logs.events"]);
        Assert.Equal(1, deletion.Deleted["logs.enrichments"]);
        Assert.Empty(PlateEvents());
        Assert.NotEmpty(_harness.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)));
    }

    [Fact]
    public void Detection_s_delete_counts_the_plate_events_as_the_plates_module_s()
    {
        Tier2QueuedJob job = ConfirmedCar();
        _plates.Accept(job, Reply(job, (Plate, 0.95)));
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal) { ["plate"] = "plates" };

        Assert.Contains(_harness.Events.DependentsOf(AnalysisSources.ServerAnalytics, kinds), dependent => dependent is { Module: "plates", Table: "events", Count: 1 });
        SourceDeletion deletion = _harness.Events.DeleteSource(AnalysisSources.ServerAnalytics, moduleKinds: kinds);

        Assert.Equal(1, deletion.Events);
        Assert.Contains(deletion.Dependents, dependent => dependent is { Module: "plates", Table: "events", Count: 1 });
        Assert.Empty(PlateEvents());
    }

    [Fact]
    public void An_ended_car_with_a_good_read_gets_no_second_pass()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, (Plate, 0.95, 0), (Plate, 0.95, 4)));
        _jobs.Complete(first.Id);

        Apply(Car("ended", end: B.AddSeconds(8)));

        Assert.Empty(Jobs());
    }

    [Fact]
    public void A_read_is_an_enrichment_with_its_folded_key_and_crop_and_one_plate_event()
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, ("qx7-kz 93", 0.93), ("QX7KZ98", 0.7)));

        IReadOnlyList<StoredEnrichment> reads = _enrichments.ForObject(job.ObjectId!, "plates");
        Assert.Equal(2, reads.Count);
        StoredEnrichment best = reads.Single(read => read.Confidence > 0.9);
        Assert.Equal(EnrichmentText.Fold(Plate), best.SearchKey);
        Assert.Equal(Plate, JsonDocument.Parse(best.Value).RootElement.GetProperty("text").GetString());
        Assert.Equal("fpo-cct-xs", best.Model);
        Assert.NotNull(_crops.PathOf(best.CropRef!));
        Assert.NotNull(_crops.PathOf(EnrichmentCropStore.ContextOf(best.CropRef!)));
        Assert.Null(_crops.PathOf(EnrichmentCropStore.ContextOf(reads.Single(read => read.Confidence < 0.9).CropRef!)));

        // Where the pictures were cut from is kept, for a camera's privacy masks; the context only where it was kept.
        EnrichmentWindows bestWindows = _enrichments.WindowsOf(best.Id);
        static double[] Of(Bullseye.Control.Domain.Analysis.PictureWindow? window) =>
            window is { } part ? [Math.Round(part.X, 5), Math.Round(part.Y, 5), Math.Round(part.Width, 5), Math.Round(part.Height, 5)] : [];
        Assert.Equal([0.5, 0.6, 0.1, 0.05], Of(bestWindows.Crop));
        Assert.Equal([0.25, 0.3, 0.5, 0.6], Of(bestWindows.Context));
        Assert.Null(_enrichments.WindowsOf(reads.Single(read => read.Confidence < 0.9).Id).Context);

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(EnrichmentIngest.EventIdOf("plates", job.ObjectId!), plate.Id);
        Assert.Equal(Plate, plate.Data[EnrichmentIngest.TextData]);
        Assert.Equal(best.Id, plate.Data[EnrichmentIngest.EnrichmentData]);
        Assert.Equal(job.ObjectId, plate.Data[EnrichmentIngest.ObjectData]);
        Assert.Equal("[]", plate.Data[EnrichmentIngest.ListsData]);
        Assert.False(plate.Data.ContainsKey(EnrichmentIngest.LowData));
        Assert.DoesNotContain(Plate, plate.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_better_second_pass_updates_the_one_plate_event()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, ("QX7KZ98", 0.55)));
        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Tier2QueuedJob second = Assert.Single(Jobs());

        _plates.Accept(second, Reply(second, (Plate, 0.97)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(Plate, plate.Data[EnrichmentIngest.TextData]);
        Assert.Equal("0.970", plate.Data[EnrichmentIngest.ConfidenceData]);
        Assert.Equal(B.AddSeconds(8), plate.EndUtc);
        Assert.Equal(2, _enrichments.ForObject(first.ObjectId!, "plates").Count);

        // A worse pass after it changes nothing.
        _plates.Accept(second, Reply(second, ("QX7KZ00", 0.8)));
        Assert.Equal(Plate, Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData]);
    }

    [Fact]
    public void A_read_of_a_listed_plate_names_its_lists_and_the_vehicle_that_matched()
    {
        (string banned, string vehicle) = Listed("QX7-KZ93");
        Listed("ZZ0000", "Staff");
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, ("QX7KZ93", 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));
        Assert.Equal(vehicle, ListMatchCondition.Identities(plate.Data)[banned]);
        Assert.False(plate.Data.ContainsKey(ListMatchCondition.QuietKey));
    }

    [Fact]
    public void A_read_of_a_known_vehicle_on_no_list_names_the_vehicle_and_no_name_nor_list()
    {
        Known("ZZ0000");
        string vehicle = Known("QX7-KZ93");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        // A vehicle known by a plate with a character no camera reads comes later: the older one is the read's, as the page of reads shows it.
        Known("QX7KZ9?");
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, ("QX7KZ93", 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(vehicle, plate.Data.GetValueOrDefault(IdentityMatchCondition.DataKey));
        Assert.Empty(ListMatchCondition.Matched(plate.Data));
        Assert.False(plate.Data.ContainsKey(ListMatchCondition.NameKey));
        Assert.False(plate.Data.ContainsKey(ListMatchCondition.QuietKey));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_read_of_a_vehicles_very_plate_is_on_no_list_of_another_known_by_a_wildcard(bool onAListOfItsOwn)
    {
        (string staff, string contractor) = Listed("QX7KZ9?", "Staff");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        (string? family, string van) = onAListOfItsOwn ? Listed("QX7KZ93", "Family") : (null, Known("QX7KZ93"));
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, ("QX7KZ93", 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(van, plate.Data.GetValueOrDefault(IdentityMatchCondition.DataKey));
        Assert.Equal(family is null ? [] : [family], ListMatchCondition.Matched(plate.Data));
        Assert.DoesNotContain(staff, ListMatchCondition.Identities(plate.Data).Keys);
        Assert.DoesNotContain(contractor, ListMatchCondition.Identities(plate.Data).Values);
    }

    [Fact]
    public void A_read_that_only_wildcards_fit_names_the_same_vehicle_on_its_list_as_by_itself()
    {
        // The newer vehicle went on the list first: the list's order is not the vehicles'.
        IdentityList staff = _lists.Create("plates", "Staff")!;
        string older = Known("QX7KZ9?");
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        string newer = Known("QX7K?93");
        Assert.True(_lists.AddMember("plates", staff.Id, newer, "admin"));
        _harness.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(_lists.AddMember("plates", staff.Id, older, "admin"));
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, ("QX7KZ93", 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(older, plate.Data.GetValueOrDefault(IdentityMatchCondition.DataKey));
        Assert.Equal(older, ListMatchCondition.Identities(plate.Data)[staff.Id]);
    }

    [Fact]
    public void A_read_of_no_known_vehicle_names_none_and_a_better_one_names_its_own()
    {
        string vehicle = Known(Plate);
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, ("QX7KZ98", 0.55)));
        Assert.False(Assert.Single(PlateEvents()).Data.ContainsKey(IdentityMatchCondition.DataKey));
        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Tier2QueuedJob second = Assert.Single(Jobs());

        _plates.Accept(second, Reply(second, (Plate, 0.97)));

        Assert.Equal(vehicle, Assert.Single(PlateEvents()).Data.GetValueOrDefault(IdentityMatchCondition.DataKey));
    }

    [Fact]
    public void A_re_index_read_of_a_known_vehicle_on_no_list_names_it_quietly()
    {
        string vehicle = Known(Plate);
        Tier2QueuedJob job = ConfirmedCar() with { Klass = Tier2Classes.Reindex };

        _plates.Accept(job, Reply(job, (Plate, 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(vehicle, plate.Data.GetValueOrDefault(IdentityMatchCondition.DataKey));
        Assert.Equal("true", plate.Data.GetValueOrDefault(ListMatchCondition.QuietKey));
    }

    [Theory]
    [InlineData(Tier2Classes.Reindex, "true")]
    [InlineData(Tier2Classes.Catchup, "true")]
    [InlineData(Tier2Classes.Detection, null)]
    public void Every_read_of_old_footage_is_marked_so_one_of_no_known_vehicle_too(string klass, string? old)
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job with { Klass = klass }, Reply(job, (Plate, 0.95)));

        Assert.Equal(old, Assert.Single(PlateEvents()).Data.GetValueOrDefault(ListMatchCondition.QuietKey));
    }

    [Fact]
    public void A_re_index_over_a_car_still_in_view_leaves_its_read_to_the_pass()
    {
        // Its first look read nothing. Read as old footage now, it would be settled at its end, and no one told.
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first));
        _jobs.Complete(first.Id);
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var reindex = new ReindexJobs(_control, _harness.Database, _jobs,
            new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), ModuleRegistry.Builtin().All, _harness.Time);

        Assert.Equal(0, reindex.Start(Camera, "plates", B.AddMinutes(-1), B.AddMinutes(1), new GrantRequester("u1", "Ann", "192.0.2.5")).Total);
        foreach (Tier2QueuedJob old in Jobs())
        {
            _plates.Accept(old, Reply(old, (Plate, 0.95)));
            _jobs.Complete(old.Id);
        }

        Apply(Car("ended", end: B.AddSeconds(8)));
        Tier2QueuedJob second = Assert.Single(Jobs());
        _plates.Accept(second, Reply(second, (Plate, 0.95)));

        Assert.False(Assert.Single(PlateEvents()).Data.ContainsKey(ListMatchCondition.QuietKey));
    }

    [Fact]
    public void A_better_read_is_matched_again_and_its_lists_replace_the_held_ones()
    {
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, ("QX7KZ98", 0.55)));
        Assert.Empty(ListMatchCondition.Matched(Assert.Single(PlateEvents()).Data));
        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Tier2QueuedJob second = Assert.Single(Jobs());

        _plates.Accept(second, Reply(second, (Plate, 0.97)));

        Assert.Equal([banned], ListMatchCondition.Matched(Assert.Single(PlateEvents()).Data));
    }

    [Fact]
    public void A_low_read_of_a_listed_plate_still_names_its_list_and_is_marked_low()
    {
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, (Plate, 0.5)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));
        Assert.Equal("true", plate.Data[EnrichmentIngest.LowData]);
    }

    [Fact]
    public void An_uncalibrated_read_is_stored_at_its_own_confidence_and_names_its_lists_marked_uncalibrated()
    {
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, calibrated: false, (Plate, 0.95)));

        // Stored as read: its confidence, its search key, not low, and its reader's flag kept.
        StoredEnrichment read = Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates"));
        Assert.Equal(0.95, read.Confidence);
        Assert.Equal(EnrichmentText.Fold(Plate), read.SearchKey);
        JsonElement value = JsonDocument.Parse(read.Value).RootElement;
        Assert.False(value.GetProperty("low").GetBoolean());
        Assert.False(value.GetProperty("calibrated").GetBoolean());

        // Its event names its list as any read's (search and the feed match it) and is marked, so no reading that alerts passes it.
        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));
        Assert.Equal("true", plate.Data[FilterEvent.UncalibratedKey]);
        Assert.False(plate.Data.ContainsKey(EnrichmentIngest.LowData));
    }

    [Fact]
    public void A_re_index_read_of_a_listed_plate_names_its_list_quietly()
    {
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob job = ConfirmedCar() with { Klass = Tier2Classes.Reindex };

        _plates.Accept(job, Reply(job, (Plate, 0.95)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));
        Assert.Equal("true", plate.Data[ListMatchCondition.QuietKey]);
    }

    [Theory]
    [InlineData(Tier2Classes.Reindex)]
    [InlineData(Tier2Classes.Catchup)]
    public void A_read_of_old_footage_is_no_live_change_of_the_journal(string klass)
    {
        Tier2QueuedJob job = ConfirmedCar();
        long before = _harness.Events.Changes().Last;

        // It makes the event, then rewrites it: a program that follows live hears of neither.
        _plates.Accept(job with { Klass = klass }, Reply(job, (Plate, 0.55)));
        string id = Assert.Single(PlateEvents()).Id;
        Assert.Empty(_harness.Events.ChangedAfter(before, 100, live: true).Items);
        Assert.Equal(id, Assert.Single(_harness.Events.ChangedAfter(before, 100, live: false).Items).Event.Id);
        _plates.Accept(job with { Klass = klass }, Reply(job, (Plate, 0.95)));
        Assert.Empty(_harness.Events.ChangedAfter(before, 100, live: true).Items);
        Assert.True(Assert.Single(_harness.Events.ChangedAfter(before, 100, live: false).Items).Change > before + 1);

        // A read of now is one.
        _plates.Accept(job, Reply(job, (Plate, 0.99)));
        Assert.Equal(id, Assert.Single(_harness.Events.ChangedAfter(before, 100, live: true).Items).Event.Id);
    }

    [Fact]
    public void A_read_below_min_confidence_is_kept_but_marked_low()
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, (Plate, 0.55)));

        StoredEnrichment read = Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates"));
        Assert.True(JsonDocument.Parse(read.Value).RootElement.GetProperty("low").GetBoolean());
        Assert.Equal("true", Assert.Single(PlateEvents()).Data[EnrichmentIngest.LowData]);
    }

    [Fact]
    public void Plate_text_is_redacted_in_every_log_line()
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, (Plate, 0.95)));

        Assert.Contains(EnrichmentText.Redact(Plate), _harness.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Plate, _harness.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Switched_off_plate_events_keep_the_reads_and_make_no_event()
    {
        Assert.True(_settings.SaveGlobal(new SettingsLayer
        {
            Plates = true,
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [EventRecordPaths.Of(AnalysisSources.ServerAnalytics, "plate")] = false },
        }).IsSaved);
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Reply(job, (Plate, 0.95)));

        Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates"));
        Assert.Empty(PlateEvents());
    }

    [Fact]
    public void Reads_follow_their_object_out_in_the_events_purge_crops_included()
    {
        Tier2QueuedJob job = ConfirmedCar();
        _plates.Accept(job, Reply(job, (Plate, 0.95)));
        Apply(Car("ended", end: B.AddSeconds(8)));
        string crop = Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates")).CropRef!;

        int purged = new EventStore(_harness.Database, _harness.Time, crops: _crops).Purge(LogsHarness.Start, int.MaxValue);

        Assert.True(purged > 0);
        Assert.Empty(_enrichments.ForObject(job.ObjectId!));
        Assert.Null(_crops.PathOf(crop));
        Assert.Null(_crops.PathOf(EnrichmentCropStore.ContextOf(crop)));
        Assert.Empty(PlateEvents());
    }

    [Fact]
    public void A_read_whose_object_was_purged_leaves_no_row_and_no_crop()
    {
        Tier2QueuedJob job = ConfirmedCar();
        Apply(Car("ended", end: B.AddSeconds(8)));
        new EventStore(_harness.Database, _harness.Time, crops: _crops).Purge(LogsHarness.Start, int.MaxValue);

        _plates.Accept(job, Reply(job, (Plate, 0.95)));

        Assert.Empty(_harness.Rows("enrichments"));
        Assert.False(Directory.Exists(Path.Combine(_crops.Folder, "plates")) && Directory.EnumerateFiles(Path.Combine(_crops.Folder, "plates"), "*", SearchOption.AllDirectories).Any());
        Assert.Empty(PlateEvents());
    }

    [Fact]
    public async Task A_done_job_s_reads_are_stored_through_the_dispatcher()
    {
        Apply(Car("confirmed"));
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var runner = new ReplyRunner(job => Reply(new Tier2QueuedJob(job.JobId, job.ObjectId, job.CameraId, job.Module, job.Klass, B, B, [], "running", 0, null, B, B), (Plate, 0.95)));
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time,
            NullLogger<Tier2Dispatcher>.Instance)
        {
            Results = [_plates],
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.False(_jobs.Any());
        Assert.Equal(Plate, Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData]);
    }

    [Fact]
    public async Task A_second_pass_job_carries_the_track_s_path_so_the_AI_host_looks_around_the_car_at_its_moment()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Reply(first, (Plate, 0.1)));
        _jobs.Complete(first.Id);

        // The car far and small at its start, near and large a second later: its best moment (B + 1 s).
        var far = new Bullseye.Ai.Domain.Detection.Box(0.45f, 0.10f, 0.55f, 0.20f);
        var near = new Bullseye.Ai.Domain.Detection.Box(0.20f, 0.40f, 0.70f, 0.90f);
        byte[] path = Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, far), (1000, near)]);
        TrackChange ended = Car("ended", end: B.AddSeconds(8));
        ended.BoxPath = ByteString.CopyFrom(path);
        Apply(ended);

        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var sent = new List<Tier2Job>();
        var runner = new ReplyRunner(job =>
        {
            sent.Add(job);
            return new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 };
        });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time,
            NullLogger<Tier2Dispatcher>.Instance)
        {
            Objects = id => new ObjectStore(_harness.Database, _harness.Time).Find(id),
            SubSize = camera => (640, 360),
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Tier2Job wire = Assert.Single(sent);
        Assert.Contains(B.AddSeconds(1).ToUnixTimeMilliseconds(), wire.MomentsUnixMs);
        Assert.Equal(path, wire.BoxPath.ToByteArray());
        Assert.Equal(B.ToUnixTimeMilliseconds(), wire.PathStartUnixMs);
        Assert.Equal((640f, 360f), (wire.SubWidth, wire.SubHeight));

        // The wire job through the AI host's executor: the area and the target sit around the near box at the moment, never the
        // bottom-centre square the whole frame gives without a path.
        var plates = new Bullseye.Ai.Testing.FakeTier2Family("plates");
        var frames = new List<Bullseye.Ai.Domain.Tier2.Tier2Frame>();
        plates.OnRun = frame => frames.Add(frame);
        using var pool = new Bullseye.Ai.Host.Tier2.Tier2ModelPool([plates], new Bullseye.Ai.Host.Tier2.Tier2Limits(), _harness.Time, NullLogger.Instance, residentBytes: () => 0);
        var configuration = new Bullseye.Contracts.Ai.AnalysisConfiguration
        {
            HwDecode = "software",
            Cameras = { new Bullseye.Contracts.Ai.CameraAnalysis { CameraId = wire.CameraId, Modules = { "plates" } } },
        };
        var executor = new Bullseye.Ai.Host.Tier2.Tier2Executor(pool, new AiHost.Tier2ExecutorTests.FakeRecording(B), _ => new Ai.FakeDecoder(),
            new AiHost.Tier2ExecutorTests.FakeJpeg(), () => configuration, new Bullseye.Ai.Host.Tier2.Tier2Limits(), _harness.Time, NullLogger.Instance);

        Tier2Reply reply = await executor.RunAsync(wire, CancellationToken.None);

        Assert.Equal("done", reply.State);
        Bullseye.Ai.Domain.Tier2.Tier2Frame run = Assert.Single(frames);
        Bullseye.Ai.Domain.Tier2.PixelRect target = run.Target!.Value;
        Assert.Equal((384, 432, 960), (target.X, target.Y, target.Width));
        Assert.InRange(target.Height, 540, 541);
        Bullseye.Ai.Domain.Tier2.CutOutArea expected = Bullseye.Ai.Domain.Tier2.CutOut.Around(near, run.Frame.Width, run.Frame.Height, plates.InputSize, plates.MaxCutOutSide);
        Bullseye.Ai.Domain.Tier2.CutOutArea whole = Bullseye.Ai.Domain.Tier2.CutOut.Around(new Bullseye.Ai.Domain.Detection.Box(0f, 0f, 1f, 1f), run.Frame.Width, run.Frame.Height, plates.InputSize, plates.MaxCutOutSide);
        Assert.Equal(expected, run.Area);
        Assert.NotEqual(whole.Source, run.Area.Source);
    }

    [Fact]
    public async Task A_path_lookup_that_throws_sends_the_job_without_a_path_and_counts_it()
    {
        Apply(Car("confirmed"));
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var sent = new List<Tier2Job>();
        var runner = new ReplyRunner(job =>
        {
            sent.Add(job);
            return new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1 };
        });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time,
            NullLogger<Tier2Dispatcher>.Instance)
        {
            Objects = _ => throw new IOException("the store is busy"),
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Tier2Job wire = Assert.Single(sent);
        Assert.True(wire.BoxPath.IsEmpty);
        Assert.Equal(1, dispatcher.WithoutPath);
        Assert.False(_jobs.Any());
    }

    [Fact]
    public void A_first_pass_never_queued_keeps_no_moment_out_of_the_second()
    {
        // Without the models at confirmation no first pass was queued, so the car's largest moment, early in its stay, is read after all.
        _modelsPresent = false;
        Apply(Car("confirmed"));
        _modelsPresent = true;
        _harness.Time.Advance(TimeSpan.FromMinutes(1));

        TrackChange ended = Car("ended", end: B.AddSeconds(8));
        ended.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([
            (2000, new Bullseye.Ai.Domain.Detection.Box(0.10f, 0.10f, 0.90f, 0.90f)),
        ]));
        Apply(ended);

        // Not the best frame (B + 1 s), which a window kept would have fallen back to.
        Assert.Equal([B.AddSeconds(2)], Jobs().Select(job => job.Moments[0]));
    }

    /// <summary>
    /// A job's reads as the plate module sends them since its consensus (2026-11-16): each a text, a confidence and how many frames were
    /// pooled into it (0 for the voted read, the raw record).
    /// </summary>
    private static Tier2Reply Pooled(Tier2QueuedJob job, params (string Text, double Confidence, int Frames)[] reads)
    {
        Tier2Reply reply = Reply(job, [.. reads.Select(read => (read.Text, read.Confidence))]);
        for (int i = 0; i < reads.Length; i++)
        {
            if (reads[i].Frames > 0)
            {
                reply.Enrichments[i].ValueJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = reads[i].Text, ["consensus"] = reads[i].Frames });
            }
        }

        return reply;
    }

    [Fact]
    public void The_event_follows_the_consensus_read_and_the_surer_voted_read_is_kept_as_the_raw_record()
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Pooled(job, ("QX7KZ9", 0.97, 0), (Plate, 0.8, 3)));

        IReadOnlyList<StoredEnrichment> reads = _enrichments.ForObject(job.ObjectId!, "plates");
        Assert.Equal(2, reads.Count);
        StoredEnrichment consensus = reads.Single(read => read.Confidence < 0.9);
        StoredEnrichment voted = reads.Single(read => read.Confidence > 0.9);
        Assert.Equal(EnrichmentText.Fold("QX7KZ9"), voted.SearchKey);

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(Plate, plate.Data[EnrichmentIngest.TextData]);
        Assert.Equal(consensus.Id, plate.Data[EnrichmentIngest.EnrichmentData]);
        Assert.Equal("0.800", plate.Data[EnrichmentIngest.ConfidenceData]);

        // The context picture goes with the read the event names.
        Assert.NotNull(_crops.PathOf(EnrichmentCropStore.ContextOf(consensus.CropRef!)));
        Assert.Null(_crops.PathOf(EnrichmentCropStore.ContextOf(voted.CropRef!)));
    }

    [Fact]
    public void A_consensus_read_below_min_confidence_never_alerts_though_the_voted_read_was_sure()
    {
        // The vote dropped a digit and was sure; the consensus read the whole plate below the bar (plates.min_confidence, 0.6 by default).
        (string wrong, _) = Listed("QX7KZ9");
        (string right, _) = Listed(Plate, "Watched");
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Pooled(job, ("QX7KZ9", 0.97, 0), (Plate, 0.55, 3)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(Plate, plate.Data[EnrichmentIngest.TextData]);
        Assert.Equal("true", plate.Data[EnrichmentIngest.LowData]);
        Assert.Equal([right], ListMatchCondition.Matched(plate.Data));
        Assert.DoesNotContain(wrong, ListMatchCondition.Matched(plate.Data));
    }

    [Fact]
    public void The_consensus_read_is_the_one_the_module_s_manifest_names()
    {
        Assert.Equal("consensus", ModuleRegistry.Builtin().Find("plates")!.Tier2!.ConsensusKey);

        // Another module's key: the ingest looks for the manifest's, never a name of its own.
        Bullseye.Control.Domain.Modules.ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;
        var other = new EnrichmentIngest(plates with { Tier2 = plates.Tier2! with { ConsensusKey = "pooled" } }, _enrichments, _crops, _objects,
            _harness.Events, _harness.Open, _settings, _harness.Time, _harness.Loggers);
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Reply(job, ("QX7KZ9", 0.97), (Plate, 0.7));
        reply.Enrichments[1].ValueJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = Plate, ["pooled"] = 2 });

        other.Accept(job, reply);

        Assert.Equal(Plate, Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData]);
    }

    [Fact]
    public void A_later_pooled_consensus_rewrites_the_event_though_of_fewer_frames_and_sure_where_the_first_was_low()
    {
        // A long first window gave twelve frames and a low consensus; the second pass, its replay capped, pooled nine and read surely.
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, ("QX7KZ9", 0.97, 0), ("QX7KZ9", 0.5, 12)));
        Tier2QueuedJob second = _jobs.Enqueue(first.ObjectId, Camera, "plates", Tier2Classes.Detection, B, B.AddSeconds(4), [B, B.AddSeconds(4)]);

        _plates.Accept(second, Pooled(second, (Plate, 0.9, 9)));

        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal(Plate, plate.Data[EnrichmentIngest.TextData]);
        Assert.False(plate.Data.ContainsKey(EnrichmentIngest.LowData));
    }

    [Fact]
    public void A_later_pooled_consensus_rewrites_the_event_and_a_lone_frame_or_a_voted_read_does_not()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, ("QX7KZ9", 0.97, 0), ("QX7KZ9", 0.9, 4)));

        // A pass that pooled the first window's frames with its own: less sure, but of more frames, so it is the better read.
        Tier2QueuedJob second = _jobs.Enqueue(first.ObjectId, Camera, "plates", Tier2Classes.Detection, B, B.AddSeconds(3), [B, B.AddSeconds(3)]);
        _plates.Accept(second, Pooled(second, (Plate, 0.7, 5)));
        Assert.Equal(Plate, Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData]);

        // A lone frame, however sure, does not outrank it; nor does a voted read.
        Tier2QueuedJob lone = _jobs.Enqueue(first.ObjectId, Camera, "plates", Tier2Classes.Detection, B.AddMinutes(5), B.AddMinutes(5).AddMilliseconds(1));
        _plates.Accept(lone, Pooled(lone, ("QX7KZ0", 0.99, 1), ("QX7KZ0", 0.99, 0)));
        Assert.Equal(Plate, Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData]);
    }

    [Fact]
    public void A_sure_voted_read_alone_no_longer_skips_the_second_pass_and_a_sure_consensus_does()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, (Plate, 0.95, 0), (Plate, 0.5, 3)));
        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Assert.Single(Jobs());

        Apply(Car("confirmed", track: 2));
        Tier2QueuedJob other = Assert.Single(Jobs());
        _plates.Accept(other, Pooled(other, (Plate, 0.5, 0), (Plate, 0.95, 3)));
        _jobs.Complete(other.Id);
        Apply(Car("ended", end: B.AddSeconds(8), track: 2));
        Assert.Empty(Jobs());
    }

    [Fact]
    public void The_second_pass_is_one_job_of_no_more_moments_than_before_so_it_stays_under_the_job_bound()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, (Plate, 0.5, 0), (Plate, 0.5, 4)));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        // Five large boxes past the first window, a second apart: more than the module's moments.
        const int After = 1_810_000;
        TrackChange ended = Car("ended", end: B.AddSeconds(8));
        ended.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([.. Enumerable.Range(0, 5)
            .Select(n => (After + (n * 1000), new Bullseye.Ai.Domain.Detection.Box(0.10f + (0.01f * n), 0.10f, 0.90f, 0.90f)))]));
        Apply(ended);

        // One job of at most the module's moments (the one-moment jobs it replaces read as many frames), none of the first window read
        // again, its grant within half a minute, and queued as those jobs were, behind no first pass it did not stand behind before.
        int most = ModuleRegistry.Builtin().Find("plates")!.Tier2!.Moments;
        Tier2QueuedJob second = Assert.Single(Jobs());
        Assert.Equal(most, second.Moments.Count);
        Assert.All(second.Moments, moment => Assert.True(moment > first.To));
        Assert.True(second.To - second.From <= Tier2Tracks.PooledSpan + TimeSpan.FromMilliseconds(1));
        Assert.Equal(Tier2Classes.Detection, second.Klass);
    }

    [Fact]
    public void A_moment_far_from_the_earliest_stays_a_job_of_its_own_so_a_parked_car_never_asks_for_its_whole_stay()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(20));
        TrackChange later = Car("updated");
        later.BestFrameAtUnixMs = B.AddMinutes(45).ToUnixTimeMilliseconds();
        Apply(later);

        Apply(Car("ended", end: B.AddMinutes(49)));

        Tier2QueuedJob[] second = Jobs();
        Assert.Equal(2, second.Length);
        Assert.All(second, job => Assert.Equal(job.Moments[0] + TimeSpan.FromMilliseconds(1), job.To));
        Assert.Equal([B.AddSeconds(1), B.AddMinutes(45)], second.Select(job => job.From).Order());
    }

    [Fact]
    public void An_unsure_read_is_low_at_its_own_confidence_never_alerts_and_never_skips_the_second_pass()
    {
        // A plate only its levelled read fitted: it keeps its format, but is low whatever its confidence.
        Assert.Equal("unsure", ModuleRegistry.Builtin().Find("plates")!.Tier2!.UnsureKey);
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob first = ConfirmedCar();
        Tier2Reply reply = Pooled(first, (Plate, 0.95, 0), (Plate, 0.95, 3));
        foreach (Bullseye.Contracts.Ai.Enrichment read in reply.Enrichments)
        {
            var value = System.Text.Json.Nodes.JsonNode.Parse(read.ValueJson)!.AsObject();
            value["unsure"] = true;
            read.ValueJson = value.ToJsonString();
        }

        _plates.Accept(first, reply);

        Assert.All(_enrichments.ForObject(first.ObjectId!, "plates"), read => Assert.Equal(0.95, read.Confidence));
        Assert.All(_enrichments.ForObject(first.ObjectId!, "plates"), read => Assert.True(JsonDocument.Parse(read.Value).RootElement.GetProperty("low").GetBoolean()));
        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal("true", plate.Data[EnrichmentIngest.LowData]);
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));

        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Assert.Single(Jobs());
    }

    [Fact]
    public void A_read_of_no_format_is_low_at_its_own_confidence_never_alerts_and_never_skips_the_second_pass()
    {
        (string banned, _) = Listed(Plate);
        Tier2QueuedJob first = ConfirmedCar();
        Tier2Reply reply = Pooled(first, (Plate, 0.95, 0), (Plate, 0.95, 3));
        foreach (Bullseye.Contracts.Ai.Enrichment read in reply.Enrichments)
        {
            var value = System.Text.Json.Nodes.JsonNode.Parse(read.ValueJson)!.AsObject();
            value["format"] = "unknown";
            value["unfitted"] = true;
            read.ValueJson = value.ToJsonString();
        }

        _plates.Accept(first, reply);

        // Stored at its own confidence, marked low; its event names its list but is low, which no notice passes.
        Assert.All(_enrichments.ForObject(first.ObjectId!, "plates"), read => Assert.Equal(0.95, read.Confidence));
        Assert.All(_enrichments.ForObject(first.ObjectId!, "plates"), read => Assert.True(JsonDocument.Parse(read.Value).RootElement.GetProperty("low").GetBoolean()));
        BoxEvent plate = Assert.Single(PlateEvents());
        Assert.Equal("true", plate.Data[EnrichmentIngest.LowData]);
        Assert.Equal([banned], ListMatchCondition.Matched(plate.Data));

        _jobs.Complete(first.Id);
        Apply(Car("ended", end: B.AddSeconds(8)));
        Assert.Single(Jobs());
    }

    [Fact]
    public void A_module_that_declares_no_unfitted_key_keeps_every_read_by_its_confidence_alone()
    {
        Assert.Equal("unfitted", ModuleRegistry.Builtin().Find("plates")!.Tier2!.UnfittedKey);

        // The core reads only the key a manifest declares: without one, a value's own "unfitted" or "format" means nothing to it.
        Bullseye.Control.Domain.Modules.ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;
        var other = new EnrichmentIngest(plates with { Tier2 = plates.Tier2! with { UnfittedKey = null } }, _enrichments, _crops, _objects,
            _harness.Events, _harness.Open, _settings, _harness.Time, _harness.Loggers);
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Reply(job, (Plate, 0.95));
        reply.Enrichments[0].ValueJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = Plate, ["format"] = "unknown", ["unfitted"] = true });

        other.Accept(job, reply);

        Assert.False(JsonDocument.Parse(Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates")).Value).RootElement.GetProperty("low").GetBoolean());
        Assert.False(Assert.Single(PlateEvents()).Data.ContainsKey(EnrichmentIngest.LowData));
        Assert.False((plates.Tier2 with { UnfittedKey = null }).Unfitted(reply.Enrichments[0].ValueJson));
    }

    [Fact]
    public void A_smaller_lower_or_unknown_format_consensus_never_replaces_a_better_one_and_a_tie_goes_to_the_later()
    {
        Tier2QueuedJob first = ConfirmedCar();
        _plates.Accept(first, Pooled(first, (Plate, 0.9, 5)));
        Tier2QueuedJob Next() => _jobs.Enqueue(first.ObjectId, Camera, "plates", Tier2Classes.Detection, B, B.AddSeconds(3), [B, B.AddSeconds(3)]);
        string Held() => Assert.Single(PlateEvents()).Data[EnrichmentIngest.TextData];

        Tier2QueuedJob smaller = Next();
        _plates.Accept(smaller, Pooled(smaller, ("QX7KZ90", 0.99, 4)));
        Assert.Equal(Plate, Held());

        Tier2QueuedJob lower = Next();
        _plates.Accept(lower, Pooled(lower, ("QX7KZ91", 0.5, 9)));
        Assert.Equal(Plate, Held());

        Tier2QueuedJob unknown = Next();
        Tier2Reply unfitted = Pooled(unknown, ("QX7KZ92", 0.99, 9));
        unfitted.Enrichments[0].ValueJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = "QX7KZ92", ["format"] = "unknown", ["unfitted"] = true, ["consensus"] = 9 });
        _plates.Accept(unknown, unfitted);
        Assert.Equal(Plate, Held());

        Tier2QueuedJob tie = Next();
        _plates.Accept(tie, Pooled(tie, ("QX7KZ94", 0.7, 5)));
        Assert.Equal("QX7KZ94", Held());
    }

    [Fact]
    public void A_job_s_vote_and_consensus_of_one_picture_store_one_crop()
    {
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Pooled(job, ("QX7KZ9", 0.97, 0), (Plate, 0.8, 3));
        reply.Enrichments[1].CropJpeg = reply.Enrichments[0].CropJpeg;

        _plates.Accept(job, reply);

        IReadOnlyList<StoredEnrichment> reads = _enrichments.ForObject(job.ObjectId!, "plates");
        Assert.Single(reads.Select(read => read.CropRef).Distinct());
        Assert.NotNull(_crops.PathOf(EnrichmentCropStore.ContextOf(reads[0].CropRef!)));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(_crops.Folder, "plates"), "*.jpg", SearchOption.AllDirectories),
            file => !file.EndsWith(EnrichmentCropStore.ContextSuffix, StringComparison.Ordinal));
    }

    /// <summary>A confirmed car of its own track, its first job claimed.</summary>
    private Tier2QueuedJob CarOfTrack(int track, Bullseye.Ai.Domain.Detection.Box? at = null)
    {
        TrackChange change = Car("confirmed", track: track);
        change.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, at ?? VehicleOf(track))]));
        Apply(change);
        return Assert.Single(Jobs());
    }

    /// <summary>A passing vehicle's box: each track at its own place along the road, none half on the next.</summary>
    private static Bullseye.Ai.Domain.Detection.Box VehicleOf(int track)
    {
        float x = 0.02f + (((track - 1) % 5) * 0.19f);
        return new Bullseye.Ai.Domain.Detection.Box(x, 0.5f, x + 0.15f, 0.75f);
    }

    /// <summary>The reply's reads marked as fitting no format (the camera's clock read as a plate), at <paramref name="at"/>.</summary>
    private static Tier2Reply Unfitted(Tier2Reply reply, DateTimeOffset at)
    {
        foreach (Bullseye.Contracts.Ai.Enrichment read in reply.Enrichments)
        {
            var value = System.Text.Json.Nodes.JsonNode.Parse(read.ValueJson)!.AsObject();
            value["format"] = "unknown";
            value["unfitted"] = true;
            read.ValueJson = value.ToJsonString();
            read.AtUnixMs = at.ToUnixTimeMilliseconds();
        }

        return reply;
    }

    private static Tier2Reply At(Tier2Reply reply, DateTimeOffset at)
    {
        foreach (Bullseye.Contracts.Ai.Enrichment read in reply.Enrichments)
        {
            read.AtUnixMs = at.ToUnixTimeMilliseconds();
        }

        return reply;
    }

    /// <summary>Five tracks over 2 h 5 min whose reads fit no format at the reply's crop window: a learned place.</summary>
    private StaticPlace LearnThroughTheIngest()
    {
        for (int track = 1; track <= StaticPlaces.MinTracks; track++)
        {
            Tier2QueuedJob job = CarOfTrack(track);
            _plates.Accept(job, Unfitted(Reply(job, ("A123", 0.9)), B + TimeSpan.FromMinutes((track - 1) * 31.25)));
            _jobs.Complete(job.Id);
        }

        return Assert.Single(_places.Learned("plates", Camera));
    }

    [Fact]
    public void An_unfitted_read_s_crop_window_is_sighted()
    {
        Tier2QueuedJob job = ConfirmedCar();

        _plates.Accept(job, Unfitted(Reply(job, ("A123", 0.9)), B.AddSeconds(1)));

        StaticPlace place = Assert.Single(_places.Places("plates", Camera));
        Assert.Equal((0.5, 0.6, 0.1, 0.05), (Math.Round(place.X, 4), Math.Round(place.Y, 4), Math.Round(place.Width, 4), Math.Round(place.Height, 4)));
        Assert.Null(place.Learned);
        Assert.Null(place.Blocked);
        Assert.Equal(B.AddSeconds(1), place.FirstSeen);
    }

    [Fact]
    public void Five_unfitted_tracks_over_two_hours_learn_the_place()
    {
        StaticPlace place = LearnThroughTheIngest();

        Assert.Equal(B + TimeSpan.FromMinutes(125), place.Learned);
    }

    [Fact]
    public void A_fitted_read_is_never_sighted()
    {
        // The owner's car parked in one spot: six tracks over three hours, each read fitting a format at one box.
        for (int track = 1; track <= 6; track++)
        {
            Tier2QueuedJob job = CarOfTrack(track);
            _plates.Accept(job, At(Reply(job, ("A123BC77", 0.95)), B + TimeSpan.FromMinutes((track - 1) * 36)));
            _jobs.Complete(job.Id);
        }

        Assert.Empty(_places.Learned("plates", Camera));
        StaticPlace place = Assert.Single(_places.Places("plates", Camera));
        Assert.NotNull(place.Blocked);
    }

    [Fact]
    public void A_dirty_plate_read_once_fitted_is_never_learned_however_often_it_reads_unfitted()
    {
        Tier2QueuedJob first = CarOfTrack(1);
        _plates.Accept(first, At(Reply(first, ("A123BC77", 0.95)), B));
        _jobs.Complete(first.Id);
        for (int track = 2; track <= 7; track++)
        {
            Tier2QueuedJob job = CarOfTrack(track);
            _plates.Accept(job, Unfitted(Reply(job, ("A123BC7", 0.9)), B + TimeSpan.FromMinutes(track * 30)));
            _jobs.Complete(job.Id);
        }

        Assert.Empty(_places.Learned("plates", Camera));
    }

    [Fact]
    public void An_unsure_read_on_a_learned_place_counts_as_unfitted_and_keeps_it_learned()
    {
        // Only a levelled read fitted it: not proof of a real plate, so it neither un-learns the place nor blocks it, and it is sighted.
        StaticPlace learned = LearnThroughTheIngest();
        Tier2QueuedJob job = CarOfTrack(9);
        Tier2Reply reply = At(Reply(job, ("K456MP99", 0.95)), B + TimeSpan.FromHours(4));
        foreach (Bullseye.Contracts.Ai.Enrichment read in reply.Enrichments)
        {
            var value = System.Text.Json.Nodes.JsonNode.Parse(read.ValueJson)!.AsObject();
            value["unsure"] = true;
            read.ValueJson = value.ToJsonString();
        }

        _plates.Accept(job, reply);

        StaticPlace place = Assert.Single(_places.Learned("plates", Camera));
        Assert.Equal(learned.Id, place.Id);
        Assert.Null(place.Blocked);
    }

    [Fact]
    public void A_fitted_read_on_a_learned_place_un_learns_it()
    {
        StaticPlace learned = LearnThroughTheIngest();
        Tier2QueuedJob job = CarOfTrack(9);

        _plates.Accept(job, At(Reply(job, ("K456MP99", 0.95)), B + TimeSpan.FromHours(4)));

        Assert.Empty(_places.Learned("plates", Camera));
        Assert.Equal(learned.Id, Assert.Single(_places.Places("plates", Camera)).Id);
    }

    [Fact]
    public void A_fitted_read_beside_a_learned_place_takes_it_off_the_jobs()
    {
        LearnThroughTheIngest();
        Tier2QueuedJob job = CarOfTrack(9);
        Tier2Reply reply = At(Reply(job, ("K456MP99", 0.95)), B + TimeSpan.FromHours(4));

        // A box the AI host keeps (IoU about 0.74 with the place): the parked car's plate, a little apart.
        reply.Enrichments[0].CropWindow.Clear();
        reply.Enrichments[0].CropWindow.AddRange([0.515f, 0.6f, 0.1f, 0.05f]);
        _plates.Accept(job, reply);

        Assert.Empty(_places.Learned("plates", Camera));
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        using var dispatcher = new Tier2Dispatcher(_jobs, new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "done" }),
            new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            StaticPlaces = (camera, module) => _places.Learned(module, camera),
        };
        Assert.Empty(dispatcher.ToWire(job).IgnoredRegions);
    }

    [Fact]
    public void A_job_with_a_fitted_and_an_unfitted_read_at_one_box_blocks_it()
    {
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Pooled(job, ("A123BC77", 0.95, 0), ("A123BC7", 0.9, 3));
        var unfitted = System.Text.Json.Nodes.JsonNode.Parse(reply.Enrichments[1].ValueJson)!.AsObject();
        unfitted["unfitted"] = true;
        reply.Enrichments[1].ValueJson = unfitted.ToJsonString();

        _plates.Accept(job, reply);

        Assert.NotNull(Assert.Single(_places.Places("plates", Camera)).Blocked);
    }

    [Fact]
    public void A_sub_stream_read_is_never_sighted()
    {
        Tier2QueuedJob job = ConfirmedCar();
        Tier2Reply reply = Unfitted(Reply(job, ("A123", 0.9)), B.AddSeconds(1));
        reply.StreamRead = Tier2ReadWindows.Sub;

        _plates.Accept(job, reply);

        Assert.Empty(_places.Places("plates", Camera));
        Assert.Single(_enrichments.ForObject(job.ObjectId!, "plates"));
    }

    [Fact]
    public async Task Ignored_hits_refresh_their_places_even_when_the_job_read_nothing()
    {
        StaticPlace learned = LearnThroughTheIngest();
        Apply(Car("confirmed", track: 9));
        _harness.Time.Advance(TimeSpan.FromDays(20));
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var runner = new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "done", WallSeconds = 1, IgnoredHits = { learned.Id } });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time,
            NullLogger<Tier2Dispatcher>.Instance)
        {
            Results = [_plates],
            IgnoredHits = (camera, module, ids) => _places.Seen(module, camera, ids, _harness.Time.GetUtcNow()),
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.False(_jobs.Any());
        Assert.Equal(_harness.Time.GetUtcNow(), Assert.Single(_places.Learned("plates", Camera)).LastSeen);
    }

    [Fact]
    public void Five_unfitted_tracks_of_a_car_parked_in_one_spot_learn_nothing()
    {
        // A trailer whose plate format is not enabled, parked for over three hours: one long stay split into tracks, its box barely moving.
        var parked = new Bullseye.Ai.Domain.Detection.Box(0.40f, 0.50f, 0.60f, 0.80f);
        for (int track = 1; track <= 6; track++)
        {
            Tier2QueuedJob job = CarOfTrack(track, track == 6 ? new Bullseye.Ai.Domain.Detection.Box(0.401f, 0.501f, 0.601f, 0.80f) : parked);
            _plates.Accept(job, Unfitted(Reply(job, ("Z77Q", 0.9)), B + TimeSpan.FromMinutes((track - 1) * 40)));
            _jobs.Complete(job.Id);
        }

        Assert.Empty(_places.Learned("plates", Camera));
        Assert.Equal(6, Assert.Single(_places.Places("plates", Camera)).Tracks);
    }

    [Fact]
    public async Task Ignored_hits_of_a_failed_job_refresh_their_places()
    {
        StaticPlace learned = LearnThroughTheIngest();
        Apply(Car("confirmed", track: 9));
        _harness.Time.Advance(TimeSpan.FromDays(20));
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var runner = new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "failed", Reason = "model", WallSeconds = 1, IgnoredHits = { learned.Id } });
        using var dispatcher = new Tier2Dispatcher(_jobs, runner, new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time,
            NullLogger<Tier2Dispatcher>.Instance)
        {
            Results = [_plates],
            IgnoredHits = (camera, module, ids) => _places.Seen(module, camera, ids, _harness.Time.GetUtcNow()),
        };

        await dispatcher.PassAsync(CancellationToken.None);
        await dispatcher.IdleAsync();

        Assert.Equal(_harness.Time.GetUtcNow(), Assert.Single(_places.Learned("plates", Camera)).LastSeen);
    }

    [Fact]
    public async Task A_fitted_plate_on_a_learned_place_is_read_by_the_AI_host_and_un_learns_it()
    {
        // A learned place, then a car parked on it whose plate fits an enabled format: the AI host reads the box on the place before it
        // drops anything, keeps the fitted read, and the control host un-learns the place.
        StaticPlace learned = LearnThroughTheIngest();
        Tier2QueuedJob job = CarOfTrack(9);
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        using var dispatcher = new Tier2Dispatcher(_jobs, new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "done" }),
            new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            StaticPlaces = (camera, module) => _places.Learned(module, camera),
            ModuleSettings = (_, _) => new Dictionary<string, string>(StringComparer.Ordinal) { [SettingPaths.PlateFormats] = """["zz-car"]""" },
        };
        Tier2Job wire = dispatcher.ToWire(job);
        Assert.Equal(learned.Id, Assert.Single(wire.IgnoredRegions).Id);

        IReadOnlyList<Bullseye.Ai.Domain.Plates.PlateFormat> invented = Bullseye.Ai.Domain.Plates.PlateFormats.Parse(Ai.PlateFormatTests.Formats(Ai.PlateFormatTests.Format("zz-car")));
        var stages = new Bullseye.Ai.Domain.Plates.PlateStages(new OnThePlace(learned), new ReadsQ12W());
        var plates = new Bullseye.Ai.Domain.Plates.PlateTier2Family(_ => stages, invented);
        using var pool = new Bullseye.Ai.Host.Tier2.Tier2ModelPool([plates], new Bullseye.Ai.Host.Tier2.Tier2Limits(), _harness.Time, NullLogger.Instance, residentBytes: () => 0);
        var configuration = new Bullseye.Contracts.Ai.AnalysisConfiguration
        {
            HwDecode = "software",
            Cameras = { new Bullseye.Contracts.Ai.CameraAnalysis { CameraId = wire.CameraId, Modules = { "plates" } } },
        };
        var executor = new Bullseye.Ai.Host.Tier2.Tier2Executor(pool, new AiHost.Tier2ExecutorTests.FakeRecording(B), _ => new Ai.FakeDecoder(),
            new AiHost.Tier2ExecutorTests.FakeJpeg(), () => configuration, new Bullseye.Ai.Host.Tier2.Tier2Limits(), _harness.Time, NullLogger.Instance);

        Tier2Reply reply = await executor.RunAsync(wire, CancellationToken.None);

        Assert.Equal("done", reply.State);
        Assert.NotEmpty(reply.Enrichments);
        Assert.Empty(reply.IgnoredHits);
        _plates.Accept(job, reply);
        Assert.Empty(_places.Learned("plates", Camera));
        Assert.NotNull(_places.Places("plates", Camera).Single(place => place.Id == learned.Id).Blocked);
    }

    /// <summary>Finds one plate box exactly on a learned place, in the frame's own pixels.</summary>
    private sealed class OnThePlace(StaticPlace place) : Bullseye.Ai.Domain.Plates.IPlateFinder
    {
        public string Model => "on-the-place";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<Bullseye.Ai.Domain.Plates.PlateBox> Find(Bullseye.Ai.Domain.Decode.DecodedFrame frame, Bullseye.Ai.Domain.Tier2.CutOutArea area, CancellationToken cancellation) =>
        [
            new(new Bullseye.Ai.Domain.Tier2.PixelRect((int)Math.Round(place.X * frame.Width), (int)Math.Round(place.Y * frame.Height),
                (int)Math.Round(place.Width * frame.Width), (int)Math.Round(place.Height * frame.Height)), 0.9),
        ];

        public void Dispose()
        {
        }
    }

    /// <summary>Reads any plate as a made-up text that fits the invented format zz-car.</summary>
    private sealed class ReadsQ12W : Bullseye.Ai.Domain.Plates.IPlateReader
    {
        public string Model => "q12w";

        public string ModelVersion => "1";

        public string Device => "fake";

        public Bullseye.Ai.Domain.Plates.PlateOutput Read(Bullseye.Ai.Domain.Decode.DecodedFrame frame, Bullseye.Ai.Domain.Tier2.PixelRect plate, CancellationToken cancellation) =>
            Bullseye.Ai.Testing.FakePlateFamily.Output("Q12W", 0.9, 10);

        public void Dispose()
        {
        }
    }

    [Fact]
    public void A_dispatched_job_carries_the_camera_s_learned_places()
    {
        StaticPlace learned = LearnThroughTheIngest();
        Tier2QueuedJob job = CarOfTrack(9);
        string keys = Path.Combine(_harness.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        using var dispatcher = new Tier2Dispatcher(_jobs, new ReplyRunner(wire => new Tier2Reply { JobId = wire.JobId, State = "done" }),
            new ReadGrants(keys, _harness.Time, new NoAudit(), _meter), _settings, _harness.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            StaticPlaces = (camera, module) => _places.Learned(module, camera),
        };

        Tier2Job wire = dispatcher.ToWire(job);

        IgnoredRegion region = Assert.Single(wire.IgnoredRegions);
        Assert.Equal(learned.Id, region.Id);
        Assert.Equal(0.5, region.Box.X1, 5);
        Assert.Equal(0.6, region.Box.Y1, 5);
        Assert.Equal(0.6, region.Box.X2, 5);
        Assert.Equal(0.65, region.Box.Y2, 5);

        // The core's offset and recheck jobs carry none, and a job read from the sub stream none either: its fractions are of another picture.
        Assert.Empty(dispatcher.ToWire(job with { Klass = Tier2Classes.Offset, Module = "_core", ObjectId = null }).IgnoredRegions);
        Assert.Empty(dispatcher.ToWire(job with { Klass = Tier2Classes.Recheck, Module = "_core", ObjectId = null }).IgnoredRegions);
        Assert.Empty(dispatcher.ToWire(job, Tier2ReadWindows.Sub).IgnoredRegions);

        // Another camera's job carries none of this camera's places.
        Assert.Empty(dispatcher.ToWire(job with { CameraId = "drive" }).IgnoredRegions);
    }

    [Fact]
    public void Age_out_never_touches_a_read_or_its_crop()
    {
        LearnThroughTheIngest();
        int reads = _harness.Rows("enrichments").Count;
        string[] crops = [.. Directory.EnumerateFiles(_crops.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        Assert.True(reads >= StaticPlaces.MinTracks);
        Assert.NotEmpty(crops);
        DateTimeOffset now = B + TimeSpan.FromDays(31) + TimeSpan.FromHours(3);

        Assert.Equal(1, _places.AgeOut(now));
        Assert.Equal(0, _places.AgeOut(now));

        Assert.Empty(_places.Places("plates", Camera));
        Assert.Equal(reads, _harness.Rows("enrichments").Count);
        string[] after = [.. Directory.EnumerateFiles(_crops.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        Assert.Equal(crops, after);
    }

    private sealed class ReplyRunner(Func<Tier2Job, Tier2Reply> reply) : ITier2Runner
    {
        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) => Task.FromResult(reply(job));
    }

    private sealed class NoAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry)
        {
        }
    }
}
