using System.Diagnostics.Metrics;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Bullseye.Tests.Unit.AiHost;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>detection.recheck_skipped</c> from one end to the other: a span the AI host reported, the control host's queue and read grant, the AI host's executor over a
/// synthetic recording with the real pipeline, and what it answers stored as a detection. Only the link between the two hosts is left out: a call here.
/// </summary>
public sealed class RecheckEndToEndTests : IDisposable
{
    private const string Camera = "gate";

    private readonly LogsHarness _logs = new(ReplayRig.Start.AddHours(1));
    private readonly Meter _meter = new("Bullseye.Control.RecheckEndToEnd." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly ReplayRig _rig = new() { Scene = s => RuntimeRig.Walking(s, 2, 7) };
    private readonly ObjectStore _objects;
    private readonly RecheckStore _store;
    private readonly RecheckSweep _sweep;
    private readonly RecheckResults _results;
    private readonly Tier2Dispatcher _dispatcher;
    private readonly Worker _worker;
    private bool _replayRunning;

    public RecheckEndToEndTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        var settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC" }).IsSaved);
        var jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _objects = new ObjectStore(_logs.Database, _logs.Time);
        _store = new RecheckStore(_logs.Database);
        var results = _results = new RecheckResults(_store, jobs, _logs.Database, _logs.Events, _objects, new BestFrameStore(_logs.Directory.Path, _logs.Loggers), settings, _logs.Time, _logs.Loggers);
        _sweep = new RecheckSweep(_store, jobs, _logs.Time, _logs.Loggers) { Cameras = () => [Camera] };
        string keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var runner = new RecheckRunner(
            _rig.Worker, _rig.Recording, _ => _rig.NewDecoder(), () => new BestFrameEncoder((_, _) => [0xFF, 0xD8, 0xFF, 0xD9]), () => _rig.AnalysisWidth, _ => null, TimeProvider.System, NullLogger.Instance);
        var pool = new Tier2ModelPool([], new Tier2Limits(), TimeProvider.System, NullLogger.Instance, residentBytes: () => 0);
        _worker = new Worker(new Tier2Executor(
            pool, _rig.Recording, _ => _rig.NewDecoder(), null, () => null, new Tier2Limits(), TimeProvider.System, NullLogger.Instance)
        {
            Recheck = runner,
            ReplayRunning = () => Volatile.Read(ref _replayRunning),
        });
        _dispatcher = new Tier2Dispatcher(jobs, _worker, new ReadGrants(keys, _logs.Time, new NoAudit(), _meter), settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance)
        {
            Recheck = results,
            RecheckCamera = AnyRate,
        };
        _rig.Recording.Add(0, 12);
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _sweep.Dispose();
        _rig.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    private static CameraAnalysis AnyRate(string camera) => RuntimeRig.Camera(camera);

    private async Task LookAtAsync(double from, double to)
    {
        _sweep.Take(new ShedInterval { CameraId = Camera, FromUnixMs = ReplayRig.Ms(from), ToUnixMs = ReplayRig.Ms(to), Frames = 3 });
        _sweep.Pass();
        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();
    }

    private IReadOnlyList<ObjectRow> Tracks() => _objects.DetectorBetween(ReplayRig.Start.AddHours(-1), ReplayRig.Start.AddHours(1), 10);

    [Fact]
    public async Task A_person_in_a_skipped_moment_of_a_synthetic_clip_becomes_a_detection_found_later()
    {
        await LookAtAsync(3, 6);

        ObjectRow row = Assert.Single(Tracks());
        Assert.Equal("sub", row.Stream);
        Assert.InRange(row.Start, ReplayRig.At(2), ReplayRig.At(3));
        Assert.InRange(row.End!.Value, ReplayRig.At(6), ReplayRig.At(8));
        Assert.True(Tier2Moments.Boxes(row.BoxPath).Count >= 3);
        Assert.NotNull(row.BestFrameRef);
        Assert.True(FoundLater.Of(_logs.Events.Find(row.EventId!)!.Data));
        Assert.Equal(1, _store.Status().Found);
        Assert.Equal(ModuleTableRules.Core, Assert.Single(_worker.Jobs).Module);
        Assert.NotEmpty(_worker.Jobs[0].ReadGrant);
    }

    [Fact]
    public async Task Looking_at_the_same_moment_again_makes_no_second_detection()
    {
        await LookAtAsync(3, 4);
        await LookAtAsync(5.5, 9);

        Assert.Single(Tracks());
        Assert.Equal(2, _worker.Jobs.Count);
        Assert.Equal(1, _store.Status().Found);
    }

    /// <summary>The queue's second looks as they stand: state and attempts.</summary>
    private List<(string State, int Attempts)> Queued()
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT state, attempts FROM tier2_jobs ORDER BY id;";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<(string, int)>();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetInt32(1)));
        }

