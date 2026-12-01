using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;
using WireEnrichment = Bullseye.Contracts.Ai.Enrichment;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The automatic catch-up, on a real log and control database, queue, dispatcher, read grants and ingest; the worker and the
/// media core are fakes: what the model in use has not described is found and queued last, read from whichever stream still has it, and
/// what cannot be done is marked and counted rather than tried for ever.
/// </summary>
public sealed class CatchUpTests : IDisposable
{
    private const string Camera = "gate";
    private const string Model = "siglip2-b16-224";
    private const string Version = "2";

    private static readonly DateTimeOffset Now = LogsHarness.Start;
    private static readonly DateTimeOffset Hour = DateTimeOffset.FromUnixTimeMilliseconds(CatchUpStore.HourOf(Now)).AddHours(-3);
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.CatchUpTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly ModuleManifest _manifest;
    private readonly string _module;
    private readonly EmbeddingStore _embeddings;
    private readonly SceneStore _scenes;
    private readonly Tier2JobStore _jobs;
    private readonly CatchUpStore _store;
    private readonly FakeMediaCore _media = new();
    private readonly Runner _runner = new();
    private readonly AppearanceIngest _appearance;
    private readonly ReadGrants _grants;
    private CatchUpSweep _sweep;
    private readonly Tier2Dispatcher _dispatcher;
    private bool _moduleOn = true;
    private (string Model, string Version)? _inUse = (Model, Version);
    private TimeSpan _kept = TimeSpan.Zero;

