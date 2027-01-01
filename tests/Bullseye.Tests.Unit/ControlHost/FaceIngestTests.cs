using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Google.Protobuf;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A person track's face jobs are queued, and a done job's face crops become enrichments, crop files, vectors and one
/// <c>server_analytics.face</c> event per track, named only against the people an admin enrolled and through the middle tier, on
/// a real log database, event store, settings and crop folder. Vectors are synthetic (<see cref="FakeFaceFamily.VectorOf"/>); crops are
/// placeholder bytes. No real face.
/// </summary>
public sealed class FaceIngestTests : IDisposable
{
    private const string Model = FakeFaceFamily.EmbedModel, Version = "1";
    private const int Ann = 10, Stranger = 20, Bob = 30;

    private static readonly DateTimeOffset B = LogsHarness.Start.AddMinutes(-30);

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.FaceIngestTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ObjectStore _objects;
    private readonly EnrichmentCropStore _crops;
    private readonly EnrichmentStore _enrichments;
    private readonly EmbeddingStore _embeddings;
    private readonly Tier2JobStore _jobs;
    private readonly AnalysisResultsIngest _ingest;
    private readonly Tier2Enqueuer _enqueuer;
    private readonly ListStore _lists;
    private readonly IdentityStore _people;
    private readonly FaceSampleStore _samples;
    private readonly FaceCalibrationStore _calibration;
    private readonly FaceIngest _faces;
    private bool _rulesOn;

