using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The sub-to-main offset is queued, measured and used: on a real log and control database, queue, dispatcher and read grants, the AI host and the media
/// core fakes. A camera with a module on and a recent moving track gets one offset job; its reading becomes the camera's offset, which the module jobs and
/// the analysis replay then use. Every await is bounded and the clock is a manual one.
/// </summary>
public sealed class StreamOffsetSweepTests : IDisposable
{
    private const string Camera = "gate";
    private const string Core = ModuleTableRules.Core;

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset Now = LogsHarness.Start;
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.StreamOffsetSweepTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly ObjectStore _objects;
    private readonly StreamOffsetStore _store;
    private readonly StreamOffsetRecorder _recorder;
    private readonly StreamOffsetSweep _sweep;
    private readonly FakeMediaCore _media = new();
    private readonly Runner _runner = new();
    private readonly Tier2Dispatcher _dispatcher;
    private IReadOnlyList<string> _on = [Camera];

    public StreamOffsetSweepTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        AddCamera(Camera);
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC" }).IsSaved);
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _objects = new ObjectStore(_logs.Database, _logs.Time);
        _store = new StreamOffsetStore(_control);
        _recorder = new StreamOffsetRecorder(_store, _logs.Time);
        _sweep = new StreamOffsetSweep(_recorder, _jobs, _objects, _logs.Time, _logs.Loggers) { Cameras = () => _on };
        string keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        var grants = new ReadGrants(keys, _logs.Time, new NoAudit(), _meter);
        _dispatcher = new Tier2Dispatcher(_jobs, _runner, grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media, _recorder)
        {
            ModuleOn = (_, _) => true,
        };
        _media.Coverage = _ =>
        {
            var reply = new MediaWire.CoverageReply();
            reply.Streams.Add(Stream(MediaWire.StreamRole.Sub));
            reply.Streams.Add(Stream(MediaWire.StreamRole.Main));
            return reply;
        };
    }

    public void Dispose()
    {
        _dispatcher.Dispose();
        _sweep.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    [Fact]
    public void A_camera_with_a_module_on_and_a_recent_moving_track_gets_one_offset_job_over_it()
    {
        // Nothing to measure on yet: nothing is queued, and nothing counts against the camera.
        Assert.Equal(0, _sweep.Pass());
        Assert.True(_recorder.Due(Camera));

        ObjectRow older = Track(Now.AddMinutes(-30), seconds: 6);
        ObjectRow moving = Track(Now.AddMinutes(-10), seconds: 6);
        Track(Now.AddMinutes(-8), seconds: 6, still: true);
        Track(Now.AddMinutes(-1), seconds: 6);

        Assert.Equal(1, _sweep.Pass());
        Tier2Candidate queued = Assert.Single(_jobs.Ready());
        Assert.Equal((Camera, Core, Tier2Classes.Offset), (queued.CameraId, queued.Module, queued.Klass));
        Tier2QueuedJob job = _jobs.Claim(queued.Id)!;
        _jobs.Retry(job, countAttempt: false);

        // The newest moving track whose recording is written: the parked one changes nothing, the last one is still being written.
        Assert.Null(job.ObjectId);
        Assert.Equal(moving.Start - StreamOffsets.Lead, job.From);
        Assert.Equal(moving.End!.Value + StreamOffsets.Lead, job.To);
        Assert.NotEqual(older.Start - StreamOffsets.Lead, job.From);

        // While it waits, no second one: the camera is still due, the queue is the guard.
        Assert.Equal(0, _sweep.Pass());
        Assert.Equal(1, _jobs.CountOf(Core, Tier2Classes.Offset));
    }

    [Fact]
    public async Task An_answered_reading_lands_in_the_store_and_drives_the_job_windows_and_the_replay_offset()
    {
        var detection = new Tier2QueuedJob("plate-job", null, Camera, "plates", Tier2Classes.Detection, Now.AddMinutes(-5), Now.AddMinutes(-5).AddSeconds(2), [], "running", 0, null, Now, Now);

        // Unmeasured: the module's window widened by 500 ms either way, at offset zero, and the replay would say so.
        Tier2Job before = _dispatcher.ToWire(detection);
        Assert.Equal((0, (int)StreamOffsets.Unmeasured.TotalMilliseconds), (before.SubToMainOffsetMs, before.WidenMs));
        Assert.Null(_store.Find(Camera));

        ObjectRow moving = Track(Now.AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());
        _runner.Answer = job => new Tier2Reply
        {
            JobId = job.JobId,
            State = "done",
            StreamOffset = new StreamOffsetReading { OffsetMs = 300, Score = 0.9, Prominence = 0.4, ResolutionMs = 50, SubFrames = 60, MainFrames = 150 },
        };

        Tier2Job sent = Assert.Single(await DispatchAsync());
        Assert.Equal((Core, Tier2Classes.Offset), (sent.Module, sent.Klass));
        Assert.Equal((moving.Start - StreamOffsets.Lead).ToUnixTimeMilliseconds(), sent.FromUnixMs);
        Assert.Equal((moving.End!.Value + StreamOffsets.Lead).ToUnixTimeMilliseconds(), sent.ToUnixMs);
        Assert.NotEmpty(sent.ReadGrant);
        Assert.False(_jobs.Any());

        // The reading is the camera's offset.
        StreamOffsetRecord stored = Assert.IsType<StreamOffsetRecord>(_store.Find(Camera));
        Assert.Equal(TimeSpan.FromMilliseconds(300), stored.Offset);

        // The module's jobs are sent at that offset, no longer widened.
        Tier2Job after = _dispatcher.ToWire(detection);
        Assert.Equal((300, 0), (after.SubToMainOffsetMs, after.WidenMs));
        Assert.Equal(detection.From.ToUnixTimeMilliseconds(), after.FromUnixMs);

        // The replay maps the main player's time to the sub stream's by it (ReplayApi reads the same store).
        Assert.Equal(Now.AddMilliseconds(-300), ReplayPlan.OnClockOf(Now, ReplayPlan.Main, ReplayPlan.Sub, _store.Find(Camera)?.Offset));

        // Measured: not due again for a day.
        Assert.Equal(0, _sweep.Pass());
        _logs.Time.Advance(StreamOffsets.Refresh);
        Track(_logs.Time.GetUtcNow().AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());
    }

    [Fact]
    public void A_camera_with_no_module_on_gets_none_and_its_waiting_job_goes()
    {
        Track(Now.AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());

        _on = [];
        Assert.Equal(0, _sweep.Pass());
        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Offset));
    }

    [Fact]
    public async Task A_measurement_of_nothing_backs_the_next_off_an_hour()
    {
        Track(Now.AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", Reason = "no_change" };
        Assert.Single(await DispatchAsync());
        Assert.False(_jobs.Any());
        Assert.Null(_store.Find(Camera));

        Assert.Equal(0, _sweep.Pass());
        _logs.Time.Advance(StreamOffsets.FirstRetry - TimeSpan.FromMinutes(1));
        Assert.Equal(0, _sweep.Pass());
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, _sweep.Pass());
    }

    [Fact]
    public async Task A_refusal_the_job_is_asked_again_after_is_no_attempt_and_adds_no_back_off()
    {
        Track(Now.AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());

        // The AI host measures one camera at a time, and its configuration may lag: busy and not-allowed refusals put the job back, unread.
        foreach (string reason in new[] { "busy", "read_not_allowed", "busy" })
        {
            _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = reason };
            Assert.NotEmpty(await DispatchAsync());
            Assert.True(_jobs.Any());
            _logs.Time.Advance(TimeSpan.FromMinutes(2));
        }

        // The one real attempt measures nothing: the next waits the first back-off, not a longer one.
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", Reason = "no_change" };
        await DispatchAsync();
        Assert.False(_jobs.Any());
        _logs.Time.Advance(StreamOffsets.FirstRetry - TimeSpan.FromMinutes(1));
        Assert.Equal(0, _sweep.Pass());
        _logs.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, _sweep.Pass());
    }

    [Fact]
    public async Task An_offset_job_dropped_before_it_ran_backs_off_like_one_that_measured_nothing()
    {
        Track(Now.AddMinutes(-10), seconds: 6);
        Assert.Equal(1, _sweep.Pass());

        // The sub stream's footage now starts after the job's window: the dispatcher drops it unread.
        _media.Extent = _ =>
        {
            var reply = new MediaWire.ExtentReply();
            reply.Streams.Add(new MediaWire.StreamExtent
            {
                Role = MediaWire.StreamRole.Sub,
                Range = new MediaWire.TimeRange { StartUnixMs = Now.AddMinutes(-5).ToUnixTimeMilliseconds(), EndUnixMs = Now.ToUnixTimeMilliseconds() },
            });
            return reply;
        };
        Assert.Empty(await DispatchAsync());
        Assert.False(_jobs.Any());

        Assert.Equal(0, _sweep.Pass());
        _logs.Time.Advance(StreamOffsets.FirstRetry);
        Track(_logs.Time.GetUtcNow().AddMinutes(-4), seconds: 6);
        Assert.Equal(1, _sweep.Pass());
    }

    [Fact]
    public void The_window_is_a_moving_tracks_span_at_most_20_seconds()
    {
        DateTimeOffset start = Now;
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> walk = Tier2Moments.Boxes(Walk(6));
        Assert.Equal((start.AddSeconds(-1), start.AddSeconds(7)), StreamOffsets.Around(start, start.AddSeconds(6), walk));

        // A long stay is cut to its first 20 s.
        Assert.Equal((start.AddSeconds(-1), start.AddSeconds(19)), StreamOffsets.Around(start, start.AddMinutes(5), Tier2Moments.Boxes(Walk(6))));

        // A box that never moved, or no path: nothing to align on.
        Assert.Null(StreamOffsets.Around(start, start.AddSeconds(6), Tier2Moments.Boxes(Still(6))));
        Assert.Null(StreamOffsets.Around(start, start.AddSeconds(6), []));

        // The AI host refuses a longer window than its own bound, which ours mirrors.
        Assert.Equal(Bullseye.Ai.Domain.Tier2.StreamOffset.MaxWindow, StreamOffsets.MaxWindow);
        Assert.True(StreamOffsets.Span + StreamOffsets.Lead <= StreamOffsets.MaxWindow);
    }

    private async Task<IReadOnlyList<Tier2Job>> DispatchAsync()
    {
        await _dispatcher.PassAsync(default).WaitAsync(Bound);
        await _dispatcher.IdleAsync().WaitAsync(Bound);
        lock (_runner.Ran)
        {
            return [.. _runner.Ran];
        }
    }

    /// <summary>An ended track of our detector on the camera: walking across the picture, or standing still.</summary>
    private ObjectRow Track(DateTimeOffset start, int seconds, bool still = false)
    {
        DateTimeOffset end = start.AddSeconds(seconds);
        var e = new BoxEvent(GlobalIds.New(start, Random), AnalysisSources.ServerAnalytics, "car", Camera, EventSeverity.Info, start, end, "Detector", new Dictionary<string, string>());
        _logs.Events.Insert(e);
        return _objects.UpsertDetector(new ObjectRow(GlobalIds.New(start, Random), Camera, AnalysisSources.ServerAnalytics, "car", null, start, end, ObjectStore.EndedByEvent, 0.8,
            "site:live:" + start.ToUnixTimeMilliseconds(), e.Id, null, start, BoxPath: still ? Still(seconds) : Walk(seconds)))!;
    }

    /// <summary>A walk across the picture, a tenth of its width a second.</summary>
    private static byte[] Walk(int seconds) =>
        PathCodec.WriteBoxes([.. Enumerable.Range(0, seconds + 1).Select(s => (s * 1000, new Box(0.05f + (s * 0.1f), 0.2f, 0.15f + (s * 0.1f), 0.8f)))]);

    private static byte[] Still(int seconds) =>
        PathCodec.WriteBoxes([.. Enumerable.Range(0, seconds + 1).Select(s => (s * 1000, new Box(0.4f, 0.2f, 0.6f, 0.8f)))]);

    private static MediaWire.StreamCoverage Stream(MediaWire.StreamRole role)
    {
        var stream = new MediaWire.StreamCoverage { Role = role };
        stream.Ranges.Add(new MediaWire.TimeRange { StartUnixMs = Now.AddDays(-2).ToUnixTimeMilliseconds(), EndUnixMs = Now.AddDays(2).ToUnixTimeMilliseconds() });
        return stream;
    }

    private void AddCamera(string id)
    {
        using SqliteConnection connection = _control.Connect();
        using SqliteCommand insert = connection.CreateCommand();
        insert.CommandText = "INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ($id, 'Gate', 'Sim', 'H264', '192.0.2.80', x'00', 0);";
        insert.Parameters.AddWithValue("$id", id);
        insert.ExecuteNonQuery();
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }

    private sealed class Runner : ITier2Runner
    {
        public List<Tier2Job> Ran { get; } = [];

        public Func<Tier2Job, Tier2Reply> Answer { get; set; } = job => new Tier2Reply { JobId = job.JobId, State = "done" };

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Ran)
            {
                Ran.Add(job);
            }

            return Task.FromResult(Answer(job));
        }
    }
}