    public CatchUpTests()
    {
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _manifest = registry.All.Single(module => module.Tier2 is { CatchUp: true });
        _module = _manifest.Id;
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC", SmartSearch = true, SmartSearchMinConfidence = 0.5, SmartSearchSceneInterval = TimeSpan.Zero }).IsSaved);
        _embeddings = new EmbeddingStore(_logs.Database, _logs.Time);
        _scenes = new SceneStore(_logs.Database, _logs.Time, _module);
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _store = new CatchUpStore(_logs.Database, _logs.Time);
        _appearance = new AppearanceIngest(_manifest, new EnrichmentStore(_logs.Database, _logs.Time), new ObjectStore(_logs.Database, _logs.Time), _logs.Open, _settings, _logs.Time, _logs.Loggers)
        {
            Scenes = _scenes,
            Embeddings = _embeddings,
        };
        string keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        _grants = new ReadGrants(keys, _logs.Time, new NoAudit(), _meter);
        _sweep = NewSweep();
        _dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media)
        {
            Results = [_appearance],
            CatchUp = _sweep,
            SubFallback = module => module == _module,
        };
        Footage(main: [(Hour.AddHours(-1), Now)], sub: [(Hour.AddHours(-1), Now)]);
    }

    public void Dispose()
    {
        _sweep.Dispose();
        _dispatcher.Dispose();
        _appearance.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public async Task Tracks_without_a_vector_of_the_model_in_use_are_queued_last_newest_hour_first()
    {
        string older = Track(Hour.AddMinutes(10));
        string newer = Track(Hour.AddHours(1).AddMinutes(10));
        Track(Hour.AddHours(1).AddMinutes(20), vectorVersion: Version);

        await _sweep.ScanNowAsync(default);

        Tier2QueuedJob[] queued = Claimed();
        Assert.Equal([newer, older], queued.Select(job => job.ObjectId));
        Assert.All(queued, job => Assert.Equal(Tier2Classes.Catchup, job.Klass));
    }

    [Fact]
    public async Task A_weak_or_open_track_another_label_and_one_just_ended_are_left_alone()
    {
        Track(Hour.AddMinutes(1), weak: true);
        Track(Hour.AddMinutes(2), label: "bird");
        Track(Hour.AddMinutes(3), ended: false);
        Track(Now.AddMinutes(-5));

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
    }

    [Fact]
    public async Task A_camera_with_the_module_off_gets_nothing_and_counts_nothing()
    {
        Track(Hour.AddMinutes(10));
        _moduleOn = false;

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Empty(Status());
    }

    [Fact]
    public async Task The_queue_is_topped_up_in_small_amounts_and_never_twice_for_one_track()
    {
        for (int i = 0; i < CatchUpSweep.QueueTarget + 20; i++)
        {
            Track(Hour.AddSeconds(i * 10));
        }

        await _sweep.ScanNowAsync(default);
        await _sweep.ScanNowAsync(default);

        Assert.Equal(CatchUpSweep.QueueTarget, _jobs.CountOf(_module, Tier2Classes.Catchup));
    }

    [Fact]
    public async Task A_restart_goes_on_from_what_is_stored()
    {
        string first = Track(Hour.AddMinutes(10));
        await _sweep.ScanNowAsync(default);
        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();
        string second = Track(Hour.AddMinutes(20));

        _sweep.Dispose();
        _sweep = NewSweep();
        await _sweep.ScanNowAsync(default);

        Assert.NotEmpty(_embeddings.ForOwner("object", first));
        Assert.Equal([second], Claimed().Select(job => job.ObjectId));
    }

    [Fact]
    public async Task A_catch_up_answer_replaces_the_old_models_vectors()
    {
        string id = Track(Hour.AddMinutes(10), vectorVersion: "1");

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal([Version], _embeddings.ForOwner("object", id).Select(vector => vector.ModelVersion));
        await _sweep.ScanNowAsync(default);
        Assert.Empty(Status());
    }

    [Fact]
    public async Task A_track_neither_stream_has_footage_for_is_marked_counted_and_never_reaches_the_worker()
    {
        string id = Track(Hour.AddMinutes(10));
        Footage(main: [(Hour.AddHours(1), Now)], sub: [(Hour.AddHours(1), Now)]);

        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        CatchUpStatus status = Assert.Single(Status());
        Assert.Equal((0, 1), (status.Objects, status.NoFootage));
        Assert.Empty(_runner.Ran);
        Assert.Empty(_embeddings.ForOwner("object", id));
    }

    [Fact]
    public async Task After_a_failed_look_at_the_footage_no_track_is_called_gone()
    {
        Track(Hour.AddMinutes(10));
        _media.Coverage = _ => throw new Bullseye.Control.Host.Media.MediaUnavailableException();

        await _sweep.ScanNowAsync(default);

        Assert.True(_jobs.Any());
        Assert.DoesNotContain(Status(), status => status.NoFootage > 0);
    }

    [Fact]
    public async Task A_job_that_keeps_failing_is_not_queued_again_until_its_wait_is_over()
    {
        Track(Hour.AddMinutes(10));
        _runner.State = "failed";
        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        Assert.Equal(Tier2JobStore.MaxAttempts, _runner.Ran.Count);

        await _sweep.ScanNowAsync(default);
        Assert.False(_jobs.Any());
        Assert.Equal(1, Assert.Single(Status()).Failed);

        _logs.Time.Advance(CatchUpSweep.RetryFailed + TimeSpan.FromMinutes(1));
        Footage(main: [(Hour.AddHours(-1), _logs.Time.GetUtcNow())], sub: []);
        await _sweep.ScanNowAsync(default);
        Assert.True(_jobs.Any());
    }

    [Fact]
    public async Task A_track_read_with_nothing_to_say_is_counted_and_waits()
    {
        Track(Hour.AddMinutes(10));
        _runner.Empty = true;
        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Single(_runner.Ran);
        Assert.Equal(1, Assert.Single(Status()).Failed);
    }

    [Fact]
    public async Task An_answer_of_another_model_does_not_count_as_described()
    {
        Track(Hour.AddMinutes(10));
        _runner.AnswerVersion = "old";
        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Equal(1, Assert.Single(Status()).Failed);
    }

    [Fact]
    public async Task An_empty_answer_leaves_what_the_track_had()
    {
        string id = Track(Hour.AddMinutes(10), vectorVersion: "1");
        _runner.Empty = true;

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal(["1"], _embeddings.ForOwner("object", id).Select(vector => vector.ModelVersion));
    }

    [Fact]
    public async Task A_sub_read_never_replaces_what_the_main_stream_gave_this_model()
    {
        string id = Track(Hour.AddMinutes(10), vectorVersion: Version);
        Footage(main: [], sub: [(Hour.AddHours(-1), Now)]);
        _jobs.Enqueue(id, Camera, _module, Tier2Classes.Reindex, Hour.AddMinutes(10), Hour.AddMinutes(10).AddMilliseconds(1), [Hour.AddMinutes(10)]);
        string before = Assert.Single(_embeddings.ForOwner("object", id)).Id;

        await DrainAsync();

        Assert.Equal(Tier2ReadWindows.Sub, Assert.Single(_runner.Ran).ReadStream);
        Assert.Equal(before, Assert.Single(_embeddings.ForOwner("object", id)).Id);
    }

    [Fact]
    public async Task After_a_model_change_a_sub_read_keeps_the_main_rows_of_the_old_model_beside_its_own()
    {
        string id = Track(Hour.AddMinutes(10), vectorVersion: "1");
        Footage(main: [], sub: [(Hour.AddHours(-1), Now)]);

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal(["1", Version], _embeddings.ForOwner("object", id).Select(vector => vector.ModelVersion).Order());
    }

    [Fact]
    public async Task A_sub_read_scene_leaves_a_main_scene_of_any_model_in_its_slot()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [], sub: [(Hour, Hour.AddHours(1))]);
        Scene old = OldScene(Hour.AddMinutes(1), "1", stream: null);
        OldScene(Hour.AddHours(2), Version, stream: null); // the camera's live scene: the slot ends before it

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.NotNull(_scenes.Find(old.Id));
    }

    [Fact]
    public async Task A_sub_read_scene_replaces_an_older_sub_scene_of_its_slot()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [], sub: [(Hour, Hour.AddHours(1))]);
        Scene old = OldScene(Hour.AddMinutes(1), "1", stream: Tier2ReadWindows.Sub);
        OldScene(Hour.AddHours(2), Version, stream: null); // the camera's live scene: the slot ends before it

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Null(_scenes.Find(old.Id));
    }

    private Scene OldScene(DateTimeOffset at, string version, string? stream)
    {
        var scene = new Scene(_scenes.NewId(), Camera, at, at.AddSeconds(1), SceneTriggers.Interval, null, string.Empty, 1, Model, version, at);
        Assert.True(_scenes.Add(scene, new float[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, stream));
        return scene;
    }

    [Fact]
    public async Task With_main_holding_some_of_the_moments_the_job_reads_main()
    {
        Footage(main: [(Hour, Hour.AddSeconds(30))], sub: [(Hour, Now)]);
        DateTimeOffset[] moments = [Hour.AddSeconds(10), Hour.AddSeconds(40), Hour.AddSeconds(50)];
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Reindex, moments[0], moments[^1].AddMilliseconds(1), moments);

        await DrainAsync();

        Assert.Equal(string.Empty, Assert.Single(_runner.Ran).ReadStream);
    }

    [Fact]
    public async Task A_track_read_from_the_sub_stream_is_read_again_from_main_when_main_holds_it()
    {
        string id = Track(Hour.AddMinutes(10));
        Footage(main: [], sub: [(Hour.AddHours(-1), Now)]);
        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        Assert.Equal(Tier2ReadWindows.Sub, StreamOf(id));

        Footage(main: [(Hour.AddHours(-1), Now)], sub: [(Hour.AddHours(-1), Now)]);
        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal(Tier2ReadWindows.Main, StreamOf(id));
        await _sweep.ScanNowAsync(default);
        Assert.False(_jobs.Any());
    }

    [Fact]
    public async Task Caught_up_a_pass_asks_the_media_core_nothing_until_a_look_is_due()
    {
        Track(Hour.AddMinutes(10), vectorVersion: Version);
        int asked = 0;
        Func<MediaWire.CoverageRequest, MediaWire.CoverageReply> coverage = _media.Coverage;
        _media.Coverage = request =>
        {
            asked++;
            return coverage(request);
        };

        await _sweep.PassAsync(default);
        await _sweep.PassAsync(default);
        await _sweep.PassAsync(default);

        Assert.Equal(1, asked);
        Assert.False(_jobs.Any());
        Assert.Empty(Status());
    }

    [Fact]
    public async Task One_scene_does_not_make_a_whole_hour_described()
    {
        Interval(TimeSpan.FromMinutes(20));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);
        Assert.True(_scenes.Add(new Scene(_scenes.NewId(), Camera, Hour, Hour.AddSeconds(1), SceneTriggers.Interval, null, string.Empty, 1, Model, Version, Hour), new float[8] { 1, 0, 0, 0, 0, 0, 0, 0 }));

        await _sweep.ScanNowAsync(default);

        Assert.Equal([Hour.AddMinutes(20), Hour.AddMinutes(40)], Claimed().Select(job => job.Moments.Single()));
    }

    [Fact]
    public async Task What_was_given_up_on_is_not_called_not_described_yet()
    {
        Track(Hour.AddMinutes(10));
        Footage(main: [], sub: []);
        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        await _sweep.ScanNowAsync(default);

        Assert.Empty(_store.NotDescribed(_module, Model, Version, [Camera], Hour.AddHours(-1), Now));
    }

    [Fact]
    public async Task Hours_past_the_days_vectors_are_kept_are_not_listed()
    {
        _kept = TimeSpan.FromHours(1);
        Track(Hour.AddMinutes(10));

        await _sweep.ScanNowAsync(default);

        Assert.Empty(_store.NotDescribed(_module, Model, Version, [Camera], Hour.AddHours(-1), Now));
        Assert.False(_jobs.Any());
    }

    [Fact]
    public async Task A_new_model_is_owed_what_was_given_up_on_for_the_old_one()
    {
        Track(Hour.AddMinutes(10));
        _runner.Empty = true;
        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        _inUse = (Model, "3");
        await _sweep.ScanNowAsync(default);

        Assert.True(_jobs.Any());
    }

    [Fact]
    public async Task With_the_main_stream_gone_the_job_reads_the_sub_stream_and_says_so()
    {
        string id = Track(Hour.AddMinutes(10));
        Footage(main: [(Hour.AddHours(1), Now)], sub: [(Hour.AddHours(-1), Now)]);

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Tier2Job sent = Assert.Single(_runner.Ran);
        Assert.Equal(Tier2ReadWindows.Sub, sent.ReadStream);
        Assert.Equal(0, sent.SubToMainOffsetMs);
        Assert.Equal(0, sent.WidenMs);
        var verifier = new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(Path.Combine(_logs.Directory.Path, "keys")), _logs.Time);
        Assert.True(verifier.TryRead(sent.ReadGrant, out ReadGrant? grant));
        DateTimeOffset moment = DateTimeOffset.FromUnixTimeMilliseconds(sent.MomentsUnixMs[0]);
        Assert.True(grant.Covers(Camera, ReadGrant.Sub, moment, moment.AddMilliseconds(1)));
        Assert.False(grant.Covers(Camera, ReadGrant.Main, moment, moment.AddMilliseconds(1)));
        Assert.Equal(Tier2ReadWindows.Sub, StreamOf(id));
    }

    [Fact]
    public async Task With_the_main_stream_there_the_job_reads_it()
    {
        string id = Track(Hour.AddMinutes(10));

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal(string.Empty, Assert.Single(_runner.Ran).ReadStream);
        Assert.Equal(Tier2ReadWindows.Main, StreamOf(id));
    }

    [Fact]
    public async Task A_main_read_that_finds_nothing_tries_the_sub_stream_before_giving_up()
    {
        string id = Track(Hour.AddMinutes(10));
        _runner.MainHasNothing = true;

        await _sweep.ScanNowAsync(default);
        await DrainAsync();

        Assert.Equal([string.Empty, Tier2ReadWindows.Sub], _runner.Ran.Select(job => job.ReadStream));
        Assert.Equal(Tier2ReadWindows.Sub, StreamOf(id));
    }

    [Fact]
    public async Task A_module_that_takes_no_sub_stream_reads_the_main_one_whatever_is_missing()
    {
        using var dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media) { Results = [_appearance] };
        Footage(main: [], sub: [(Hour.AddHours(-1), Now)]);
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Reindex, Hour, Hour.AddMilliseconds(1), [Hour]);

        await dispatcher.PassAsync(default);
        await dispatcher.IdleAsync();

        Assert.Equal(string.Empty, Assert.Single(_runner.Ran).ReadStream);
    }

    [Fact]
    public async Task A_live_job_is_never_sent_to_the_sub_stream_while_its_footage_is_being_written()
    {
        Footage(main: [(Hour, Now.AddMinutes(-1))], sub: [(Hour, Now)]);
        DateTimeOffset moment = Now.AddSeconds(-30);
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Detection, moment, moment.AddMilliseconds(1), [moment]);

        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();

        Assert.Equal(string.Empty, Assert.Single(_runner.Ran).ReadStream);
    }

    [Fact]
    public async Task An_hour_with_footage_and_no_scene_of_the_model_has_its_moments_read_in_time_order()
    {
        Interval(TimeSpan.FromMinutes(20));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);

        await _sweep.ScanNowAsync(default);

        Assert.Equal([Hour, Hour.AddMinutes(20), Hour.AddMinutes(40)], Claimed().Select(job => job.Moments.Single()));
        Assert.Equal(1, Assert.Single(Status()).Hours);
    }

    [Fact]
    public async Task An_hour_with_a_scene_of_the_model_or_no_footage_is_not_walked()
    {
        Interval(TimeSpan.FromMinutes(20));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);
        Assert.True(_scenes.Add(new Scene(_scenes.NewId(), Camera, Hour.AddMinutes(1), Hour.AddMinutes(59), SceneTriggers.Interval, null, string.Empty, 1, Model, Version, Hour), new float[8] { 1, 0, 0, 0, 0, 0, 0, 0 }));

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Empty(Status());
    }

    [Fact]
    public async Task A_walked_hour_is_done_once_its_scenes_are_stored()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);

        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        Assert.Equal(2, _runner.Ran.Count);

        _logs.Time.Advance(CatchUpSweep.ScanEvery);
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);
        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Empty(Status());
    }

    [Fact]
    public async Task An_hour_whose_every_moment_has_no_footage_is_marked_and_left()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);
        _runner.State = "no_footage";
        _runner.Reason = "empty";

        await _sweep.ScanNowAsync(default);
        await DrainAsync();
        int asked = _runner.Ran.Count;
        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Equal(asked, _runner.Ran.Count);
        Assert.Equal(1, Assert.Single(Status()).NoFootage);
    }

    [Fact]
    public async Task An_hour_is_not_walked_again_while_its_moments_still_wait()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [(Hour, Hour.AddHours(1))], sub: []);
        await _sweep.ScanNowAsync(default);
        int queued = _jobs.CountOf(_module, Tier2Classes.Catchup);

        _logs.Time.Advance(CatchUpSweep.RetryQueued + TimeSpan.FromMinutes(1));
        await _sweep.ScanNowAsync(default);

        Assert.Equal(queued, _jobs.CountOf(_module, Tier2Classes.Catchup));
    }

    [Fact]
    public async Task With_the_footage_not_known_an_hour_is_left_as_it_is()
    {
        Interval(TimeSpan.FromMinutes(30));
        _store.SaveHours(_module, Camera, Model, Version, Hour.AddHours(-1), Hour, new Dictionary<long, CatchUpHourFacts> { [Hour.ToUnixTimeMilliseconds()] = new(0, 0, 2, 2) }, scenesKnown: true);
        _media.Coverage = _ => new MediaWire.CoverageReply();

        await _sweep.ScanNowAsync(default);

        Assert.False(_jobs.Any());
        Assert.Equal((1, 0), (Assert.Single(Status()).Hours, Assert.Single(Status()).NoFootage));
    }

    [Fact]
    public void The_catch_up_gives_way_to_live_work_and_goes_before_a_reindex()
    {
        // No share of an hourly cap keeps room for live work any more; the order does, and the AI host's pace. Catch-up is recent
        // work the user notices, so a long re-index never holds it back.
        var catchUp = new Tier2Candidate("c", Camera, _module, Tier2Classes.Catchup, Now.AddHours(-1));
        var live = new Tier2Candidate("d", Camera, _module, Tier2Classes.Detection, Now);
        var reindex = new Tier2Candidate("r", Camera, _module, Tier2Classes.Reindex, Now.AddHours(-2));

        Assert.Equal("d", Tier2Scheduler.Next([catchUp, live], new HashSet<string>(), _ => TimeSpan.Zero)!.Id);
        Assert.Equal("c", Tier2Scheduler.Next([catchUp, reindex], new HashSet<string>(), _ => TimeSpan.Zero)!.Id);
    }

    [Fact]
    public void Catch_up_scene_jobs_are_not_the_cameras_live_moment()
    {
        _jobs.Enqueue(null, Camera, _module, Tier2Classes.Catchup, Hour, Hour.AddMilliseconds(1), [Hour]);

        Assert.Null(_jobs.LatestLiveScene(Camera, _module));
    }

    [Fact]
    public async Task Hours_not_described_come_from_the_summary_of_the_stored_rows()
    {
        Interval(TimeSpan.FromMinutes(30));
        Footage(main: [(Hour.AddHours(1), Hour.AddHours(2))], sub: []);
        Track(Hour.AddMinutes(1), vectorVersion: "1");
        Track(Hour.AddHours(2).AddMinutes(1), vectorVersion: Version);
        Track(Hour.AddHours(2).AddMinutes(2), vectorVersion: Version);
        Track(Hour.AddHours(2).AddMinutes(3));

        await _sweep.ScanNowAsync(default);

        // One of three undescribed is not the hour's story; all of them, or footage with no scene, is.
        Assert.Equal(
            [(Camera, Hour.ToUnixTimeMilliseconds()), (Camera, Hour.AddHours(1).ToUnixTimeMilliseconds())],
            _store.NotDescribed(_module, Model, Version, [Camera, "yard"], Hour.AddHours(-1), Now).OrderBy(each => each.Hour));
        Assert.Empty(_store.NotDescribed(_module, Model, Version, ["yard"], Hour.AddHours(-1), Now));
        Assert.Equal([(Camera, Hour.AddHours(1).ToUnixTimeMilliseconds())], _store.NotDescribed(_module, Model, Version, [Camera], Hour.AddHours(1), Hour.AddHours(1).AddMinutes(5)));
    }

    [Fact]
    public void A_quiet_enrichment_is_never_read_by_the_rules()
    {
        BoxEvent quiet = Event(EventEnrichment.Json(new Dictionary<string, string>(), new Dictionary<string, double>(), [], 0, 1, quiet: true));
        BoxEvent live = Event(EventEnrichment.Json(new Dictionary<string, string>(), new Dictionary<string, double>(), [], 0, 1));

        Assert.False(EventRules.Reads(new EventChange(quiet, EventPhase.Updated) { Enrichment = true }));
        Assert.True(EventRules.Reads(new EventChange(live, EventPhase.Updated) { Enrichment = true }));
        Assert.True(EventRules.Reads(new EventChange(quiet, EventPhase.Updated)));
        Assert.False(EventRules.Reads(new EventChange(live, EventPhase.Ended)));
        BoxEvent emptied = new("01a1e4ebad649d096fd70880f657a8a5", AnalysisSources.ServerAnalytics, "person", Camera, default, Hour, null, string.Empty, new Dictionary<string, string>());
        Assert.False(EventRules.Reads(new EventChange(emptied, EventPhase.Updated) { Enrichment = true }));
    }

    private BoxEvent Event(string part) => new(
        "01a1e4ebad649d096fd70880f657a8a5", AnalysisSources.ServerAnalytics, "person", Camera, default, Hour, null, string.Empty,
        new Dictionary<string, string> { [EventEnrichment.KeyOf(_module)] = part });

    /// <summary>The status as it is now: its short memory is waited out.</summary>
    private IReadOnlyList<CatchUpStatus> Status()
    {
        _logs.Time.Advance(CatchUpSweep.PassEvery);
        return _sweep.Status();
    }

    private CatchUpSweep NewSweep() => new(
        [new CatchUpSource(
            _manifest,
            SceneStore.VectorKind,
            () => _inUse,
            camera => SceneScheduler.IntervalOf(_manifest.Scenes!, _settings.Resolve(camera).Settings),
            _ => _kept,
            (camera, model, version, from, to) => _scenes.SpansOf(camera, model, version, from, to))],
        _store,
        _jobs,
        _media,
        _logs.Time,
        _logs.Loggers)
    {
        Cameras = () => [Camera],
        ModuleOn = (_, _) => _moduleOn,
    };

    private void Interval(TimeSpan interval) =>
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC", SmartSearch = true, SmartSearchMinConfidence = 0.5, SmartSearchSceneInterval = interval }).IsSaved);

    private void Footage((DateTimeOffset From, DateTimeOffset To)[] main, (DateTimeOffset From, DateTimeOffset To)[] sub) =>
        _media.Coverage = _ =>
        {
            var reply = new MediaWire.CoverageReply();
            reply.Streams.Add(Stream(MediaWire.StreamRole.Main, main));
            reply.Streams.Add(Stream(MediaWire.StreamRole.Sub, sub));
            return reply;
        };

    private static MediaWire.StreamCoverage Stream(MediaWire.StreamRole role, (DateTimeOffset From, DateTimeOffset To)[] ranges)
    {
        var stream = new MediaWire.StreamCoverage { Role = role };
        stream.Ranges.AddRange(ranges.Select(range => new MediaWire.TimeRange { StartUnixMs = range.From.ToUnixTimeMilliseconds(), EndUnixMs = range.To.ToUnixTimeMilliseconds() }));
        return stream;
    }

    private Tier2QueuedJob[] Claimed()
    {
        var jobs = new List<Tier2QueuedJob>();
        while (_jobs.Ready() is { Count: > 0 } ready)
        {
            Tier2Candidate next = ready.OrderBy(each => each.Enqueued).ThenBy(each => each.Id, StringComparer.Ordinal).First();
            jobs.Add(_jobs.Claim(next.Id)!);
        }

        return [.. jobs];
    }

    private async Task DrainAsync()
    {
        for (int i = 0; i < 60 && _jobs.Any(); i++)
        {
            await _dispatcher.PassAsync(default);
            await _dispatcher.IdleAsync();
            _logs.Time.Advance(TimeSpan.FromSeconds(31));
        }

        Assert.False(_jobs.Any());
    }

    private string? StreamOf(string objectId)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT stream FROM embeddings WHERE owner_id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", objectId);
        return command.ExecuteScalar() as string;
    }

    private string Track(DateTimeOffset start, string label = "person", bool weak = false, bool ended = true, string? vectorVersion = null)
    {
        string id = GlobalIds.New(start, Random);
        _logs.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, best_frame_at_ms, weak, updated_ms)
                VALUES ($id, $camera, $source, $label, $start, $end, $best, $weak, $start);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$camera", Camera);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$label", label);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$end", ended ? start.AddSeconds(20).ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$best", start.AddSeconds(4).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$weak", weak ? 1 : 0);
            return command.ExecuteNonQuery();
        });
        if (vectorVersion is not null)
        {
            Assert.True(_embeddings.Add(new Embedding(_embeddings.NewId(), "object", id, _module, SceneStore.VectorKind, Model, vectorVersion, new float[8] { 1, 0, 0, 0, 0, 0, 0, 0 }, start)));
        }

        return id;
    }

    private sealed class Runner : ITier2Runner
    {
        public List<Tier2Job> Ran { get; } = [];

        public string State { get; set; } = "done";

        public string Reason { get; set; } = string.Empty;

        public bool Empty { get; set; }

        public bool MainHasNothing { get; set; }

        public string AnswerVersion { get; set; } = Version;

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Ran)
            {
                Ran.Add(job);
            }

            string stream = job.ReadStream.Length > 0 ? job.ReadStream : Tier2ReadWindows.Main;
            if (MainHasNothing && stream == Tier2ReadWindows.Main)
            {
                return Task.FromResult(new Tier2Reply { JobId = job.JobId, State = "no_footage", Reason = "empty", StreamRead = stream });
            }

            var reply = new Tier2Reply { JobId = job.JobId, State = State, Reason = Reason, WallSeconds = 1, StreamRead = stream };
            if (State == "done" && !Empty)
            {
                bool scene = job.ObjectId.Length == 0;
                reply.Enrichments.Add(new WireEnrichment
                {
                    Kind = scene ? AppearanceIngest.SceneKind : AppearanceIngest.Tier2Kind,
                    Model = Model,
                    ModelVersion = Version,
                    ValueJson = "{}",
                    Confidence = 0.9,
                    AtUnixMs = job.MomentsUnixMs[0],
                    Vector = { 1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f },
                    VectorModel = Model,
                    VectorModelVersion = AnswerVersion,
                });
            }

            return Task.FromResult(reply);
        }
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}