    public FaceIngestTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { FaceRecognition = true, FaceMatchThreshold = 0.28 }).IsSaved);
        new CameraStore(_control, new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential), _harness.Time).Add(
            new CameraRecord("gate", "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _harness.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));
        _objects = new ObjectStore(_harness.Database, _harness.Time);
        _crops = new EnrichmentCropStore(_harness.Directory.Path, _harness.Loggers);
        _enrichments = new EnrichmentStore(_harness.Database, _harness.Time, _crops);
        _embeddings = new EmbeddingStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _enqueuer = new Tier2Enqueuer(registry.All, _jobs, _enrichments, _objects, _settings, _harness.Time, _harness.Loggers)
        {
            RulesOn = (_, _) => _rulesOn,
            ModuleSettles = (module, objectId) => module == "faces" ? _faces!.Settles(objectId) : null,
        };
        _ingest = new AnalysisResultsIngest(_objects, _harness.Open, new BestFrameStore(_harness.Directory.Path, _harness.Loggers), new FakeAiHost(),
            "0123456789abcdef", _harness.Time, _harness.Loggers, settings: _settings)
        {
            Tracks = _enqueuer,
        };
        _lists = new ListStore(_control, _harness.Time);
        _people = new IdentityStore(_control, _harness.Time);
        _samples = new FaceSampleStore(_control, "faces", _harness.Time, _crops, _harness.Database);
        _calibration = new FaceCalibrationStore(_control, _harness.Time);
        _faces = new FaceIngest(registry.Find("faces")!, new FaceSightingStore(_harness.Database, _crops), _enrichments, _embeddings,
            new FaceCropStore(_crops, "faces"), _objects, _harness.Events, _harness.Open, _settings, new FaceIndex(_samples), _people, _lists,
            _calibration, _harness.Time, _harness.Loggers);
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    [Fact]
    public void A_confirmed_person_on_a_camera_with_faces_on_gets_a_face_job()
    {
        Tier2QueuedJob job = ConfirmedPerson();

        Assert.Equal("faces", job.Module);
        Assert.Equal(Tier2Classes.Detection, job.Klass);
    }

    [Fact]
    public void Face_jobs_are_alert_class_where_a_face_rule_could_fire()
    {
        _rulesOn = true;

        Assert.Equal(Tier2Classes.Alert, ConfirmedPerson().Klass);
    }

    [Fact]
    public void A_person_s_second_pass_reads_its_best_moments_in_one_job()
    {
        Tier2QueuedJob first = ConfirmedPerson();
        _faces.Accept(first, Reply(first, Crop(Stranger)));
        _jobs.Complete(first.Id);

        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        // The body check meets the crops of one job only, so the moments are read together.
        Tier2QueuedJob second = Assert.Single(Jobs());
        Assert.True(second.Moments.Count >= 2);
    }

    /// <summary>The person's track ended, with three boxes inside the picture past the first pass's window.</summary>
    private static TrackChange EndedWithPath()
    {
        const int After = 1_810_000;
        TrackChange ended = Person("ended", end: B.AddSeconds(8));
        ended.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([
            (After + 1000, new Bullseye.Ai.Domain.Detection.Box(0.40f, 0.20f, 0.50f, 0.60f)),
            (After + 3000, new Bullseye.Ai.Domain.Detection.Box(0.30f, 0.20f, 0.45f, 0.70f)),
            (After + 4000, new Bullseye.Ai.Domain.Detection.Box(0.30f, 0.10f, 0.50f, 0.80f)),
        ]));
        return ended;
    }

    [Fact]
    public void The_middle_tier_setting_reaches_the_AI_host_as_a_value_it_reads()
    {
        Bullseye.Control.Domain.Modules.ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;

        IReadOnlyDictionary<string, string> sent = Bullseye.Control.Domain.Modules.ModuleSettingValues.For(faces, BuiltInDefaults.Settings);
        IReadOnlyDictionary<string, string> off = Bullseye.Control.Domain.Modules.ModuleSettingValues.For(faces,
            _settings.Resolve("gate").Settings with { FaceMiddleTier = MiddleTierMode.Off });

        Assert.True(Bullseye.Ai.Domain.Faces.FaceModule.MiddleTierOn(sent, 1920, 1080));
        Assert.False(Bullseye.Ai.Domain.Faces.FaceModule.MiddleTierOn(sent, 3840, 2160));
        Assert.False(Bullseye.Ai.Domain.Faces.FaceModule.MiddleTierOn(off, 1920, 1080));
    }

    [Fact]
    public void A_small_crop_at_the_threshold_does_not_skip_the_second_pass()
    {
        Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        // A small face scores above the threshold but names no one alone: the second pass may bring the middle tier its second crop.
        _faces.Accept(first, Reply(first, Near(Ann, 0.4) with { Small = true }));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        Assert.Single(Jobs());
    }

    [Fact]
    public void A_named_track_still_gets_its_second_pass_so_a_far_match_never_stops_the_near_read()
    {
        Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        _faces.Accept(first, Reply(first, Crop(Ann)));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        Assert.Single(Jobs());
    }

    [Fact]
    public void A_name_resting_on_two_crops_fit_to_be_samples_skips_the_second_pass()
    {
        Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        _faces.Accept(first, Reply(first, Crop(Ann) with { SizePx = 120 }, Crop(Ann) with { SizePx = 100 }));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        Assert.Empty(Jobs());
    }

    [Theory]
    [InlineData(70, 0.7)]
    [InlineData(120, 0.2)]
    public void A_name_whose_best_crop_is_under_80_px_or_the_sample_quality_still_gets_its_second_pass(int size, double quality)
    {
        // Two agreeing crops, but the best one could not be a sample: the near moment may still bring a better face.
        Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        _faces.Accept(first, Reply(first, Crop(Ann) with { SizePx = size, Quality = quality }, Crop(Ann) with { SizePx = size, Quality = quality }));
        Assert.Equal(FaceOutcome.Named, NamedOf(Assert.Single(FaceEvents())));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        Assert.Single(Jobs());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_name_read_from_old_footage_is_marked_quiet_on_a_list_or_not(bool onList)
    {
        // The mark is what keeps it from a filter that names the person, as from a list's.
        Enrol(Ann, "Ann", onList);
        Tier2QueuedJob job = ConfirmedPerson() with { Klass = Tier2Classes.Reindex };

        _faces.Accept(job, Reply(job, Crop(Ann), Crop(Ann)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(FaceOutcome.Named, NamedOf(face));
        Assert.Equal("true", face.Data.GetValueOrDefault(EnrichmentIngest.ListsQuietData));
    }

    [Fact]
    public async Task A_second_pass_that_names_another_person_rewrites_the_name_quietly()
    {
        (string ann, _) = Enrol(Ann, "Ann", onList: true);
        (string bob, _) = Enrol(Bob, "Bob", onList: true);
        using var seen = new FaceChanges(_harness.Bus);
        Tier2QueuedJob second = NamedThenSecondPass();

        _faces.Accept(second, Reply(second, Crop(Bob), Crop(Bob), Crop(Bob)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(bob, face.Data[FaceIngest.IdentityData]);
        Assert.Equal("true", face.Data[EnrichmentIngest.ListsQuietData]);
        EventChange[] changes = await seen.AtLeastAsync(2);
        Assert.Equal(ann, changes[0].Event.Data[FaceIngest.IdentityData]);
        Assert.False(changes[0].Quiet);
        Assert.All(changes[1..], change => Assert.True(change.Quiet));
    }

    [Fact]
    public async Task A_second_pass_that_outvotes_the_name_withdraws_it_quietly()
    {
        Enrol(Ann, "Ann", onList: true);
        using var seen = new FaceChanges(_harness.Bus);
        Tier2QueuedJob second = NamedThenSecondPass();

        _faces.Accept(second, Reply(second, Crop(Stranger), Crop(Stranger), Crop(Stranger)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey(FaceIngest.IdentityData));
        EventChange[] changes = await seen.AtLeastAsync(2);
        Assert.False(changes[0].Quiet);
        Assert.All(changes[1..], change => Assert.True(change.Quiet));
    }

    [Fact]
    public void An_unknown_face_seen_once_more_after_a_name_was_withdrawn_is_no_news()
    {
        // Someone was told that it is Ann. The withdrawal is quiet, and the same face again is not a new unknown one.
        Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob second = NamedThenSecondPass();
        _faces.Accept(second, Reply(second, Crop(Stranger), Crop(Stranger), Crop(Stranger)));
        _jobs.Complete(second.Id);
        BoxEvent withdrawn = Assert.Single(FaceEvents());
        Assert.Equal("true", withdrawn.Data[EnrichmentIngest.ListsQuietData]);

        Tier2QueuedJob third = _jobs.Enqueue(second.ObjectId, second.CameraId, second.Module, second.Klass, second.From, second.To, second.Moments);
        _faces.Accept(third, Reply(third, Crop(Stranger) with { Quality = 0.01 }));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(withdrawn.Data.OrderBy(pair => pair.Key, StringComparer.Ordinal), face.Data.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_corrected_name_that_a_later_look_says_again_is_told_once()
    {
        // The correction from Ann to Bob is quiet; a live look that says Bob again is news to whoever follows Bob, its crop no better than the best.
        Enrol(Ann, "Ann", onList: true);
        (string bob, _) = Enrol(Bob, "Bob", onList: true);
        using var seen = new FaceChanges(_harness.Bus);
        Tier2QueuedJob second = NamedThenSecondPass();
        _faces.Accept(second, Reply(second, Crop(Bob), Crop(Bob), Crop(Bob)));
        _jobs.Complete(second.Id);
        BoxEvent corrected = Assert.Single(FaceEvents());
        Assert.Equal((bob, "true"), (corrected.Data[FaceIngest.IdentityData], corrected.Data[EnrichmentIngest.ListsQuietData]));
        Assert.True((await seen.AtLeastAsync(2))[^1].Quiet);

        Tier2QueuedJob third = _jobs.Enqueue(second.ObjectId, second.CameraId, second.Module, second.Klass, second.From, second.To, second.Moments);
        _faces.Accept(third, Reply(third, Crop(Bob) with { Quality = 0.01 }));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey(EnrichmentIngest.ListsQuietData));
        Assert.Equal(corrected.Data[EnrichmentIngest.EnrichmentData], face.Data[EnrichmentIngest.EnrichmentData]);
        EventChange told = Assert.Single(await seen.AtLeastAsync(3), change => !change.Quiet && change.Event.Data.GetValueOrDefault(FaceIngest.IdentityData) == bob);
        Assert.False(told.Event.Data.ContainsKey(EnrichmentIngest.ListsQuietData));
    }

    /// <summary>A track whose first pass names Ann on one crop, ended, its second pass queued and claimed.</summary>
    private Tier2QueuedJob NamedThenSecondPass()
    {
        Tier2QueuedJob first = ConfirmedPerson();
        _faces.Accept(first, Reply(first, Crop(Ann)));
        Assert.Equal(FaceOutcome.Named, NamedOf(Assert.Single(FaceEvents())));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());
        return Assert.Single(Jobs());
    }

    private static FaceOutcome NamedOf(BoxEvent face) => face.Data.ContainsKey(FaceIngest.IdentityData) ? FaceOutcome.Named : FaceOutcome.Unknown;

    /// <summary>The face events' changes the bus carries, in order.</summary>
    private sealed class FaceChanges : IDisposable
    {
        private readonly List<EventChange> _changes = [];
        private readonly IDisposable _subscription;

        public FaceChanges(Bullseye.Control.Host.Events.EventBus bus)
        {
            _subscription = bus.Subscribe("face-changes", (change, _) =>
            {
                if (change.Event.Kind == "face")
                {
                    lock (_changes)
                    {
                        _changes.Add(change);
                    }
                }

                return ValueTask.CompletedTask;
            });
        }

        public async Task<EventChange[]> AtLeastAsync(int count)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                lock (_changes)
                {
                    if (_changes.Count >= count)
                    {
                        return [.. _changes];
                    }
                }

                await Task.Delay(20);
            }

            lock (_changes)
            {
                return [.. _changes];
            }
        }

        public void Dispose() => _subscription.Dispose();
    }

    [Theory]
    [InlineData(Tier2Classes.Reindex, "true")]
    [InlineData(Tier2Classes.Catchup, "true")]
    [InlineData(Tier2Classes.Detection, null)]
    public void Every_face_of_old_footage_is_marked_so_an_unknown_one_too(string klass, string? old)
    {
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job with { Klass = klass }, Reply(job, Crop(Ann)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal("true", face.Data[FaceIngest.UnknownData]);
        Assert.Equal(old, face.Data.GetValueOrDefault(EnrichmentIngest.ListsQuietData));
    }

    [Theory]
    [InlineData(Tier2Classes.Reindex)]
    [InlineData(Tier2Classes.Catchup)]
    public void A_face_read_from_old_footage_is_no_live_change_of_the_journal(string klass)
    {
        Tier2QueuedJob job = ConfirmedPerson();
        long before = _harness.Events.Changes().Last;

        // It makes the event of an unknown face; then the face is enrolled, and read again it is given its name.
        _faces.Accept(job with { Klass = klass }, Reply(job, Crop(Ann)));
        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Empty(_harness.Events.ChangedAfter(before, 100, live: true).Items);
        Assert.Equal(face.Id, Assert.Single(_harness.Events.ChangedAfter(before, 100, live: false).Items).Event.Id);
        long made = _harness.Events.Changes().Last;
        (string ann, _) = Enrol(Ann, "Ann", onList: false);
        _faces.Accept(job with { Klass = klass }, Reply(job, Crop(Ann)));

        Assert.Equal(ann, Assert.Single(FaceEvents()).Data[FaceIngest.IdentityData]);
        Assert.Empty(_harness.Events.ChangedAfter(before, 100, live: true).Items);
        Assert.Equal(face.Id, Assert.Single(_harness.Events.ChangedAfter(made, 100, live: false).Items).Event.Id);
    }

    [Fact]
    public void A_first_name_is_a_live_change_of_the_journal_and_a_name_overturned_is_not()
    {
        Enrol(Ann, "Ann", onList: false);
        long before = _harness.Events.Changes().Last;
        Tier2QueuedJob second = NamedThenSecondPass();
        string face = Assert.Single(FaceEvents()).Id;
        Assert.Contains(_harness.Events.ChangedAfter(before, 100, live: true).Items, item => item.Event.Id == face);
        long told = _harness.Events.Changes().Last;

        _faces.Accept(second, Reply(second, Crop(Stranger), Crop(Stranger), Crop(Stranger)));

        Assert.DoesNotContain(_harness.Events.ChangedAfter(told, 100, live: true).Items, item => item.Event.Id == face);
        Assert.Contains(_harness.Events.ChangedAfter(told, 100, live: false).Items, item => item.Event.Id == face);
    }

    [Fact]
    public void A_face_decided_after_its_person_was_deleted_names_no_one()
    {
        // PR 486 review: a job takes the gallery when it starts and decides later. Its gallery is read before the delete (an index over
        // a store the delete does not tell, as a job holding the gallery from its start), and it decides after the delete has returned.
        (string ann, _) = Enrol(Ann, "Ann", onList: true);
        var held = new FaceIndex(_samples);
        Assert.NotEmpty(held.Gallery());
        var faces = new FaceIngest(ModuleRegistry.Builtin().Find("faces")!, new FaceSightingStore(_harness.Database, _crops), _enrichments, _embeddings,
            new FaceCropStore(_crops, "faces"), _objects, _harness.Events, _harness.Open, _settings, held, _people, _lists, _calibration, _harness.Time,
            _harness.Loggers);
        var deletion = new IdentityDeletion("faces", "Face recognition", (AnalysisSources.ServerAnalytics, "face"), _control, _people,
            new FaceSampleStore(_control, "faces", _harness.Time, _crops, _harness.Database), new FaceSightingStore(_harness.Database, _crops, "faces"),
            _harness.Events, _harness.Bus, new NoAudit(), _harness.Time);
        Assert.True(deletion.Delete(ann, (action, description) => new Bullseye.Control.Host.Audit.AuditEntry(action, "done", "user", null, "admin", null, null, description, null)));
        Tier2QueuedJob job = ConfirmedPerson();

        faces.Accept(job, Reply(job, Crop(Ann)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey("name"));
        Assert.Equal("[]", face.Data[EnrichmentIngest.ListsData]);
        Assert.DoesNotContain(_enrichments.ForObject(job.ObjectId!, "faces"), row => row.SearchKey == ann);
    }

    private sealed class NoAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry)
        {
        }
    }

    [Fact]
    public void An_enrolled_person_above_threshold_is_named_with_method_face()
    {
        (string ann, string list) = Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Crop(Ann)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(ann, face.Data["identityId"]);
        Assert.Equal("Ann", face.Data["name"]);
        Assert.Equal(MiddleTier.FaceMethod, face.Data["method"]);
        Assert.Equal("likely", face.Data["word"]);
        Assert.Equal("1.000", face.Data["confidence"]);
        Assert.Equal([list], JsonSerializer.Deserialize<string[]>(face.Data[EnrichmentIngest.ListsData])!);
        Assert.False(face.Data.ContainsKey("suggestion"));

        // The crop is kept as an enrichment naming the person, its file, and its own vector.
        Bullseye.Control.Host.Store.Enrichment row = Assert.Single(_enrichments.ForObject(job.ObjectId!, "faces"));
        Assert.Equal(ann, row.SearchKey);
        Assert.NotNull(row.CropRef);
        Assert.NotNull(_crops.PathOf(row.CropRef!));
        Embedding vector = Assert.Single(_embeddings.ForOwner("object", job.ObjectId!, "face"));
        Assert.Equal(row.Id, vector.Id);
        Assert.Equal(Model, vector.Model);
    }

    [Fact]
    public void Once_calibrated_a_strong_match_is_called_high_and_a_near_one_likely()
    {
        Enrol(Ann, "Ann", onList: false);
        _calibration.Accept(0.28, 0.28, reviewed: 30, wrong: 5, "admin");
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Crop(Ann)));

        // 1.0 is well above the threshold and faces.high_margin.
        Assert.Equal("high", Assert.Single(FaceEvents()).Data["word"]);

        // A camera threshold of 0.99 puts the same 1.0 under the margin: likely.
        Assert.True(_settings.SaveCamera("gate", new SettingsLayer { FaceMatchThreshold = 0.99 }).IsSaved);
        Tier2QueuedJob second = ConfirmedPerson(track: 2);
        _faces.Accept(second, Reply(second, Crop(Ann)));
        Assert.Contains(FaceEvents(), face => face.Data.GetValueOrDefault("word") == "likely");
    }

    [Fact]
    public void A_face_below_threshold_stays_unknown()
    {
        Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Crop(Stranger)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey("suggestion"));
        Assert.Equal("[]", face.Data[EnrichmentIngest.ListsData]);
        Assert.Null(Assert.Single(_enrichments.ForObject(job.ObjectId!, "faces")).SearchKey);
    }

    [Fact]
    public void A_middle_tier_near_miss_is_a_suggestion_and_never_an_alert()
    {
        (string ann, _) = Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Near(Ann, 0.26), Near(Ann, 0.25)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey(EnrichmentIngest.ListIdentitiesData));
        Assert.Equal("[]", face.Data[EnrichmentIngest.ListsData]);
        JsonElement suggestion = JsonDocument.Parse(face.Data["suggestion"]).RootElement;
        Assert.Equal(ann, suggestion.GetProperty("identityId").GetString());
        Assert.Equal(MiddleTier.CropsAndBodyMethod, suggestion.GetProperty("method").GetString());

        // A suggestion names no one in the search key either: unknown-face retention and list matching see an unknown face.
        Assert.All(_enrichments.ForObject(job.ObjectId!, "faces"), row => Assert.Null(row.SearchKey));
    }

    [Fact]
    public void Small_crops_name_and_suggest_no_one_across_the_track()
    {
        Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob first = ConfirmedPerson();

        // Two jobs' small crops of one person, each body-linked in its own job and well above the threshold: still unknown.
        _faces.Accept(first, Reply(first, Near(Ann, 0.6) with { Small = true }, Near(Ann, 0.55) with { Small = true }));
        Tier2QueuedJob second = _jobs.Claim(_jobs.Enqueue(first.ObjectId!, first.CameraId, "faces", Tier2Classes.Detection, B.AddSeconds(5), B.AddSeconds(6)).Id)!;
        _faces.Accept(second, Reply(second, Near(Ann, 0.5) with { Small = true }));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey("suggestion"));
        Assert.Equal("[]", face.Data[EnrichmentIngest.ListsData]);
        // So no list's filter fires "Ann" from small crops, on any list she is on.
        Assert.False(face.Data.ContainsKey(EnrichmentIngest.ListIdentitiesData));
        Assert.All(_enrichments.ForObject(first.ObjectId!, "faces"), row => Assert.Null(row.SearchKey));
    }

    [Fact]
    public void A_face_under_the_recognition_floor_names_no_one_and_is_kept_as_unclear()
    {
        // A hat or the back of a head matched an enrolled person. Its crop is a perfect match, but too unclear to name.
        Enrol(Ann, "Ann", onList: true);
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Crop(Ann) with { Quality = 0.05 }, Near(Ann, 0.26) with { Quality = 0.04 }));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey("suggestion"));
        Assert.Equal("[]", face.Data[EnrichmentIngest.ListsData]);
        Assert.False(face.Data.ContainsKey(FaceIngest.UnknownData));
        Assert.Equal("true", face.Data[FaceIngest.UnclearData]);

        // Still stored, never deleted: the rows, their crops and their vectors, naming no one.
        Bullseye.Control.Host.Store.Enrichment[] rows = [.. _enrichments.ForObject(job.ObjectId!, "faces")];
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Null(row.SearchKey));
        Assert.All(rows, row => Assert.Equal(0d, row.Confidence));
        Assert.Equal(2, _embeddings.ForOwner("object", job.ObjectId!, "face").Count);
    }

    [Fact]
    public void A_clear_crop_names_the_track_beside_an_unclear_one()
    {
        (string ann, _) = Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob job = ConfirmedPerson();

        _faces.Accept(job, Reply(job, Crop(Stranger) with { Quality = 0.05 }, Crop(Ann) with { Quality = FaceClarity.LeastQuality }));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(ann, face.Data["identityId"]);
        Assert.False(face.Data.ContainsKey(FaceIngest.UnclearData));
    }

    [Fact]
    public void An_unclear_crop_at_the_threshold_does_not_skip_the_second_pass()
    {
        Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        _faces.Accept(first, Reply(first, Crop(Ann) with { Quality = 0.05 }));
        _jobs.Complete(first.Id);
        _harness.Time.Advance(TimeSpan.FromMinutes(1));
        Apply(EndedWithPath());

        Assert.Single(Jobs());
    }

    [Fact]
    public void A_middle_tier_set_on_without_the_reid_model_is_said_once_per_camera()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        Tier2Reply reply = Reply(job, Crop(Stranger));
        reply.Enrichments[0].ValueJson = """{"quality":0.7,"reid_missing":true}""";

        _faces.Accept(job, reply);
        _faces.Accept(job, reply);

        Assert.Single(_harness.Logs.Lines, line => line.Message.Contains("body re-ID model (reid) is not installed", StringComparison.Ordinal));
    }

    [Fact]
    public void Body_linked_crops_of_two_jobs_do_not_agree()
    {
        (string ann, _) = Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob first = ConfirmedPerson();

        // Each job's crop was linked only to its own job's body gallery: the name is a face's, not the middle tier's.
        _faces.Accept(first, Reply(first, Near(Ann, 0.4)));
        Tier2QueuedJob second = _jobs.Claim(_jobs.Enqueue(first.ObjectId!, first.CameraId, "faces", Tier2Classes.Detection, B.AddSeconds(5), B.AddSeconds(6)).Id)!;
        _faces.Accept(second, Reply(second, Near(Ann, 0.35)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.Equal(ann, face.Data["identityId"]);
        Assert.Equal(MiddleTier.FaceMethod, face.Data["method"]);
        Assert.Equal("0.400", face.Data["confidence"]);

        // Two large linked crops of one job do agree.
        Tier2QueuedJob third = _jobs.Claim(_jobs.Enqueue(first.ObjectId!, first.CameraId, "faces", Tier2Classes.Detection, B.AddSeconds(7), B.AddSeconds(8)).Id)!;
        _faces.Accept(third, Reply(third, Near(Ann, 0.45), Near(Ann, 0.42)));
        Assert.Equal(MiddleTier.CropsAndBodyMethod, Assert.Single(FaceEvents()).Data["method"]);
    }

    [Fact]
    public void A_camera_override_of_match_threshold_wins()
    {
        Enrol(Ann, "Ann", onList: false);
        SettingsSaveResult saved = _settings.SaveCamera("gate", new SettingsLayer { FaceMatchThreshold = 0.6 });
        Assert.True(saved.IsSaved, string.Join("; ", saved.Problems.Select(problem => problem.ToString())));
        Tier2QueuedJob job = ConfirmedPerson();

        // 0.5 names her at the global 0.28, but not at the camera's 0.6 (nor suggests: below 0.55).
        _faces.Accept(job, Reply(job, Near(Ann, 0.5)));

        BoxEvent face = Assert.Single(FaceEvents());
        Assert.False(face.Data.ContainsKey("identityId"));
        Assert.False(face.Data.ContainsKey("suggestion"));
    }

    [Fact]
    public void No_identity_is_ever_matched_that_no_admin_enrolled()
    {
        // A person record with no gallery, and an earlier sighting's vector of the same face, name no one: only samples are matched.
        _people.Create("faces", "person", "Nobody enrolled", "admin");
        Tier2QueuedJob earlier = ConfirmedPerson(track: 1);
        _faces.Accept(earlier, Reply(earlier, Crop(Stranger)));
        Tier2QueuedJob later = ConfirmedPerson(track: 2);

        _faces.Accept(later, Reply(later, Crop(Stranger)));

        Assert.All(FaceEvents(), face => Assert.False(face.Data.ContainsKey("identityId") || face.Data.ContainsKey("suggestion")));
        Assert.Equal(2, _embeddings.ForOwner("object", earlier.ObjectId!, "face").Count + _embeddings.ForOwner("object", later.ObjectId!, "face").Count);
    }

    [Fact]
    public void A_person_enrolled_after_a_sighting_is_matched_from_the_next_one()
    {
        Tier2QueuedJob before = ConfirmedPerson(track: 1);
        _faces.Accept(before, Reply(before, Crop(Ann)));
        Assert.False(Assert.Single(FaceEvents()).Data.ContainsKey("identityId"));

        (string ann, _) = Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob after = ConfirmedPerson(track: 2);
        _faces.Accept(after, Reply(after, Crop(Ann)));

        Assert.Single(FaceEvents(), face => face.Data.GetValueOrDefault("identityId") == ann);
    }

    [Fact]
    public void Each_outcome_writes_what_the_face_conditions_read_and_a_re_decide_to_a_name_clears_unknown_face()
    {
        // Identity_match reads identityId with its word, unknown_face reads unknownFace; a suggestion is unknown.
        (string ann, _) = Enrol(Ann, "Ann", onList: false);
        Tier2QueuedJob unknownJob = ConfirmedPerson(track: 1);
        _faces.Accept(unknownJob, Reply(unknownJob, Crop(Stranger)));
        _jobs.Complete(unknownJob.Id);
        Tier2QueuedJob suggestedJob = ConfirmedPerson(track: 2);
        _faces.Accept(suggestedJob, Reply(suggestedJob, Near(Ann, 0.26), Near(Ann, 0.25)));
        _jobs.Complete(suggestedJob.Id);
        Tier2QueuedJob namedJob = ConfirmedPerson(track: 3);
        _faces.Accept(namedJob, Reply(namedJob, Crop(Ann)));
        _jobs.Complete(namedJob.Id);

        BoxEvent Of(Tier2QueuedJob job) => FaceEvents().Single(face => face.Data[EnrichmentIngest.ObjectData] == job.ObjectId);
        Assert.Equal("true", Of(unknownJob).Data[Bullseye.Control.Domain.Filters.UnknownFaceCondition.DataKey]);
        Assert.False(Of(unknownJob).Data.ContainsKey("identityId"));
        Assert.Equal("true", Of(suggestedJob).Data[Bullseye.Control.Domain.Filters.UnknownFaceCondition.DataKey]);
        Assert.True(Of(suggestedJob).Data.ContainsKey("suggestion"));
        Assert.False(Of(namedJob).Data.ContainsKey(Bullseye.Control.Domain.Filters.UnknownFaceCondition.DataKey));
        Assert.Equal(ann, Of(namedJob).Data["identityId"]);
        Assert.Equal("likely", Of(namedJob).Data["word"]);

        // The stranger is enrolled, and the unknown track decided again (FaceIngest.cs, the unknownFace branch): it names them now, and
        // unknownFace is gone from its event, not left beside the name.
        Identity stranger = _people.Create("faces", "person", "Stranger", "admin");
        Assert.NotNull(_samples.Add(stranger.Id, "faces_gallery/" + stranger.Id + "/2026-11-24/s1.jpg", "upload", null, 0.9, Model, Version,
            FakeFaceFamily.VectorOf(Stranger), "admin"));
        _faces.Redecide(unknownJob.ObjectId!);

        BoxEvent renamed = Of(unknownJob);
        Assert.Equal(stranger.Id, renamed.Data["identityId"]);
        Assert.False(renamed.Data.ContainsKey(Bullseye.Control.Domain.Filters.UnknownFaceCondition.DataKey));
    }

    [Fact]
    public void A_job_tried_again_stores_nothing_twice()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        Tier2Reply reply = Reply(job, Crop(Stranger), Crop(Stranger + 1));

        _faces.Accept(job, reply);
        _faces.Accept(job, reply);

        Assert.Equal(2, _enrichments.ForObject(job.ObjectId!, "faces").Count);
        Assert.Equal(2, _embeddings.ForOwner("object", job.ObjectId!, "face").Count);
        Assert.Single(FaceEvents());
    }

    [Fact]
    public void A_face_vector_is_never_stored_from_an_answer_without_one()
    {
        Tier2QueuedJob job = ConfirmedPerson();
        Tier2Reply reply = Reply(job, Crop(Ann));
        reply.Enrichments[0].Vector.Clear();

        _faces.Accept(job, reply);

        Assert.Empty(_enrichments.ForObject(job.ObjectId!, "faces"));
        Assert.Empty(FaceEvents());
    }

    /// <summary>A synthetic person enrolled with one sample of their vector, on a list when asked: their id and the list's (or empty).</summary>
    private (string Identity, string List) Enrol(int face, string name, bool onList)
    {
        Identity person = _people.Create("faces", "person", name, "admin");
        Assert.NotNull(_samples.Add(person.Id, "faces_gallery/" + person.Id + "/2026-11-24/s1.jpg", "upload", null, 0.9, Model, Version,
            FakeFaceFamily.VectorOf(face), "admin"));
        if (!onList)
        {
            return (person.Id, string.Empty);
        }

        IdentityList list = _lists.Create("faces", name + " watch")!;
        Assert.True(_lists.AddMember("faces", list.Id, person.Id, "admin"));
        return (person.Id, list.Id);
    }

    private void Apply(TrackChange change)
    {
        _ingest.Apply(new AnalysisResult { Track = change });
        _enqueuer.ProcessPending();
    }

    private static TrackChange Person(string phase, DateTimeOffset? end = null, int track = 1) =>
        AnalysisResultsIngestTests.Track(phase, trackId: $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:{track}", label: DetectorLabels.Person, start: B,
            end: end, jpeg: [0xFF, 0xD8, 1]);

    private Tier2QueuedJob ConfirmedPerson(int track = 1)
    {
        Apply(Person("confirmed", track: track));
        return Assert.Single(Jobs());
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

    private BoxEvent[] FaceEvents() =>
        [.. _harness.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 100)).Where(e => e.Kind == "face")];

    /// <summary>A crop of the synthetic face <paramref name="face"/>: its own vector, cosine 1 to its sample.</summary>
    private static SentCrop Crop(int face) => new(FakeFaceFamily.VectorOf(face));

    /// <summary>A crop at <paramref name="cosine"/> to the synthetic face <paramref name="face"/>, body-linked in its job.</summary>
    private static SentCrop Near(int face, double cosine)
    {
        float[] axis = FakeFaceFamily.VectorOf(face);
        float[] other = FakeFaceFamily.VectorOf(face + 100);
        double along = axis.Zip(other, (a, b) => (double)a * b).Sum();
        double[] apart = [.. other.Select((value, i) => value - (along * axis[i]))];
        double length = Math.Sqrt(apart.Sum(value => value * value));
        double rest = Math.Sqrt(1 - (cosine * cosine));
        return new SentCrop([.. axis.Select((value, i) => (float)((cosine * value) + (rest * apart[i] / length)))]) { Body = 0.8, BodyLinked = true };
    }

    private static Tier2Reply Reply(Tier2QueuedJob job, params SentCrop[] crops)
    {
        var reply = new Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1, StreamRead = "main" };
        byte n = 2;
        foreach (SentCrop crop in crops)
        {
            var value = new Dictionary<string, object?>
            {
                ["box"] = new[] { 10, 10, 40, 40 },
                ["quality"] = crop.Quality,
                ["size_px"] = crop.Small ? 24 : crop.SizePx,
                ["detector"] = "fake-face-detect",
            };
            if (crop.Small)
            {
                value["small"] = true;
            }

            if (crop.Body is { } body)
            {
                value["middle_tier"] = true;
                value["body"] = body;
                value["body_linked"] = crop.BodyLinked;
            }

            var enrichment = new Bullseye.Contracts.Ai.Enrichment
            {
                Kind = "face",
                Model = Model,
                ModelVersion = Version,
                ValueJson = JsonSerializer.Serialize(value),
                Confidence = 0.9,
                CropJpeg = ByteString.CopyFrom([0xFF, 0xD8, n++]),
                AtUnixMs = B.AddSeconds(1).ToUnixTimeMilliseconds(),
                CropWindow = { 0.5f, 0.2f, 0.05f, 0.1f },
                VectorModel = Model,
                VectorModelVersion = Version,
            };
            enrichment.Vector.AddRange(crop.Vector);
            reply.Enrichments.Add(enrichment);
        }

        return reply;
    }

    private sealed record SentCrop(float[] Vector)
    {
        public bool Small { get; init; }

        public double Quality { get; init; } = 0.7;

        public int SizePx { get; init; } = 60;

        public double? Body { get; init; }

        public bool BodyLinked { get; init; }
    }
}
