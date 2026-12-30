using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using MediaWire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>detection.recheck_skipped</c> on the control host, on a real log and control database, queue, dispatcher and read grants; the AI host and the media core are fakes: skipped spans are kept,
/// looked at after everything else, and what they hold becomes detections that tell no one.
/// </summary>
public sealed class RecheckTests : IDisposable
{
    private const string Camera = "gate";
    private const string Core = ModuleTableRules.Core;

    private static readonly DateTimeOffset Now = LogsHarness.Start;
    private static readonly DateTimeOffset T0 = Now.AddHours(-1);
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();
    private static readonly Box Here = new(0.1f, 0.2f, 0.3f, 0.8f);
    private static readonly Box There = new(0.6f, 0.2f, 0.8f, 0.8f);

    private readonly LogsHarness _logs = new();
    private readonly Meter _meter = new("Bullseye.Control.RecheckTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly ObjectStore _objects;
    private readonly BestFrameStore _frames;
    private readonly RecheckStore _store;
    private readonly RecheckResults _results;
    private readonly RecheckSweep _sweep;
    private readonly FakeMediaCore _media = new();
    private readonly Runner _runner = new();
    private readonly ReadGrants _grants;
    private readonly Tier2Dispatcher _dispatcher;
    private readonly List<EventChange> _published = [];
    private readonly List<string> _said = [];
    private readonly IDisposable _listening;
    private IReadOnlyList<string> _on = [Camera];

    public RecheckTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_logs.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _logs.Time, _meter);
        Assert.True(_settings.SaveGlobal(new SettingsLayer { TimeZone = "Etc/UTC" }).IsSaved);
        _jobs = new Tier2JobStore(_logs.Database, _logs.Time);
        _objects = new ObjectStore(_logs.Database, _logs.Time);
        _frames = new BestFrameStore(_logs.Directory.Path, _logs.Loggers);
        _store = new RecheckStore(_logs.Database, _logs.Time);
        _results = new RecheckResults(_store, _jobs, _logs.Database, _logs.Events, _objects, _frames, _settings, _logs.Time, _logs.Loggers) { Active = () => _on.Count > 0 };
        _sweep = new RecheckSweep(_store, _jobs, _logs.Time, _logs.Loggers) { Cameras = () => _on };
        string keys = Path.Combine(_logs.Directory.Path, "keys");
        Directory.CreateDirectory(keys);
        _grants = new ReadGrants(keys, _logs.Time, new NoAudit(), _meter);
        _dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, new Said(_said), _media)
        {
            Recheck = _results,
            RecheckCamera = camera => new CameraAnalysis { CameraId = camera, Detector = true, RateFps = 2 },
            RecheckAway = job => _store.Away(job),
            RecheckOn = camera => _on.Contains(camera),
        };
        Footage(sub: [(T0.AddHours(-1), Now)], main: [(T0.AddHours(-1), Now)]);
        _listening = _logs.Bus.Subscribe("test", (change, _) =>
        {
            lock (_published)
            {
                _published.Add(change);
            }

            return ValueTask.CompletedTask;
        });
    }

    public void Dispose()
    {
        _listening.Dispose();
        _dispatcher.Dispose();
        _sweep.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _logs.Dispose();
    }

    private void Footage((DateTimeOffset From, DateTimeOffset To)[] sub, (DateTimeOffset From, DateTimeOffset To)[] main) =>
        _media.Coverage = _ =>
        {
            var reply = new MediaWire.CoverageReply();
            reply.Streams.Add(Stream(MediaWire.StreamRole.Sub, sub));
            reply.Streams.Add(Stream(MediaWire.StreamRole.Main, main));
            return reply;
        };

    private static MediaWire.StreamCoverage Stream(MediaWire.StreamRole role, (DateTimeOffset From, DateTimeOffset To)[] ranges)
    {
        var stream = new MediaWire.StreamCoverage { Role = role };
        stream.Ranges.AddRange(ranges.Select(range => new MediaWire.TimeRange { StartUnixMs = range.From.ToUnixTimeMilliseconds(), EndUnixMs = range.To.ToUnixTimeMilliseconds() }));
        return stream;
    }

    private static ShedInterval Span(double from, double to, int frames = 3, string camera = Camera) =>
        new() { CameraId = camera, FromUnixMs = T0.AddSeconds(from).ToUnixTimeMilliseconds(), ToUnixMs = T0.AddSeconds(to).ToUnixTimeMilliseconds(), Frames = frames };

    private static byte[] PathAt(Box box, int seconds = 4) => PathCodec.WriteBoxes([.. Enumerable.Range(0, seconds + 1).Select(s => (s * 1000, box))]);

    /// <summary>A walk across the picture, a tenth of its width a second, from <paramref name="left"/>.</summary>
    private static byte[] Walk(float left, int seconds = 6) =>
        PathCodec.WriteBoxes([.. Enumerable.Range(0, seconds + 1).Select(s => (s * 1000, new Box(left + (s * 0.1f), 0.2f, left + 0.1f + (s * 0.1f), 0.8f)))]);

    private static TrackChange Found(double from = 10, double to = 14, Box? box = null, string label = "person") => new()
    {
        CameraId = Camera,
        TrackId = "site:0000000000010123456789abcdef9999:1",
        Phase = "ended",
        Label = label,
        MaxScore = 0.8,
        StartUnixMs = T0.AddSeconds(from).ToUnixTimeMilliseconds(),
        EndUnixMs = T0.AddSeconds(to).ToUnixTimeMilliseconds(),
        BoxPath = ByteString.CopyFrom(PathAt(box ?? Here, (int)(to - from))),
        GroundPointPath = ByteString.CopyFrom([1]),
        BestFrameAtUnixMs = T0.AddSeconds(from + 1).ToUnixTimeMilliseconds(),
        BestFrameJpeg = ByteString.CopyFrom(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }),
        Model = "yolo26n",
        ModelVersion = "1",
    };

    /// <summary>A live track of the camera, as the ingest stores one.</summary>
    private ObjectRow Live(double from, double to, Box? box = null, string label = "person", bool open = false)
    {
        DateTimeOffset start = T0.AddSeconds(from), end = T0.AddSeconds(to);
        var e = new BoxEvent(GlobalIds.New(start, Random), AnalysisSources.ServerAnalytics, label, Camera, EventSeverity.Info, start, end, "Detector", new Dictionary<string, string>());
        _logs.Events.Insert(e);
        return _objects.UpsertDetector(new ObjectRow(GlobalIds.New(start, Random), Camera, AnalysisSources.ServerAnalytics, label, null, start, open ? null : end, open ? null : ObjectStore.EndedByEvent, 0.8,
            "site:live:1", e.Id, null, Now, BoxPath: PathAt(box ?? Here, (int)(to - from))))!;
    }

    private async Task<IReadOnlyList<Tier2Job>> DispatchAsync()
    {
        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();
        return _runner.Ran;
    }

    private Tier2Candidate QueuedSpan(double from = 10, double to = 12)
    {
        _sweep.Take(Span(from, to));
        _sweep.Pass();
        return Assert.Single(_jobs.Ready());
    }

    private IReadOnlyList<ObjectRow> FoundObjects(DateTimeOffset? since = null) => _objects.DetectorBetween(since ?? T0.AddHours(-1), Now, 50);

    private void Reply(params TrackChange[] found) => _runner.Answer = job =>
    {
        var reply = new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1, StreamRead = "sub" };
        reply.Found.AddRange(found);
        return reply;
    };

    [Fact]
    public void Spans_that_meet_become_one_with_their_frames_added()
    {
        _sweep.Take(Span(10, 12, frames: 2));
        _sweep.Take(Span(14, 16, frames: 3));

        SkippedSpan span = Assert.Single(_store.Due([Camera], Now, 10));
        Assert.Equal((T0.AddSeconds(10), T0.AddSeconds(16), 5), (span.From, span.To, span.Frames));
    }

    [Fact]
    public void Spans_far_apart_or_too_long_together_stay_two()
    {
        _sweep.Take(Span(10, 12));
        _sweep.Take(Span(40, 42));
        _sweep.Take(Span(43, 80));

        Assert.Equal(3, _store.Due([Camera], Now, 10).Count);
    }

    [Fact]
    public void Spans_survive_a_restart_of_the_store()
    {
        string path = Path.Combine(_logs.Directory.Path, "again.sqlite");
        using (LogDatabase first = LogDatabase.Open(path, _logs.Time, NullLogger.Instance))
        {
            new RecheckStore(first).Add(Camera, T0, T0.AddSeconds(2), 4);
        }

        using LogDatabase second = LogDatabase.Open(path, _logs.Time, NullLogger.Instance);
        var store = new RecheckStore(second);
        store.Add(Camera, T0.AddSeconds(4), T0.AddSeconds(5), 1);

        SkippedSpan span = Assert.Single(store.Due([Camera], Now, 10));
        Assert.Equal((T0, T0.AddSeconds(5), 5), (span.From, span.To, span.Frames));
    }

    [Fact]
    public void The_migration_keeps_the_jobs_that_wait_and_the_queue_takes_the_new_class()
    {
        string path = Path.Combine(_logs.Directory.Path, "older.sqlite");
        using (LogDatabase older = LogDatabase.Open(path, _logs.Time, NullLogger.Instance, [.. LogDatabase.Migrations.SkipLast(1)]))
        {
            new Tier2JobStore(older, _logs.Time).Enqueue("obj", Camera, "smart_search", Tier2Classes.Detection, T0, T0.AddSeconds(1));
        }

        using LogDatabase database = LogDatabase.Open(path, _logs.Time, NullLogger.Instance);
        var jobs = new Tier2JobStore(database, _logs.Time);
        jobs.Enqueue(null, "yard", Core, Tier2Classes.Recheck, T0, T0.AddSeconds(1));

        Assert.Equal(1, jobs.CountOf("smart_search", Tier2Classes.Detection));
        Assert.Equal(1, jobs.CountOf(Core, Tier2Classes.Recheck));
    }

    [Fact]
    public void A_camera_keeps_a_bounded_number_of_spans_and_counts_what_it_let_go()
    {
        for (int i = 0; i < RecheckStore.MaxPerCamera + 5; i++)
        {
            _store.Add(Camera, T0.AddSeconds(i * 10), T0.AddSeconds(i * 10), 1);
        }

        RecheckStatus status = _store.Status();
        Assert.Equal(RecheckStore.MaxPerCamera, status.Waiting);
        Assert.Equal(5, status.TooMany);
        Assert.Equal(T0.AddSeconds(50), _store.Due([Camera], Now, RecheckStore.MaxPerCamera).Min(span => span.From));
    }

    // ----- The System page -----

    [Fact]
    public void It_counts_each_new_moment_and_says_the_oldest_waiting_and_since_when_it_counts()
    {
        Assert.Null(_store.Status().Since);
        _store.Add(Camera, T0, T0.AddSeconds(2), 3);
        _store.Add(Camera, T0.AddSeconds(3), T0.AddSeconds(4), 2);
        _store.Add(Camera, T0.AddSeconds(60), T0.AddSeconds(62), 2);
        _logs.Time.Advance(TimeSpan.FromMinutes(5));
        _store.Add("cam-2", T0.AddSeconds(-30), T0.AddSeconds(-28), 2);

        RecheckStatus status = _store.Status();
        Assert.Equal(3, status.Waiting);
        Assert.Equal(3, status.Added);
        Assert.Equal(T0.AddSeconds(-30), status.Oldest);

        // The counts run from the first moment ever counted, not from a later one.
        Assert.Equal(Now, status.Since);
    }

    [Fact]
    public void A_caller_every_few_seconds_reads_the_waiting_spans_at_most_once_a_minute_and_the_counts_each_time()
    {
        _store.Add(Camera, T0, T0.AddSeconds(2), 3);
        Assert.Equal(1, _store.Status(TimeSpan.FromMinutes(1)).Waiting);

        _store.Add(Camera, T0.AddSeconds(60), T0.AddSeconds(62), 2);
        _store.Count(Camera, RecheckStore.Looked, 1);
        RecheckStatus held = _store.Status(TimeSpan.FromMinutes(1));
        Assert.Equal((1, 2, 1), (held.Waiting, held.Added, held.Looked));
        Assert.Equal(2, _store.Status().Waiting);

        // A fresh read also serves the next minute's callers; then the spans are read again.
        _logs.Time.Advance(TimeSpan.FromSeconds(30));
        _store.Add(Camera, T0.AddSeconds(120), T0.AddSeconds(122), 2);
        Assert.Equal(2, _store.Status(TimeSpan.FromMinutes(1)).Waiting);
        _logs.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(3, _store.Status(TimeSpan.FromMinutes(1)).Waiting);
    }

    [Fact]
    public void Counts_kept_before_the_box_dated_them_have_no_since()
    {
        _store.Count(Camera, RecheckStore.Looked, 4);
        _logs.Database.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM meta WHERE key = 'recheck_counts_since';";
            return command.ExecuteNonQuery();
        });

        _store.Add(Camera, T0, T0.AddSeconds(2), 3);
        RecheckStatus status = _store.Status();
        Assert.Equal(4, status.Looked);
        Assert.Null(status.Since);
    }

    [Fact]
    public async Task The_detector_time_of_its_jobs_is_kept_apart_as_a_running_total()
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 3, AcceleratorSeconds = 1.25, StreamRead = "sub" };
        await DispatchAsync();

        Assert.Equal(1.25, _dispatcher.RecheckDetectorSeconds, 3);
        Assert.Equal(1, _store.Status().Looked);
    }

    [Fact]
    public void The_new_class_comes_after_the_catch_up_and_before_a_reindex()
    {
        // Live, catch-up, the second look, then a re-index.
        Assert.True(Tier2Classes.Rank(Tier2Classes.Recheck) > Tier2Classes.Rank(Tier2Classes.Catchup));
        Assert.True(Tier2Classes.Rank(Tier2Classes.Recheck) < Tier2Classes.Rank(Tier2Classes.Reindex));
    }

    [Fact]
    public async Task Its_time_is_kept_apart_so_a_restart_counts_it_the_same()
    {
        QueuedSpan();
        Reply();

        await DispatchAsync();

        Assert.Equal(TimeSpan.Zero, _dispatcher.UsedInHour(_logs.Time.GetUtcNow(), Camera, Core));
        Assert.Equal(TimeSpan.FromSeconds(1), _dispatcher.UsedInHour(_logs.Time.GetUtcNow(), Camera, Tier2Classes.RecheckUsage));
        Assert.Equal(Tier2Classes.RecheckUsage, Assert.Single(_jobs.Usage(Now.AddHours(-1))).Module);
    }

    [Fact]
    public async Task Its_own_answer_that_the_detector_is_busy_does_not_hold_the_next_one_back()
    {
        _sweep.Take(Span(10, 12));
        _sweep.Take(Span(40, 42));
        _sweep.Pass();
        Assert.Equal(2, _jobs.CountOf(Core, Tier2Classes.Recheck));
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", DetectorBusy = true, WallSeconds = 60, PacedSeconds = 50, StreamRead = "sub" };

        await DispatchAsync();
        await DispatchAsync();

        Assert.Equal(2, _runner.Ran.Count(job => job.Klass == Tier2Classes.Recheck));
    }

    [Fact]
    public async Task Its_wait_for_its_pace_is_not_counted_as_its_time()
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 40, PacedSeconds = 30, StreamRead = "sub" };

        await DispatchAsync();

        Assert.Equal(TimeSpan.FromSeconds(10), _dispatcher.UsedInHour(_logs.Time.GetUtcNow(), Camera, Tier2Classes.RecheckUsage));
    }

    [Fact]
    public void A_span_still_settling_is_not_queued()
    {
        _sweep.Take(new ShedInterval { CameraId = Camera, FromUnixMs = Now.AddSeconds(-30).ToUnixTimeMilliseconds(), ToUnixMs = Now.AddSeconds(-20).ToUnixTimeMilliseconds(), Frames = 1 });
        _sweep.Pass();

        Assert.Empty(_jobs.Backlog());
    }

    [Fact]
    public void The_queue_takes_only_a_few_and_tops_up_later()
    {
        for (int i = 0; i < 20; i++)
        {
            _sweep.Take(Span(i * 40, (i * 40) + 1));
        }

        _sweep.Pass();

        Assert.Equal(RecheckSweep.QueueTarget, _jobs.CountOf(Core, Tier2Classes.Recheck));
        Assert.Equal(20, _store.Status().Waiting);
    }

    [Fact]
    public async Task A_job_reads_the_span_with_room_either_side_from_the_sub_stream_under_its_own_grant()
    {
        QueuedSpan(10, 12);
        Reply();

        Tier2Job job = Assert.Single(await DispatchAsync());

        Assert.Equal((Core, Tier2Classes.Recheck, Camera), (job.Module, job.Klass, job.CameraId));
        Assert.Equal(T0.AddSeconds(8).ToUnixTimeMilliseconds(), job.FromUnixMs);
        Assert.Equal(T0.AddSeconds(14).ToUnixTimeMilliseconds(), job.ToUnixMs);
        Assert.Equal(Tier2ReadWindows.Sub, job.ReadStream);
        Assert.NotEmpty(job.ReadGrant);
        Assert.Empty(job.PrivacyMasks);
        Assert.Equal(0, job.SubToMainOffsetMs);
        Assert.Equal((Camera, 2), (job.RecheckCamera.CameraId, job.RecheckCamera.RateFps));
    }

    [Fact]
    public void A_ptz_span_is_not_read_past_the_side_the_camera_was_away_on()
    {
        _sweep.Take(new ShedInterval
        {
            CameraId = Camera,
            FromUnixMs = T0.AddSeconds(10).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(12).ToUnixTimeMilliseconds(),
            Frames = 2,
            CutBefore = true,
            CutAfter = true,
        });
        _sweep.Pass();

        Tier2QueuedJob job = _jobs.Claim(Assert.Single(_jobs.Ready()).Id)!;
        Assert.Equal((T0.AddSeconds(10), T0.AddSeconds(12).AddMilliseconds(1)), (job.From, job.To));
    }

    [Fact]
    public async Task Frames_skipped_while_a_ptz_camera_was_away_are_kept_and_looked_at_again_as_away_frames()
    {
        _sweep.Take(new ShedInterval
        {
            CameraId = Camera,
            FromUnixMs = T0.AddSeconds(10).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(12).ToUnixTimeMilliseconds(),
            Frames = 2,
            CutBefore = true,
            CutAfter = true,
            Away = true,
        });
        Assert.True(Assert.Single(_store.Due([Camera], Now, 10)).Away);
        _sweep.Pass();
        Reply();

        Tier2Job job = Assert.Single(await DispatchAsync());

        Assert.True(job.RecheckAway);
        Assert.Equal((T0.AddSeconds(10).ToUnixTimeMilliseconds(), T0.AddSeconds(12).ToUnixTimeMilliseconds() + 1), (job.FromUnixMs, job.ToUnixMs));
    }

    [Fact]
    public void An_away_span_never_joins_a_span_at_home_and_two_of_one_trip_join()
    {
        _store.Add(Camera, T0, T0.AddSeconds(1), 1);
        _store.Add(Camera, T0.AddSeconds(2), T0.AddSeconds(3), 1, cutBefore: true, cutAfter: true, away: true);
        _store.Add(Camera, T0.AddSeconds(4), T0.AddSeconds(5), 1, cutBefore: true, cutAfter: true, away: true);
        _store.Add(Camera, T0.AddSeconds(6), T0.AddSeconds(7), 1);

        Assert.Equal([false, true, false], _store.Due([Camera], Now, 10).OrderBy(span => span.From).Select(span => span.Away));
    }

    [Fact]
    public void Away_spans_never_push_out_spans_at_home_and_home_spans_are_looked_at_first()
    {
        // An old away span, then a full camera's worth of home spans, each its own (far apart): the next one pushes out the away span, never a home one.
        _store.Add(Camera, T0, T0.AddSeconds(1), 1, cutBefore: true, cutAfter: true, away: true);
        for (int i = 1; i < RecheckStore.MaxPerCamera; i++)
        {
            _store.Add(Camera, T0.AddMinutes(i), T0.AddMinutes(i).AddSeconds(1), 1);
        }

        _store.Add(Camera, T0.AddMinutes(RecheckStore.MaxPerCamera + 1), T0.AddMinutes(RecheckStore.MaxPerCamera + 1).AddSeconds(1), 1, cutBefore: true, cutAfter: true, away: true);
        _store.Add(Camera, T0.AddMinutes(RecheckStore.MaxPerCamera + 2), T0.AddMinutes(RecheckStore.MaxPerCamera + 2).AddSeconds(1), 1);
        IReadOnlyList<SkippedSpan> due = _store.Due([Camera], DateTimeOffset.MaxValue, RecheckStore.MaxPerCamera + 10);

        Assert.Equal(RecheckStore.MaxPerCamera, due.Count);
        Assert.DoesNotContain(due, span => span.Away);
        Assert.Contains(due, span => span.From == T0.AddMinutes(1));
    }

    [Fact]
    public void A_span_at_home_is_queued_before_a_newer_one_skipped_away()
    {
        _store.Add(Camera, T0, T0.AddSeconds(1), 1);
        _store.Add(Camera, T0.AddMinutes(1), T0.AddMinutes(1).AddSeconds(1), 1, cutBefore: true, cutAfter: true, away: true);

        Assert.Equal([false, true], _store.Due([Camera], Now, 10).Select(span => span.Away));
    }

    [Fact]
    public void A_span_after_a_ptz_trip_does_not_join_the_one_before()
    {
        _store.Add(Camera, T0, T0.AddSeconds(1), 1, cutAfter: true);
        _store.Add(Camera, T0.AddSeconds(2), T0.AddSeconds(3), 1, cutBefore: true);

        Assert.Equal(2, _store.Due([Camera], Now, 10).Count);
    }

    [Theory]
    [InlineData(300, 300, 0)]
    [InlineData(null, 0, 500)]
    public void On_the_main_stream_the_job_says_the_cameras_offset_and_the_grant_covers_it(int? offsetMs, int said, int widenMs)
    {
        using (Microsoft.Data.Sqlite.SqliteConnection connection = _control.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand add = connection.CreateCommand())
        {
            add.CommandText = "INSERT INTO camera_stream_offsets (camera_id, offset_ms, measured_ms) VALUES ($camera, $offset, 0);";
            add.Parameters.AddWithValue("$camera", Camera);
            add.Parameters.AddWithValue("$offset", (object?)offsetMs ?? 0);
            if (offsetMs is not null)
            {
                Microsoft.Data.Sqlite.SqliteCommand off = connection.CreateCommand();
                off.CommandText = "PRAGMA foreign_keys = OFF;";
                off.ExecuteNonQuery();
                off.Dispose();
                add.ExecuteNonQuery();
            }
        }

        using var dispatcher = new Tier2Dispatcher(_jobs, _runner, _grants, _settings, _logs.Time, NullLogger<Tier2Dispatcher>.Instance, _media, new StreamOffsetRecorder(new StreamOffsetStore(_control), _logs.Time));
        var job = new Tier2QueuedJob("j", null, Camera, Core, Tier2Classes.Recheck, T0, T0.AddSeconds(4), [], "running", 0, null, T0, T0);

        Tier2Job wire = dispatcher.ToWire(job, Tier2ReadWindows.Main);

        Assert.Equal(said, wire.SubToMainOffsetMs);
        Assert.Equal(T0.AddMilliseconds(-widenMs).ToUnixTimeMilliseconds(), wire.FromUnixMs);
        Assert.Equal(string.Empty, wire.ReadStream);

        // On the sub stream nothing moves.
        Assert.Equal((0, T0.ToUnixTimeMilliseconds()), (dispatcher.ToWire(job, Tier2ReadWindows.Sub).SubToMainOffsetMs, dispatcher.ToWire(job, Tier2ReadWindows.Sub).FromUnixMs));
    }

    [Fact]
    public async Task Without_the_sub_stream_it_reads_the_main_stream()
    {
        Footage(sub: [], main: [(T0, Now)]);
        QueuedSpan();
        Reply();

        Assert.Equal(string.Empty, Assert.Single(await DispatchAsync()).ReadStream);
    }

    [Theory]
    [InlineData(Tier2Classes.Alert)]
    [InlineData(Tier2Classes.Detection)]
    [InlineData(Tier2Classes.Reindex)]
    [InlineData(Tier2Classes.Catchup)]
    public async Task It_goes_beside_any_other_class_with_work_ready(string klass)
    {
        // A higher class is picked first, and the second look still goes beside it; the AI host's pace slows it, nothing stops it.
        QueuedSpan();
        _jobs.Enqueue(null, "yard", "smart_search", klass, T0, T0.AddSeconds(1));
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "busy" };

        await _dispatcher.PassAsync(default);
        await _dispatcher.IdleAsync();

        Assert.Contains(_runner.Ran, job => job.Klass == Tier2Classes.Recheck);
        Assert.Contains(_runner.Ran, job => job.Klass == klass);
    }

    [Fact]
    public async Task A_waiting_catch_up_and_the_second_look_both_run()
    {
        // No cap holds the catch-up, and no class stops the second look: both go out in one pass.
        QueuedSpan();
        _jobs.RecordUsage("yard", "faces", 0, 500);
        _jobs.Enqueue("obj", "yard", "faces", Tier2Classes.Catchup, T0, T0.AddSeconds(1));
        Reply();

        await DispatchAsync();

        Assert.Contains(_runner.Ran, job => job.Klass == Tier2Classes.Catchup);
        Assert.Contains(_runner.Ran, job => job.Klass == Tier2Classes.Recheck);
    }

    [Fact]
    public async Task With_one_job_slot_a_live_job_still_goes_out_beside_a_running_second_look()
    {
        QueuedSpan();
        _runner.Hold = true;
        Reply();
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 1);
        Assert.Equal(Tier2Classes.Recheck, _runner.Started.Single().Klass);

        _jobs.Enqueue("obj", Camera, "smart_search", Tier2Classes.Detection, T0, T0.AddSeconds(1));
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 2);

        Assert.Equal(Tier2Classes.Detection, _runner.Started.Last().Klass);
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task While_a_module_job_runs_it_starts_beside_it()
    {
        // The order picks the next job, it never stops a lower class; the AI host's pace slows the second look instead.
        _jobs.Enqueue("obj", "yard", "smart_search", Tier2Classes.Detection, T0, T0.AddSeconds(1));
        _runner.Hold = true;
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 1);

        QueuedSpan();
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 2);

        Assert.Contains(_runner.Started, job => job.Klass == Tier2Classes.Recheck);
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task With_live_module_work_running_and_room_left_it_still_makes_progress()
    {
        // It stopped outright behind running alert work while the CPU had room. Strict priority picks the next job; it never
        // stops the background work beside it, which the AI host's pace slows instead.
        _jobs.Enqueue("obj", "yard", "faces", Tier2Classes.Alert, T0, T0.AddSeconds(1));
        _jobs.Enqueue("obj2", "gate", "plates", Tier2Classes.Detection, T0, T0.AddSeconds(1));
        _runner.Hold = true;
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 2);
        QueuedSpan();

        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 3);

        Assert.Contains(_runner.Started, job => job.Klass == Tier2Classes.Recheck);
        Assert.Empty(RecheckWaits());
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task While_it_waits_and_none_runs_it_says_why_once_a_minute()
    {
        // 2026-11-29: the second look sat idle for 40 minutes and nothing said so. It waits only for the core's own slot now.
        _jobs.Enqueue(null, "yard", Core, Tier2Classes.Offset, T0, T0.AddSeconds(1));
        _runner.Hold = true;
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 1);
        QueuedSpan();

        await _dispatcher.PassAsync(default);
        await _dispatcher.PassAsync(default);
        Assert.Contains("waiting behind running offset work", Assert.Single(RecheckWaits()), StringComparison.Ordinal);

        _logs.Time.Advance(Tier2Dispatcher.RecheckWaitSaidEvery);
        await _dispatcher.PassAsync(default);
        Assert.Equal(2, RecheckWaits().Count);
        _runner.Release();
        await _dispatcher.IdleAsync();
    }

    [Fact]
    public async Task After_its_pace_stayed_paused_it_says_it_backs_off()
    {
        QueuedSpan(10, 30);
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", PacePaused = true };
        await DispatchAsync();
        await DispatchAsync();

        Assert.Contains("its pace stayed paused", Assert.Single(RecheckWaits()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_live_load_held_it_back_it_says_slowed_by_live_load_and_never_names_a_cap()
    {
        // No hourly cap; the once-a-minute line says what the pace did.
        QueuedSpan(10, 30);
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", PacePaused = true };
        await DispatchAsync();
        await DispatchAsync();

        string line = Assert.Single(RecheckWaits());
        Assert.Contains("slowed by live load", line, StringComparison.Ordinal);
        Assert.DoesNotContain("cap", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_look_that_gave_way_waits_and_counts_no_attempt()
    {
        Tier2Candidate queued = QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", DetectorBusy = true };

        await DispatchAsync();
        await DispatchAsync();

        Assert.Single(_runner.Ran);
        Assert.Equal(1, _jobs.CountOf(Core, Tier2Classes.Recheck));
        _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        Assert.Equal(queued.Id, Assert.Single(_jobs.Ready()).Id);
        Tier2QueuedJob back = _jobs.Claim(queued.Id)!;
        Assert.Equal((0, T0.AddSeconds(8)), (back.Attempts, back.From));
    }

    [Fact]
    public async Task A_second_look_held_back_by_a_paused_pace_is_never_given_up()
    {
        // PR 558 review: a busy evening (the live cameras leave no room) must never fail spans for good. Only give-ways with the pace open count.
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", StreamRead = "sub", PacePaused = true };

        for (int run = 0; run < 12; run++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff + TimeSpan.FromSeconds(1));
        }

        Assert.Equal(1, _jobs.CountOf(Core, Tier2Classes.Recheck));
        Assert.Equal(12, _runner.Ran.Count(job => job.Klass == Tier2Classes.Recheck));
        Assert.Equal(0, _store.Status().Failed);
    }

    [Fact]
    public async Task A_second_look_that_keeps_giving_way_with_no_progress_is_given_up_within_nine_runs()
    {
        // PR 551 re-review: one rule for every background job: give-ways with no progress since the last cursor count, whatever the reason.
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", StreamRead = "sub" };

        for (int run = 0; run < 12 && _jobs.CountOf(Core, Tier2Classes.Recheck) > 0; run++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff + TimeSpan.FromSeconds(1));
        }

        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
        Assert.Equal(Tier2Dispatcher.RanOutInARow * Tier2JobStore.MaxAttempts, _runner.Ran.Count(job => job.Klass == Tier2Classes.Recheck));
    }

    [Fact]
    public async Task A_second_look_that_gave_way_keeps_what_it_saw_and_goes_on_from_where_it_got_to()
    {
        Tier2Candidate queued = QueuedSpan(10, 30);
        _runner.Answer = job =>
        {
            var reply = new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", StreamRead = "sub", ResumeFromUnixMs = T0.AddSeconds(20).ToUnixTimeMilliseconds() };
            reply.Found.Add(Found(12, 16));
            return reply;
        };

        await DispatchAsync();

        Assert.Single(FoundObjects());
        _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        Reply();
        Tier2Job next = (await DispatchAsync())[^1];
        Assert.Equal(T0.AddSeconds(20).ToUnixTimeMilliseconds(), next.FromUnixMs);
        Assert.Equal(T0.AddSeconds(32).ToUnixTimeMilliseconds(), next.ToUnixMs);
        Assert.False(_jobs.Exists(queued.Id));
    }

    [Fact]
    public async Task A_second_look_whose_time_ran_out_at_its_pace_goes_on_at_once_from_where_it_got_to()
    {
        QueuedSpan(10, 30);
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", StreamRead = "sub", ResumeFromUnixMs = T0.AddSeconds(20).ToUnixTimeMilliseconds(), WallSeconds = 90, PacedSeconds = 70 };
        await DispatchAsync();

        Reply();
        Tier2Job next = (await DispatchAsync())[^1];

        Assert.Equal(2, _runner.Ran.Count);
        Assert.Equal(T0.AddSeconds(20).ToUnixTimeMilliseconds(), next.FromUnixMs);
    }

    [Fact]
    public async Task A_second_look_that_got_somewhere_goes_on_at_once_whatever_made_it_give_way()
    {
        // PR 551 re-review: one rule for every background job; progress goes on at once (the AI host waits for its turn before it opens anything).
        QueuedSpan(10, 30);
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", StreamRead = "sub", ResumeFromUnixMs = T0.AddSeconds(20).ToUnixTimeMilliseconds() };
        await DispatchAsync();

        Reply();
        Tier2Job next = (await DispatchAsync())[^1];
        Assert.Equal(2, _runner.Ran.Count);
        Assert.Equal(T0.AddSeconds(20).ToUnixTimeMilliseconds(), next.FromUnixMs);
    }

    [Fact]
    public async Task A_second_look_whose_time_keeps_running_out_under_its_pace_with_nothing_done_is_given_up_in_the_end()
    {
        // 2026-11-29: a give-way counts no attempt, so a job the pace never lets get anywhere would be asked again every minute for ever.
        Tier2Candidate queued = QueuedSpan(10, 30);
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", RanOut = true, WallSeconds = 90, PacedSeconds = 85 };

        int tries = Tier2Dispatcher.RanOutInARow * Tier2JobStore.MaxAttempts;
        for (int i = 0; i < tries; i++)
        {
            await DispatchAsync();

            // A pass during its back-off says why it waits.
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        }

        Assert.Equal(tries, _runner.Ran.Count);
        Assert.False(_jobs.Exists(queued.Id));
        Assert.Equal(1, _store.Status().Failed);
        Assert.Contains(RecheckWaits(), line => line.Contains("ran out its time under its pace", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Give_ways_with_nothing_done_between_running_out_do_not_start_the_count_again()
    {
        // 2026-11-29: only progress starts the count again; a paused pace or module work between two runs out leaves it as it was.
        Tier2Candidate queued = QueuedSpan(10, 30);
        int run = 0;
        _runner.Answer = job =>
        {
            // ran out, ran out, pace paused, and again.
            bool paused = ++run % 3 == 0;
            return new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "yielded", RanOut = !paused, PacePaused = paused };
        };

        int tries = (Tier2Dispatcher.RanOutInARow * Tier2JobStore.MaxAttempts * 3 / 2) + 1;
        for (int i = 0; i < tries && _jobs.Exists(queued.Id); i++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        }

        Assert.False(_jobs.Exists(queued.Id));
        Assert.Equal(1, _store.Status().Failed);
    }

    [Fact]
    public async Task A_second_look_that_gets_somewhere_between_running_out_is_never_given_up()
    {
        QueuedSpan(10, 40);
        int run = 0;
        _runner.Answer = job =>
        {
            // Every third run gets a second further; the others run out with nothing done.
            bool moves = ++run % 3 == 0;
            return new Tier2Reply
            {
                JobId = job.JobId,
                State = "refused",
                Reason = "yielded",
                StreamRead = "sub",
                RanOut = !moves,
                ResumeFromUnixMs = moves ? job.FromUnixMs + 1000 : 0,
            };
        };

        for (int i = 0; i < Tier2Dispatcher.RanOutInARow * Tier2JobStore.MaxAttempts * 2; i++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        }

        Assert.Equal(0, _store.Status().Failed);
        Assert.Equal(1, _jobs.CountOf(Core, Tier2Classes.Recheck));
    }

    [Fact]
    public async Task An_ai_host_that_cannot_run_it_is_asked_again_a_while_later_and_not_for_ever()
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "unavailable" };

        await DispatchAsync();
        _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        await DispatchAsync();
        Assert.Single(_runner.Ran);

        for (int i = 1; i < Tier2JobStore.MaxAttempts; i++)
        {
            _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
            await DispatchAsync();
        }

        Assert.Equal(Tier2JobStore.MaxAttempts, _runner.Ran.Count);
        Assert.Equal(1, _store.Status().Failed);
    }

    [Fact]
    public async Task An_ai_host_whose_configuration_lags_loses_no_span()
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "module_off" };

        await DispatchAsync();

        Assert.Equal((1, 1), (_jobs.CountOf(Core, Tier2Classes.Recheck), _store.Status().Waiting));
        Assert.Equal(0, _store.Status().Failed);
    }

    [Fact]
    public async Task A_detector_short_of_time_does_not_hold_it_back_since_the_ai_host_paces_it()
    {
        _jobs.Enqueue("obj", "yard", "smart_search", Tier2Classes.Detection, T0, T0.AddSeconds(1));
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "done", DetectorBusy = true };
        await DispatchAsync();
        QueuedSpan();

        Reply();
        await DispatchAsync();
        Assert.Contains(_runner.Ran, job => job.Klass == Tier2Classes.Recheck);
    }

    [Fact]
    public async Task A_person_in_a_skipped_moment_becomes_a_detection_found_later_with_its_true_times()
    {
        QueuedSpan();
        Reply(Found());

        await DispatchAsync();

        ObjectRow row = Assert.Single(FoundObjects());
        Assert.Equal((T0.AddSeconds(10), T0.AddSeconds(14), "person", "sub"), (row.Start, row.End!.Value, row.Label, row.Stream!));
        Assert.Equal("yolo26n", row.Model);
        Assert.NotNull(row.BestFrameRef);
        Assert.NotNull(row.ReviewItemId);
        BoxEvent e = _logs.Events.Find(row.EventId!)!;
        Assert.True(FoundLater.Of(e.Data));

        // It was never live: a program that reads every change finds it, one that follows live does not.
        Assert.DoesNotContain(_logs.Events.ChangedAfter(0, 1000, live: true).Items, item => item.Event.Id == e.Id);
        Assert.Contains(_logs.Events.ChangedAfter(0, 1000, live: false).Items, item => item.Event.Id == e.Id);
        Assert.Equal((AnalysisSources.ServerAnalytics, "person", T0.AddSeconds(10), T0.AddSeconds(14)), (e.Source, e.Kind, e.StartUtc, e.EndUtc!.Value));
        RecheckStatus status = _store.Status();
        Assert.Equal((0, 1, 1), (status.Waiting, status.Looked, status.Found));
        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
    }

    [Theory]
    [InlineData(FeedShow.Detections)]
    [InlineData(FeedShow.All)]
    public async Task A_recheck_answered_three_days_after_its_moment_is_in_that_days_feed(FeedShow show)
    {
        // PR 460 review: a past day's feed bounds the id key by its time (FeedStore.IdTimeSlack). A recheck's event and object are made
        // long after their start; their ids still begin with the start, so the day's feed has them.
        QueuedSpan();
        _logs.Time.Advance(TimeSpan.FromDays(3));
        Reply(Found());
        await DispatchAsync();
        DateTimeOffset dayStart = new(T0.Year, T0.Month, T0.Day, 0, 0, 0, TimeSpan.Zero);
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, dayStart, dayStart.AddDays(1), null, 50);

        IReadOnlyList<FeedRow> rows = new FeedStore(_logs.Database).Page(show, query).Rows;

        FeedRow row = Assert.Single(rows);
        Assert.Equal(T0.AddSeconds(10), row.Start);
        Assert.True(row.FoundLater);
    }

    [Theory]
    [InlineData(FeedShow.Detections)]
    [InlineData(FeedShow.All)]
    public async Task The_feed_says_which_detections_were_found_later(FeedShow show)
    {
        Live(100, 104, box: There);
        QueuedSpan();
        Reply(Found());
        await DispatchAsync();
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 50);

        IReadOnlyList<FeedRow> rows = new FeedStore(_logs.Database).Page(show, query).Rows;

        Assert.Equal([false, true], rows.Select(row => row.FoundLater));
    }

    [Fact]
    public async Task A_moment_a_track_already_covers_makes_no_duplicate()
    {
        Live(8, 16);
        _sweep.Take(Span(10, 10.2));
        _sweep.Pass();
        Reply(Found());

        // A track in view is no reason not to look: the look finds it again, and it is not stored twice.
        Assert.Single(await DispatchAsync());
        Assert.Single(FoundObjects());
        Assert.Equal((1, 0), (_store.Status().Looked, _store.Status().Found));
    }

    [Fact]
    public async Task A_late_kept_track_the_second_look_found_already_joins_it_and_someone_elsewhere_is_their_own()
    {
        // The second look found a person in skipped frames while their live track was still short of the moved test; the move then ended that track,
        // reported late. One person, one event: the found-later one is now kept late, so its footage counts and search does not call it found later.
        _sweep.Take(Span(10, 10.2));
        _sweep.Pass();
        Reply(Found());
        await DispatchAsync();
        ObjectRow found = Assert.Single(FoundObjects());

        using var ingest = new AnalysisResultsIngest(_objects, _logs.Open, _frames, new FakeAiHost(), "0123456789abcdef", _logs.Time, _logs.Loggers, settings: _settings);
        TrackChange late = AnalysisResultsIngestTests.Track("ended", start: T0.AddSeconds(9), end: T0.AddSeconds(14), box: PathAt(Here, 5));
        late.LateKept = true;
        ingest.Apply(new AnalysisResult { Track = late });

        Assert.Single(FoundObjects());
        BoxEvent joined = _logs.Events.Find(found.EventId!)!;
        Assert.True(LateKept.Of(joined.Data));
        Assert.False(FoundLater.Of(joined.Data));
        using (Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect())
        using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT found_later FROM events WHERE id = $id;";
            command.Parameters.AddWithValue("$id", joined.Id);
            Assert.Equal(0L, (long)command.ExecuteScalar()!);
        }

        // Someone elsewhere in the picture at the same time is a person of their own.
        TrackChange other = AnalysisResultsIngestTests.Track("ended", trackId: $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:2", start: T0.AddSeconds(9), end: T0.AddSeconds(14), box: PathAt(There, 5));
        other.LateKept = true;
        ingest.Apply(new AnalysisResult { Track = other });
        Assert.Equal(2, FoundObjects().Count);
    }

    [Fact]
    public async Task Someone_else_during_a_tracked_moment_is_found()
    {
        Live(8, 16, box: There);
        _sweep.Take(Span(10, 10.2));
        _sweep.Pass();
        Reply(Found());

        await DispatchAsync();

        Assert.Equal(2, FoundObjects().Count);
    }

    [Fact]
    public async Task A_track_that_began_hours_earlier_is_still_known()
    {
        Live(-7200, 20);
        QueuedSpan(5, 15);
        Reply(Found(10, 14));

        await DispatchAsync();

        Assert.Single(FoundObjects());
    }

    [Fact]
    public async Task A_track_still_open_since_hours_ago_is_still_known()
    {
        ObjectRow open = Live(-7200, -7190, open: true);
        byte[] everywhere = PathCodec.WriteBoxes([.. Enumerable.Range(0, 9).Select(i => (7200_000 + (i * 1000) + 3000, Here))]);
        _objects.UpsertDetector(open with { BoxPath = everywhere });
        QueuedSpan(5, 15);
        Reply(Found(4, 10));

        await DispatchAsync();

        Assert.Single(FoundObjects(T0.AddHours(-3)));
    }

    [Fact]
    public async Task A_vehicle_called_a_car_then_a_truck_is_one_vehicle()
    {
        Live(9, 13, label: "car");
        QueuedSpan(5, 20);
        Reply(Found(10, 13, label: "truck"));

        await DispatchAsync();

        Assert.Single(FoundObjects());
    }

    [Fact]
    public async Task A_track_seen_in_the_same_place_at_the_same_time_is_not_stored_again()
    {
        Live(9, 11);
        QueuedSpan(5, 20);
        Reply(Found(10, 14));

        await DispatchAsync();

        Assert.Single(FoundObjects());
        Assert.Equal(0, _store.Status().Found);
    }

    [Fact]
    public async Task Someone_else_elsewhere_at_that_moment_is_found()
    {
        Live(9, 11, box: There);
        QueuedSpan(5, 20);
        Reply(Found(10, 14, box: Here));

        await DispatchAsync();

        Assert.Equal(2, FoundObjects().Count);
    }

    [Fact]
    public async Task Another_kind_of_object_in_the_same_place_is_found()
    {
        Live(9, 11, label: "vehicle");
        QueuedSpan(5, 20);
        Reply(Found(10, 14));

        await DispatchAsync();

        Assert.Equal(2, FoundObjects().Count);
    }

    [Fact]
    public async Task A_job_run_twice_adds_nothing_the_second_time()
    {
        QueuedSpan();
        Reply(Found());
        await DispatchAsync();

        QueuedSpan(30, 32);
        Reply(Found());
        await DispatchAsync();

        Assert.Single(FoundObjects());
    }

    [Fact]
    public void Two_tracks_are_one_object_only_with_their_boxes_together_in_time()
    {
        byte[] path = PathAt(Here);

        Assert.True(FoundLater.SameObject(path, T0, PathAt(Here), T0.AddSeconds(1)));
        Assert.False(FoundLater.SameObject(path, T0, PathAt(There), T0));
        Assert.False(FoundLater.SameObject(path, T0, PathAt(Here), T0.AddSeconds(30)));
        Assert.False(FoundLater.SameObject(null, T0, path, T0));
    }

    [Fact]
    public void Someone_following_on_the_same_path_is_another_object()
    {
        // Two seconds behind: at every moment a fifth of the picture back, where the other was before.
        Assert.False(FoundLater.SameObject(Walk(0), T0.AddSeconds(2), Walk(0), T0));
        Assert.True(FoundLater.SameObject(Walk(0), T0, Walk(0), T0));
    }

    [Fact]
    public void Someone_crossing_another_for_a_moment_is_another_object()
    {
        // One goes right, the other stands where the walker passes at 2 s.
        byte[] standing = PathAt(new Box(0.2f, 0.2f, 0.3f, 0.8f), 6);

        Assert.False(FoundLater.SameObject(Walk(0), T0, standing, T0));
    }

    [Fact]
    public void One_moment_together_says_nothing()
    {
        Assert.False(FoundLater.SameObject(PathAt(Here, 4), T0, PathAt(Here, 4), T0.AddSeconds(4.5)));
    }

    [Theory]
    [InlineData("car", "truck", true)]
    [InlineData("vehicle", "bus", true)]
    [InlineData("dog", "animal", true)]
    [InlineData("person", "vehicle", false)]
    public void Labels_are_compared_by_their_class(string a, string b, bool same) => Assert.Equal(same, FoundLater.SameClass(a, b));

    [Fact]
    public async Task What_is_found_later_tells_no_one_and_keeps_no_footage()
    {
        QueuedSpan();
        Reply(Found());
        var opened = new List<ReviewItemRow>();
        _objects.ItemStarted = opened.Add;

        await DispatchAsync();
        await Task.Delay(50);

        ObjectRow row = Assert.Single(FoundObjects());
        lock (_published)
        {
            Assert.Empty(_published);
        }

        Assert.Empty(opened);
        Assert.False(_objects.IsAlert(row.ReviewItemId!));
        Assert.Empty(_logs.Events.FootageRows(null, [(AnalysisSources.ServerAnalytics, null)]));
        Assert.Empty(_logs.Events.OpenEvents());
    }

    [Fact]
    public void The_live_event_of_the_same_kind_still_keeps_its_footage()
    {
        Live(10, 12);

        Assert.Single(_logs.Events.FootageRows(null, [(AnalysisSources.ServerAnalytics, null)]));
    }

    [Fact]
    public async Task A_kind_the_camera_does_not_record_is_not_stored()
    {
        Assert.True(_settings.SaveGlobal(new SettingsLayer
        {
            TimeZone = "Etc/UTC",
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [EventRecordPaths.Prefix + AnalysisSources.ServerAnalytics + ".person"] = false },
        }).IsSaved);
        QueuedSpan();
        Reply(Found());

        await DispatchAsync();

        Assert.Empty(FoundObjects());
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("start_gone")]
    [InlineData("empty")]
    public async Task Footage_gone_when_it_is_read_is_dropped_and_counted(string reason)
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "no_footage", Reason = reason };

        await DispatchAsync();

        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
        RecheckStatus status = _store.Status();
        Assert.Equal((0, 1), (status.Waiting, status.FootageGone));
        Assert.Equal(1, _jobs.Usage(Now.AddHours(-1)).Single().Skipped[Tier2JobStore.FootageGone]);
    }

    [Fact]
    public async Task Footage_neither_stream_holds_is_dropped_and_counted_without_asking_the_ai_host()
    {
        Footage(sub: [], main: []);
        QueuedSpan();

        Assert.Empty(await DispatchAsync());

        Assert.Equal(1, _store.Status().FootageGone);
        Assert.Equal(0, _store.Status().Waiting);
    }

    [Fact]
    public async Task A_job_that_keeps_failing_is_given_up_and_counted_and_its_span_is_kept_but_not_queued_again()
    {
        QueuedSpan();
        _runner.Answer = job => new Tier2Reply { JobId = job.JobId, State = "failed", Reason = "decoder" };

        for (int i = 0; i < Tier2JobStore.MaxAttempts; i++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.RetryAfter);
        }

        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
        RecheckStatus status = _store.Status();
        Assert.Equal((1, 0, 1), (status.Failed, status.Waiting, status.Parked));

        // Kept and shown, never lost; but a span that fails for a real reason (a decode error) is not tried for ever: the sweep queues nothing.
        _sweep.Pass();
        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
        Assert.Equal(Tier2JobStore.MaxAttempts, _runner.Ran.Count);
    }

    [Fact]
    public async Task A_second_look_refused_its_read_waits_for_the_grant_and_loses_no_span()
    {
        QueuedSpan();
        bool granted = false;
        _runner.Answer = job => granted
            ? new Tier2Reply { JobId = job.JobId, State = "done", WallSeconds = 1, StreamRead = "sub" }
            : new Tier2Reply { JobId = job.JobId, State = "refused", Reason = "read_not_allowed" };

        for (int i = 0; i < Tier2JobStore.MaxAttempts + 2; i++)
        {
            await DispatchAsync();
            _logs.Time.Advance(Tier2Dispatcher.ModuleOffAfter);
        }

        Assert.Equal(Tier2JobStore.MaxAttempts + 2, _runner.Ran.Count);
        Assert.Equal((1, 1, 0), (_jobs.CountOf(Core, Tier2Classes.Recheck), _store.Status().Waiting, _store.Status().Failed));

        granted = true;
        await DispatchAsync();

        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
        Assert.Equal((0, 1, 0), (_store.Status().Waiting, _store.Status().Looked, _store.Status().Failed));
    }

    [Fact]
    public void A_failed_span_stays_stored_parked_and_is_not_due_again()
    {
        _store.Add(Camera, T0.AddSeconds(10), T0.AddSeconds(12), 3);
        SkippedSpan span = Assert.Single(_store.Due([Camera], Now, 10));
        _store.Queued(span.Id, "job-1");

        _store.Settled("job-1", Camera, RecheckStore.Failed);

        Assert.Empty(_store.Due([Camera], Now, 10));
        RecheckStatus status = _store.Status();
        Assert.Equal((0, 1, 1), (status.Waiting, status.Parked, status.Failed));

        // Settled again: nothing changes, nothing is counted twice.
        _store.Settled("job-1", Camera, RecheckStore.Failed);
        _store.Tidy([Camera]);
        status = _store.Status();
        Assert.Equal((0, 1, 1), (status.Waiting, status.Parked, status.Failed));
        Assert.Empty(_store.Due([Camera], Now, 10));
    }

    [Fact]
    public void A_new_span_never_joins_a_parked_one()
    {
        _store.Add(Camera, T0.AddSeconds(10), T0.AddSeconds(12), 3);
        _store.Queued(Assert.Single(_store.Due([Camera], Now, 10)).Id, "job-1");
        _store.Settled("job-1", Camera, RecheckStore.Failed);

        _store.Add(Camera, T0.AddSeconds(13), T0.AddSeconds(14), 2);

        SkippedSpan fresh = Assert.Single(_store.Due([Camera], Now, 10));
        Assert.Equal((T0.AddSeconds(13), 2), (fresh.From, fresh.Frames));
        Assert.Equal((1, 1), (_store.Status().Waiting, _store.Status().Parked));
    }

    [Fact]
    public void Parked_spans_go_first_when_a_camera_is_full_and_are_not_counted_again()
    {
        _store.Add(Camera, T0, T0, 1);
        _store.Queued(Assert.Single(_store.Due([Camera], Now, 10)).Id, "job-1");
        _store.Settled("job-1", Camera, RecheckStore.Failed);

        for (int i = 1; i <= RecheckStore.MaxPerCamera; i++)
        {
            _store.Add(Camera, T0.AddSeconds(i * 10), T0.AddSeconds(i * 10), 1);
        }

        // The parked span went, not a waiting one, and only waiting spans pushed out are counted too many.
        RecheckStatus status = _store.Status();
        Assert.Equal((RecheckStore.MaxPerCamera, 0, 0, 1), (status.Waiting, status.Parked, status.TooMany, status.Failed));
    }

    [Fact]
    public void The_migration_keeps_every_span_waiting()
    {
        string path = Path.Combine(_logs.Directory.Path, "before-parked.sqlite");
        using (LogDatabase older = LogDatabase.Open(path, _logs.Time, NullLogger.Instance, [.. LogDatabase.Migrations.SkipLast(1)]))
        {
            older.Write((connection, transaction) =>
            {
                using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"INSERT INTO skipped_spans (camera_id, from_ms, to_ms, frames) VALUES ('{Camera}', {T0.ToUnixTimeMilliseconds()}, {T0.AddSeconds(2).ToUnixTimeMilliseconds()}, 3);";
                return command.ExecuteNonQuery();
            });
        }

        using LogDatabase database = LogDatabase.Open(path, _logs.Time, NullLogger.Instance);
        var store = new RecheckStore(database, _logs.Time);

        Assert.Single(store.Due([Camera], Now, 10));
        Assert.Equal((1, 0), (store.Status().Waiting, store.Status().Parked));
    }

    [Fact]
    public void Settling_a_looked_job_deletes_its_own_span_alone_by_id_and_again_deletes_nothing()
    {
        // Far enough apart not to join: one per job, and one of another camera.
        _store.Add(Camera, T0.AddSeconds(10), T0.AddSeconds(12), 3);
        _store.Add(Camera, T0.AddSeconds(100), T0.AddSeconds(102), 3);
        _store.Add(Camera, T0.AddSeconds(200), T0.AddSeconds(202), 3);
        _store.Add("yard", T0.AddSeconds(10), T0.AddSeconds(12), 3);
        long[] gate = [.. _store.Due([Camera], Now, 10).Select(span => span.Id).Order()];
        long yard = Assert.Single(_store.Due(["yard"], Now, 10)).Id;
        _store.Queued(gate[0], "job-1");
        _store.Queued(gate[1], "job-10");
        _store.Queued(gate[2], "job-");
        _store.Queued(yard, "job-1-yard");

        _store.Settled("job-1", Camera, RecheckStore.Looked);

        Assert.Equal((3, 1), (_store.Status().Waiting, _store.Status().Looked));
        _store.Tidy([Camera, "yard"]);
        Assert.Equal([gate[1], gate[2], yard], _store.Due([Camera, "yard"], Now, 10).Select(span => span.Id).Order());

        _store.Settled("job-1", Camera, RecheckStore.Looked);
        Assert.Equal((3, 1), (_store.Status().Waiting, _store.Status().Looked));
    }

    [Fact]
    public void With_the_option_off_no_span_is_kept_and_no_job_made()
    {
        _on = [];

        _sweep.Take(Span(10, 12));
        _sweep.Pass();

        Assert.Equal(0, _store.Status().Waiting);
        Assert.Empty(_jobs.Backlog());
        Assert.Null(_results.Status());
    }

    [Fact]
    public void With_the_option_off_a_pass_writes_nothing()
    {
        _on = [];
        using Microsoft.Data.Sqlite.SqliteConnection watching = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand version = watching.CreateCommand();
        version.CommandText = "PRAGMA data_version;";
        object? before = version.ExecuteScalar();

        _sweep.Pass();

        // The number moves when another connection commits a change.
        Assert.Equal(before, version.ExecuteScalar());
        _store.Add(Camera, T0, T0, 1);
        Assert.NotEqual(before, version.ExecuteScalar());
    }

    [Fact]
    public void What_is_added_to_a_detection_found_later_tells_no_one()
    {
        var data = new Dictionary<string, string> { [FoundLater.Data] = FoundLater.Yes, [EventEnrichment.KeyOf("smart_search")] = EventEnrichment.Json(new Dictionary<string, string>(), new Dictionary<string, double>(), [], 0.9, 1) };
        var e = new BoxEvent("e", AnalysisSources.ServerAnalytics, "person", Camera, EventSeverity.Info, Now, Now, "Detector", data);

        Assert.True(EventEnrichment.IsQuiet(data));
        Assert.False(EventEnrichment.MayTell(e, Now));
    }

    [Fact]
    public void Turning_the_option_off_drops_what_waited_and_what_was_queued()
    {
        QueuedSpan();
        _sweep.Take(Span(100, 101));

        _on = [];
        _sweep.Pass();

        Assert.Equal(0, _store.Status().Waiting);
        Assert.Equal(0, _jobs.CountOf(Core, Tier2Classes.Recheck));
    }

    [Fact]
    public async Task A_job_still_queued_is_not_sent_once_its_camera_stopped_asking()
    {
        Tier2Candidate queued = QueuedSpan();
        _on = [];

        await DispatchAsync();

        Assert.Empty(_runner.Ran);
        Assert.True(_jobs.Exists(queued.Id));

        // Turned back on before the sweep came by: nothing was lost.
        _on = [Camera];
        _logs.Time.Advance(Tier2Dispatcher.RecheckBackOff);
        Reply();
        await DispatchAsync();
        Assert.Single(_runner.Ran);
    }

    [Fact]
    public async Task What_a_running_look_found_is_not_stored_once_its_camera_stopped_asking()
    {
        Tier2Candidate queued = QueuedSpan();
        Reply(Found());
        _runner.Hold = true;
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 1);

        // The sweep has not been by yet, so the job is still there when the answer comes.
        _on = [];
        _runner.Release();
        await _dispatcher.IdleAsync();

        Assert.Empty(FoundObjects());
        Assert.True(_jobs.Exists(queued.Id));
    }

    [Fact]
    public async Task An_answer_for_a_job_the_option_took_away_is_let_go()
    {
        QueuedSpan();
        Reply(Found());
        _runner.Hold = true;
        await _dispatcher.PassAsync(default);
        RuntimeRigUntil(() => _runner.Started.Count == 1);

        _on = [];
        _sweep.Pass();
        _runner.Release();
        await _dispatcher.IdleAsync();

        Assert.Empty(FoundObjects());
    }

    [Fact]
    public void Spans_of_a_job_gone_from_the_queue_wait_again()
    {
        Tier2Candidate job = QueuedSpan();
        _jobs.Complete(job.Id);

        _sweep.Pass();

        Assert.NotEqual(job.Id, Assert.Single(_jobs.Ready()).Id);
        Assert.Equal(1, _store.Status().Waiting);
    }

    [Fact]
    public async Task With_the_option_off_the_status_says_nothing_whatever_was_counted()
    {
        QueuedSpan();
        Reply(Found());
        await DispatchAsync();
        Assert.NotNull(_results.Status());

        _on = [];

        Assert.Null(_results.Status());
    }

    [Fact]
    public void A_change_of_a_detection_found_later_is_read_by_no_rule()
    {
        var e = new BoxEvent("e", AnalysisSources.ServerAnalytics, "person", Camera, EventSeverity.Info, Now, null, "Detector", new Dictionary<string, string> { [FoundLater.Data] = FoundLater.Yes });

        Assert.False(Bullseye.Control.Host.Alerts.EventRules.Reads(new EventChange(e, EventPhase.Started)));
    }

    [Fact]
    public async Task The_status_says_what_waits_and_what_came_of_it()
    {
        _sweep.Take(Span(100, 110));
        QueuedSpan(10, 12);
        Reply(Found());
        await DispatchAsync();

        RecheckStatus status = _results.Status()!;
        Assert.Equal(1, status.Waiting);
        Assert.Equal(2, status.WaitingSeconds);
        Assert.Equal(1, status.Found);
    }

    [Fact]
    public void The_setting_is_off_by_default_and_each_camera_may_say_otherwise()
    {
        Assert.False(_settings.ResolveGlobal().Settings.DetectionRecheckSkipped);
        Assert.Contains(SettingCatalog.All, info => info.Path == SettingPaths.DetectionRecheckSkipped);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { DetectionRecheckSkipped = true }, SettingLayer.Camera));
        Assert.True(SettingsResolver.Resolve(BuiltInDefaults.Settings, SettingsLayer.Empty, new SettingsLayer { DetectionRecheckSkipped = true }).Settings.DetectionRecheckSkipped);
        Assert.False(SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { DetectionRecheckSkipped = true }, new SettingsLayer { DetectionRecheckSkipped = false }).Settings.DetectionRecheckSkipped);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void The_ai_host_is_told_only_for_a_camera_with_the_option_and_the_detector_on(bool option, bool detector, bool told)
    {
        EffectiveSettings settings = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { DetectionRecheckSkipped = option, DetectionEnabled = detector }).Settings;

        AnalysisConfiguration wire = AnalysisWire.ToWire(AnalysisConfigurationBuilder.Build("site", settings, [new AnalysisCameraInput(Camera, settings, false, [])]), 1);

        Assert.Equal(told, Assert.Single(wire.Cameras).RecheckSkipped);
    }

    private static void RuntimeRigUntil(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }

    private List<string> RecheckWaits()
    {
        lock (_said)
        {
            return [.. _said.Where(line => line.StartsWith("The second look at skipped moments waits", StringComparison.Ordinal))];
        }
    }

    private sealed class Said(List<string> lines) : Microsoft.Extensions.Logging.ILogger<Tier2Dispatcher>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lines)
            {
                lines.Add(formatter(state, exception));
            }
        }
    }

    private sealed class Runner : ITier2Runner
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<Tier2Job> Ran { get; } = [];

        public System.Collections.Concurrent.ConcurrentQueue<Tier2Job> Started { get; } = new();

        public bool Hold { get; set; }

        public Func<Tier2Job, Tier2Reply> Answer { get; set; } = job => new Tier2Reply { JobId = job.JobId, State = "done" };

        public void Release() => _gate.TrySetResult();

        public async Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
        {
            lock (Ran)
            {
                Ran.Add(job);
            }

            Started.Enqueue(job);
            if (Hold)
            {
                await _gate.Task.WaitAsync(cancellation);
            }

            return Answer(job);
        }
    }
}