        return rows;
    }

    /// <summary>Asks the worker for blob-b once, at the <paramref name="after"/>-th inference: between two of the job's frames, as a switch from the panel lands.</summary>
    private Func<Task> SwitchAt(int after)
    {
        int seen = 0;
        Task<string?>? switched = null;
        _rig.Factory.OnDetect = () =>
        {
            // On the inference thread itself: the request is only queued here, never waited for.
            if (Interlocked.Increment(ref seen) == after)
            {
                Volatile.Write(ref switched, _rig.Worker.UseModelAsync("blob-b"));
            }
        };
        return async () => Assert.Null(await (Volatile.Read(ref switched) ?? throw new InvalidOperationException("the model never switched")).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private async Task NextPassAsync()
    {
        _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff + TimeSpan.FromMilliseconds(1));
        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task A_second_look_the_model_switched_under_is_run_again_whole_on_the_new_model_and_keeps_nothing_of_the_old()
    {
        Func<Task> switched = SwitchAt(after: 4);

        await LookAtAsync(3, 6);
        await switched();

        // The mixed run left nothing behind and cost the job no attempt: it waits in the queue for its next turn.
        Assert.Empty(Tracks());
        Assert.Equal([("queued", 0)], Queued());
        Assert.Equal(0, _store.Status().Looked);

        await NextPassAsync();

        Assert.Equal(2, _worker.Jobs.Count);
        ObjectRow row = Assert.Single(Tracks());
        Assert.Equal("blob-b", row.Model);
        Assert.Empty(Queued());
        Assert.Equal(1, _store.Status().Looked);
        Assert.Equal(1, _store.Status().Found);
    }

    [Fact]
    public async Task A_second_look_that_gave_way_part_done_on_the_old_model_starts_again_from_its_start_on_the_new_one()
    {
        // An analysis replay comes at the 12th frame of the first run: the job gives way part done, its track so far kept.
        int seen = 0;
        _rig.Factory.OnDetect = () =>
        {
            if (Interlocked.Increment(ref seen) == 12)
            {
                Volatile.Write(ref _replayRunning, true);
                Thread.Sleep(400);
            }
        };

        // A live detection on the same camera, before the window: never the job's to take away.
        DateTimeOffset liveAt = ReplayRig.At(-30);
        var live = new Bullseye.Control.Domain.Events.BoxEvent(
            GlobalIds.New(liveAt, System.Security.Cryptography.RandomNumberGenerator.Create()), AnalysisSources.ServerAnalytics, "car", Camera,
            Bullseye.Control.Domain.Events.EventSeverity.Info, liveAt, liveAt.AddSeconds(3), "Detector: car", new Dictionary<string, string>());
        _logs.Events.Insert(live);
        _objects.Place(new ObjectRow("live-object", Camera, AnalysisSources.ServerAnalytics, "car", null, liveAt, liveAt.AddSeconds(3), ObjectStore.EndedByEvent,
            0.9, "live-track", live.Id, null, liveAt, Model: "blob-a", ModelVersion: "1"));

        await LookAtAsync(3, 6);
        long start = _worker.Jobs[0].FromUnixMs;
        Assert.Equal([("queued", 0)], Queued());
        Assert.Contains(Tracks(), row => row.Model == "blob-a" && row.TrackId!.StartsWith("recheck:", StringComparison.Ordinal));
        Assert.True(_worker.Jobs.Count == 1, "the first run should give way, part done");

        // The model is switched before the rest of the window runs.
        _rig.Factory.OnDetect = null;
        Volatile.Write(ref _replayRunning, false);
        Assert.Null(await _rig.Worker.UseModelAsync("blob-b").WaitAsync(TimeSpan.FromSeconds(30)));
        for (int pass = 0; pass < 4 && Queued().Count > 0; pass++)
        {
            Assert.All(Queued(), job => Assert.Equal(0, job.Attempts));
            await NextPassAsync();
        }

        Assert.Empty(Queued());
        Assert.Equal(start, _worker.Jobs[^1].FromUnixMs);
        Assert.NotNull(_objects.Find("live-object"));
        Assert.NotNull(_logs.Events.Find(live.Id));
        Assert.Equal("blob-b", Assert.Single(Tracks()).Model);
        Assert.Equal(1, _store.Status().Found);
    }

    /// <summary>A stored detection with the track id given, as a second look or live stores one; returns its object id.</summary>
    private string Stored(string camera, string trackId, double at)
    {
        DateTimeOffset start = ReplayRig.At(at);
        var e = new Bullseye.Control.Domain.Events.BoxEvent(
            GlobalIds.New(start, System.Security.Cryptography.RandomNumberGenerator.Create()), AnalysisSources.ServerAnalytics, "person", camera,
            Bullseye.Control.Domain.Events.EventSeverity.Info, start, start.AddSeconds(2), "Detector: person", new Dictionary<string, string>());
        _logs.Events.Insert(e);
        string id = GlobalIds.New(start, System.Security.Cryptography.RandomNumberGenerator.Create());
        _objects.Place(new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, "person", null, start, start.AddSeconds(2), ObjectStore.EndedByEvent,
            0.9, trackId, e.Id, null, start, Model: "blob-a", ModelVersion: "1"));
        return id;
    }

    private static Tier2QueuedJob RecheckJob(string id, string camera = Camera) =>
        new(id, null, camera, ModuleTableRules.Core, Tier2Classes.Recheck, ReplayRig.At(0), ReplayRig.At(10), [], "running", 0, null, ReplayRig.At(0), ReplayRig.At(0));

    [Fact]
    public void Letting_go_of_a_jobs_part_takes_only_that_jobs_tracks_on_its_camera_and_nothing_on_a_second_call()
    {
        string mine = Stored(Camera, "recheck:1:1793448001000:1", 1);
        string mineLater = Stored(Camera, "recheck:1:1793448003000:2", 3);
        string other = Stored(Camera, "recheck:7:1793448001000:1", 1.5);
        string twelve = Stored(Camera, "recheck:12:1793448001000:1", 2);
        string ten = Stored(Camera, "recheck:10:1793448001000:1", 2.5);
        string elsewhere = Stored("yard", "recheck:1:1793448001000:1", 1);
        string live = Stored(Camera, "1:recheck:1:", 4);

        Assert.Equal(2, _results.Discard(RecheckJob("1")));

        Assert.Null(_objects.Find(mine));
        Assert.Null(_objects.Find(mineLater));
        Assert.All([other, twelve, ten, elsewhere, live], id => Assert.NotNull(_objects.Find(id)));

        Assert.Equal(0, _results.Discard(RecheckJob("1")));
        Assert.All([other, twelve, ten, elsewhere, live], id => Assert.NotNull(_objects.Find(id)));
    }

    [Fact]
    public async Task A_second_look_done_on_the_old_model_is_not_run_again_after_a_switch()
    {
        await LookAtAsync(3, 6);
        Assert.Equal("blob-a", Assert.Single(Tracks()).Model);

        Assert.Null(await _rig.Worker.UseModelAsync("blob-b").WaitAsync(TimeSpan.FromSeconds(30)));
        await NextPassAsync();

        Assert.Single(_worker.Jobs);
        Assert.Equal("blob-a", Assert.Single(Tracks()).Model);
        Assert.Empty(Queued());
    }

    [Fact]
    public async Task A_queued_second_look_is_untouched_by_a_switch_and_runs_on_the_new_model()
    {
        _sweep.Take(new ShedInterval { CameraId = Camera, FromUnixMs = ReplayRig.Ms(3), ToUnixMs = ReplayRig.Ms(6), Frames = 3 });
        _sweep.Pass();
        Assert.Equal([("queued", 0)], Queued());

        Assert.Null(await _rig.Worker.UseModelAsync("blob-b").WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([("queued", 0)], Queued());

        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();

        Assert.Single(_worker.Jobs);
        Assert.Equal("blob-b", Assert.Single(Tracks()).Model);
        Assert.Empty(Queued());
    }

    private sealed class Worker(Tier2Executor executor) : ITier2Runner
    {
        public List<Tier2Job> Jobs { get; } = [];

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Jobs)
            {
                Jobs.Add(job);
            }

            return executor.RunAsync(job, cancellation);
        }
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}
