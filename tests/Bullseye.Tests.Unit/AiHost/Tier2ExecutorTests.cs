using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class Tier2ExecutorTests : IDisposable
{
    /// <summary>The recording's first frame; the clock stands an hour later, so no window waits.</summary>
    private static readonly DateTimeOffset T0 = new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0.AddHours(1));
    private readonly FakeRecording _recording = new();
    private readonly List<FakeDecoder> _decoders = [];
    private readonly FakeTier2Family _plates = new("plates");
    private readonly FakeTier2Family _faces = new("faces", "face");
    private readonly Tier2ModelPool _pool;
    private readonly Tier2Executor _executor;
    private AnalysisConfiguration _configuration = new()
    {
        HwDecode = "software",
        Cameras =
        {
            new CameraAnalysis { CameraId = "gate", Modules = { "plates", "faces" } },
            new CameraAnalysis { CameraId = "yard" },
        },
    };

    public Tier2ExecutorTests()
    {
        _pool = new Tier2ModelPool([_plates, _faces], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        _executor = new Tier2Executor(_pool, _recording, _ => Decoder(), new FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
    }

    public void Dispose() => _pool.Dispose();

    [Fact]
    public void A_window_says_the_part_the_cut_took_clamped_into_the_frame_and_even()
    {
        float[] window = Tier2Executor.Window(new PixelRect(-3, 5, 101, 51), 100, 60);

        Assert.Equal([0f, 5f / 60, 98f / 100, 50f / 60], window);
        Assert.Empty(Tier2Executor.Window(new PixelRect(99, 0, 5, 5), 100, 60));
    }

    [Fact]
    public async Task A_moment_whose_own_unit_gives_no_frame_runs_the_frame_before_it()
    {
        // 1.25 s is unit 12; it does not decode, so unit 11, decoded whole, is the frame run.
        _recording.Damaged.Add(12);

        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1250]), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(1, _plates.Runs);
        Assert.Contains("decode 11", _decoders.SelectMany(d => d.Calls));
    }

    [Fact]
    public async Task A_job_sent_to_the_sub_stream_reads_it_at_the_moment_itself_and_says_so()
    {
        Tier2Job job = Job(moments: [1250]);
        job.ReadStream = "sub";

        Tier2Reply reply = await _executor.RunAsync(job, default);

        RecordedWindow window = Assert.Single(_recording.Windows);
        Assert.Equal(RecordedRole.Sub, window.Role);
        Assert.Equal(T0.AddMilliseconds(1250), window.From);
        Assert.Equal((Tier2States.Done, "sub"), (reply.State, reply.StreamRead));
    }

    [Fact]
    public async Task A_job_reads_the_main_stream_unless_it_is_told_otherwise()
    {
        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1250]), default);

        Assert.Equal(RecordedRole.Main, Assert.Single(_recording.Windows).Role);
        Assert.Equal("main", reply.StreamRead);
    }

    [Fact]
    public async Task A_job_decodes_only_the_moments_it_asks_for_plus_their_GOP()
    {
        // 10 fps, a keyframe every second. 1.25 s needs frames 10-12; 5.0 s is a keyframe and needs only itself.
        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1250, 5000]), default);

        Assert.Equal(Tier2States.Done, reply.State);
        // The units before the last two of a moment are decoded for their references only.
        Assert.Equal(
            ["reference 10", "decode 11", "decode 12", "decode 50"],
            _decoders.SelectMany(d => d.Calls).Where(c => c.StartsWith("decode", StringComparison.Ordinal) || c.StartsWith("reference", StringComparison.Ordinal)));
        Assert.Equal(2, _plates.Runs);
        // Each read carries its frame's own time: 1.25 s falls on the frame of 1.2 s.
        Assert.Equal([T0.AddMilliseconds(1200).ToUnixTimeMilliseconds(), T0.AddMilliseconds(5000).ToUnixTimeMilliseconds()], reply.Enrichments.Select(e => e.AtUnixMs));
        Enrichment first = reply.Enrichments[0];
        Assert.Equal("plate", first.Kind);
        Assert.Equal("fake-plates", first.Model);
        Assert.False(first.CropJpeg.IsEmpty);
        Assert.False(first.ContextJpeg.IsEmpty);
        // Where each picture was cut from, in fractions of the frame, for the privacy masks the control host lays over them.
        Assert.Equal(4, first.ContextWindow.Count);
        Assert.Equal(4, first.CropWindow.Count);
        Assert.All(first.ContextWindow.Concat(first.CropWindow), value => Assert.InRange(value, 0f, 1f));
    }

    [Fact]
    public async Task The_main_stream_is_read_at_the_moment_plus_the_offset_with_the_grant_passed_through()
    {
        Tier2Job job = Job(moments: [2000]);
        job.SubToMainOffsetMs = 300;
        job.ReadGrant = "grant-1";

        Tier2Reply reply = await _executor.RunAsync(job, default);

        RecordedWindow window = Assert.Single(_recording.Windows);
        Assert.Equal(T0.AddMilliseconds(2300), window.From);
        Assert.Equal("grant-1", window.Grant);
        Assert.Equal(T0.AddMilliseconds(2000).ToUnixTimeMilliseconds(), Assert.Single(reply.Enrichments).AtUnixMs);
    }

    [Fact]
    public async Task On_an_unmeasured_camera_each_moment_is_scanned_500_ms_either_side()
    {
        Tier2Job job = Job(moments: [2000]);
        job.WidenMs = 500;

        Tier2Reply reply = await _executor.RunAsync(job, default);

        RecordedWindow window = Assert.Single(_recording.Windows);
        Assert.Equal((T0.AddMilliseconds(1500), T0.AddMilliseconds(2500)), (window.From, window.To));
        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(2, _plates.Runs);
    }

    [Fact]
    public async Task A_widened_job_s_frame_carries_the_track_s_reach()
    {
        // The car moves an eighth of the picture every 250 ms; the frames run at 1.5 and 2.0 s, each 500 ms either side.
        Tier2Job job = Job(moments: [2000]);
        job.WidenMs = 500;
        job.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes(MovingPath(first: 1000, every: 250, count: 7)));
        List<(DateTimeOffset At, PixelRect? Reach)> seen = [];
        _plates.OnRun = frame => seen.Add((frame.At, frame.Reach));

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        // Each frame's reach is centred on its own moment, not the job's: from 1.0 to 2.0 s, then from 1.5 to 2.5 s (1920 × 1080).
        Assert.Equal(
            [(T0.AddMilliseconds(1500), (PixelRect?)new PixelRect(0, 405, 1200, 270)), (T0.AddMilliseconds(2000), new PixelRect(480, 405, 1200, 270))],
            seen);
    }

    [Fact]
    public async Task A_measured_job_s_reach_uses_the_least_slack()
    {
        // Records every 100 ms from 1.7 to 2.3 s; the measured job's frame at 2.0 s reaches 150 ms either side (1.9, 2.0 and 2.1 s) and the records
        // bracketing that window (1.8 and 2.2 s), never 1.7 or 2.3 s.
        Tier2Job job = Job(moments: [2000]);
        job.BoxPath = ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes(MovingPath(first: 1700, every: 100, count: 7)));
        PixelRect? reach = null;
        _plates.OnRun = frame => reach = frame.Reach;

        await _executor.RunAsync(job, default);

        Assert.Equal(TimeSpan.FromMilliseconds(150), new Tier2Limits().ReachSlack);
        Assert.Equal(new PixelRect(240, 405, 1200, 270), reach);
    }

    [Fact]
    public async Task Ignored_regions_reach_the_family_in_pixels()
    {
        Tier2Job job = Job(moments: [2000]);
        job.IgnoredRegions.Add(new IgnoredRegion { Id = "p1", Box = new FrameBox { X1 = 0.75f, Y1 = 0f, X2 = 0.95f, Y2 = 0.05f } });
        IReadOnlyList<Tier2Ignored>? seen = null;
        _plates.OnRun = frame => seen = frame.Ignored;

        await _executor.RunAsync(job, default);

        // A 1920 x 1080 frame.
        Assert.Equal([new Tier2Ignored("p1", new PixelRect(1440, 0, 384, 54))], seen);
    }

    [Fact]
    public async Task Hits_go_back_on_the_reply_once_each()
    {
        Tier2Job job = Job(moments: [1000, 2000]);
        job.IgnoredRegions.Add(new IgnoredRegion { Id = "p1", Box = new FrameBox { X1 = 0.75f, Y1 = 0f, X2 = 0.95f, Y2 = 0.05f } });
        job.IgnoredRegions.Add(new IgnoredRegion { Id = "p2", Box = new FrameBox { X1 = 0f, Y1 = 0.9f, X2 = 0.2f, Y2 = 0.95f } });
        int frames = 0;
        _plates.OnRun = frame =>
        {
            frames++;
            frame.IgnoredHit?.Invoke("p1");
        };

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(2, frames);
        Assert.Equal(["p1"], reply.IgnoredHits);
    }

    /// <summary>A box an eighth of the picture wide, a quarter high, moving an eighth to the right at each record (exact after the path's quantising).</summary>
    private static List<(int Ms, Bullseye.Ai.Domain.Detection.Box Box)> MovingPath(int first, int every, int count, int shift = 0) =>
        [.. Enumerable.Range(0, count).Select(k => (first + (k * every), new Bullseye.Ai.Domain.Detection.Box(0.125f * (k + shift), 0.375f, 0.125f * (k + shift + 1), 0.625f)))];

    [Fact]
    public async Task The_job_answers_with_the_plates_vote_and_their_least_height_comes_from_the_job()
    {
        var plates = new FakePlateFamily { PlateHeight = 30, Reads = [("AB12CD3", 0.9), ("A812CD3", 0.9), ("AB12CD3", 0.8)] };
        using var pool = new Tier2ModelPool([plates], new Tier2Limits(), _time, NullLogger.Instance, residentBytes: () => 0);
        var executor = new Tier2Executor(pool, _recording, _ => Decoder(), new FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);
        Tier2Job job = Job(moments: [1000, 2000, 3000]);
        job.Settings["plates.min_height"] = "24";

        Tier2Reply reply = await executor.RunAsync(job, default);

        // The vote, kept as the raw record, then the consensus of the three frames.
        Assert.Equal(2, reply.Enrichments.Count);
        Enrichment read = reply.Enrichments[0];
        Assert.Equal("""{"text":"AB12CD3","format":"unknown","unfitted":true}""", read.ValueJson);
        Assert.EndsWith(""","format":"unknown","unfitted":true,"consensus":3}""", reply.Enrichments[1].ValueJson, StringComparison.Ordinal);
        Assert.Equal("fake-plate-detect+fake-plate-ocr", read.Model);
        Assert.Equal(T0.AddMilliseconds(1000).ToUnixTimeMilliseconds(), read.AtUnixMs);
        Assert.False(read.CropJpeg.IsEmpty);

        // Taller than the plates: nothing is read.
        job.Settings["plates.min_height"] = "31";
        Tier2Reply none = await executor.RunAsync(job, default);
        Assert.Equal(Tier2States.Done, none.State);
        Assert.Empty(none.Enrichments);
        Assert.Equal(3, plates.ReadCount);
    }

    [Fact]
    public async Task Without_moments_the_window_is_run_every_scan_step()
    {
        Tier2Reply reply = await _executor.RunAsync(Job(moments: []), default);

        // 1.0 to 3.0 s: frames every 100 ms, run every 500 ms: 1.0, 1.5, 2.0, 2.5.
        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(4, _plates.Runs);
    }

    [Fact]
    public async Task Models_unload_after_120_seconds_without_a_job()
    {
        await _executor.RunAsync(Job(moments: [1000]), default);
        Assert.Equal(1, _plates.Loads);
        Assert.Equal("loaded", Status("plates").State);

        _time.Advance(TimeSpan.FromSeconds(119));
        Assert.Equal(0, _plates.Unloads);

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, _plates.Unloads);
        Assert.Equal("idle", Status("plates").State);

        await _executor.RunAsync(Job(moments: [1000]), default);
        Assert.Equal(2, _plates.Loads);
    }

    [Fact]
    public async Task An_idle_unload_never_disposes_the_models_a_job_that_starts_meanwhile_runs_on()
    {
        await _executor.RunAsync(Job(moments: [1000]), default);
        Tier2Reply? meanwhile = null;

        // A job starts between the idle check and the dispose: the seam runs it right there.
        _pool.OnIdleUnloading = _ => meanwhile = _executor.RunAsync(Job(moments: [1000]), default).GetAwaiter().GetResult();
        _time.Advance(TimeSpan.FromSeconds(120));
        _pool.OnIdleUnloading = null;

        Assert.Equal(Tier2States.Done, meanwhile?.State);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job(moments: [1000]), default)).State);
        Assert.Equal(2, _plates.Loads);
        Assert.Equal(1, _plates.Unloads);
        Assert.Equal(0, _plates.RunsOnDisposed);
    }

    [Fact]
    public async Task Anything_else_that_throws_in_a_job_fails_it_as_the_modules_and_never_the_call()
    {
        var executor = new Tier2Executor(_pool, _recording, _ => Decoder(), new ThrowingJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance);

        Tier2Reply reply = await executor.RunAsync(Job(moments: [1000]), default);

        Assert.Equal(Tier2States.Failed, reply.State);
        Assert.Equal(Tier2Reasons.ModuleFailed, reply.Reason);
        Assert.Equal(1, Status("plates").Restarts);
    }

    [Fact]
    public async Task A_family_that_throws_fails_the_job_and_counts_a_restart()
    {
        _plates.Throws = new InvalidOperationException("broken");

        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1000]), default);

        Assert.Equal(Tier2States.Failed, reply.State);
        Assert.Equal(Tier2Reasons.Model, reply.Reason);
        Assert.Equal(1, Status("plates").Restarts);
        Assert.Equal(1, _plates.Unloads);
    }

    [Fact]
    public async Task A_job_for_a_module_off_on_the_camera_is_refused()
    {
        Tier2Job job = Job(moments: [1000]);
        job.CameraId = "yard";

        Tier2Reply reply = await _executor.RunAsync(job, default);

        Assert.Equal(Tier2States.Refused, reply.State);
        Assert.Equal(Tier2Reasons.ModuleOff, reply.Reason);
        Assert.Empty(_recording.Windows);
        Assert.Equal(0, _plates.Loads);
    }

    [Fact]
    public async Task A_configuration_from_a_control_host_before_modules_parses_and_refuses_every_job()
    {
        byte[] old = new AnalysisConfiguration { Version = 3, Cameras = { new CameraAnalysis { CameraId = "gate", Detector = true } } }.ToByteArray();
        _configuration = AnalysisConfiguration.Parser.ParseFrom(old);

        Tier2Reply reply = await _executor.RunAsync(Job(moments: [1000]), default);

        Assert.Equal(Tier2Reasons.ModuleOff, reply.Reason);
    }

    [Fact]
    public async Task A_module_that_keeps_failing_is_cut_off_alone_and_tried_again_later()
    {
        _plates.Throws = new InvalidOperationException("broken");
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(Tier2States.Failed, (await _executor.RunAsync(Job(moments: [1000]), default)).State);
        }

        Tier2Reply cut = await _executor.RunAsync(Job(moments: [1000]), default);
        Assert.Equal(Tier2States.Refused, cut.State);
        Assert.Equal(Tier2Reasons.ModuleFailed, cut.Reason);
        Assert.Equal("failed", Status("plates").State);

        // The other module runs on.
        Tier2Reply faces = await _executor.RunAsync(Job(moments: [1000], module: "faces"), default);
        Assert.Equal(Tier2States.Done, faces.State);

        // After the breaker's time one job is let through; it goes, and the module is back.
        _plates.Throws = null;
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job(moments: [1000]), default)).State);
        Assert.Equal("loaded", Status("plates").State);
    }

    [Fact]
    public async Task A_job_past_its_time_limit_fails_and_its_slot_frees_only_when_the_work_ends()
    {
        using var running = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _plates.OnRun = _ =>
        {
            running.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };

        Task<Tier2Reply> stuck = _executor.RunAsync(Job(moments: [1000]), default);
        Assert.True(running.Wait(TimeSpan.FromSeconds(30)));
        _time.Advance(TimeSpan.FromSeconds(30));
        Tier2Reply timedOut = await stuck.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(Tier2States.Failed, timedOut.State);
        Assert.Equal(Tier2Reasons.Timeout, timedOut.Reason);

        // Its work has not returned: the module is cut off and says since when; the other module runs on.
        Tier2Reply refused = await _executor.RunAsync(Job(moments: [1000]), default);
        Assert.Equal(Tier2Reasons.ModuleFailed, refused.Reason);
        Assert.Equal("failed", Status("plates").State);
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), Status("plates").StuckSinceUnixMs);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job(moments: [1000], module: "faces"), default)).State);

        // Past the breaker's time it stays off while the work is out, and runs again once the work returns.
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(Tier2Reasons.ModuleFailed, (await _executor.RunAsync(Job(moments: [1000]), default)).Reason);
        _plates.OnRun = null;
        release.Set();
        await _time.UntilAsync(_ => Status("plates").StuckSinceUnixMs == 0);
        Assert.Equal(Tier2States.Done, (await _executor.RunAsync(Job(moments: [1000]), default)).State);
    }

    [Fact]
    public async Task Footage_answers_are_the_jobs_and_never_count_against_the_module()
    {
        _recording.Reason = "busy";
        _recording.Empty = true;
        Tier2Reply busy = await _executor.RunAsync(Job(moments: [1000]), default);
        Assert.Equal(Tier2States.Refused, busy.State);
        Assert.Equal(Tier2Reasons.ReadBusy, busy.Reason);

        _recording.Reason = "gone";
        for (int i = 0; i < 4; i++)
        {
            Tier2Reply gone = await _executor.RunAsync(Job(moments: [1000]), default);
            Assert.Equal(Tier2States.NoFootage, gone.State);
            Assert.Equal("gone", gone.Reason);
        }

        Assert.NotEqual("failed", Status("plates").State);
        Assert.Equal(0, Status("plates").Restarts);
    }

    [Fact]
    public async Task An_unknown_module_or_an_empty_window_is_refused()
    {
        Assert.Equal(Tier2Reasons.UnknownModule, (await _executor.RunAsync(Job(moments: [1000], module: "lpr-x"), default)).Reason);
        Tier2Job empty = Job(moments: [1000]);
        empty.ToUnixMs = empty.FromUnixMs;
        Assert.Equal(Tier2Reasons.Invalid, (await _executor.RunAsync(empty, default)).Reason);
    }

    [Fact]
    public async Task The_status_and_the_worker_name_the_modules_this_worker_runs()
    {
        using var directory = new TempDirectory();
        using var queue = new ResultQueue();
        var service = new AiHostService(directory.Path, queue, "0000000000010123456789abcdef0123", NullLogger.Instance, tier2: _executor);

        AiStatusReply status = await service.GetStatus(new AiStatusRequest(), new AiHostServiceTests.FakeCallContext());

        Assert.Equal(["faces", "plates"], status.Modules.Select(m => m.Module));
        Assert.All(status.Modules, m => Assert.Equal("idle", m.State));
        Assert.Equal(["faces", "plates"], _pool.Modules);
    }

    [Fact]
    public async Task Without_an_executor_a_job_is_refused_unavailable()
    {
        using var directory = new TempDirectory();
        using var queue = new ResultQueue();
        var service = new AiHostService(directory.Path, queue, "0000000000010123456789abcdef0123", NullLogger.Instance);

        Tier2Reply reply = await service.RunTier2(Job(moments: [1000]), new AiHostServiceTests.FakeCallContext());

        Assert.Equal(Tier2States.Refused, reply.State);
        Assert.Equal(Tier2Reasons.Unavailable, reply.Reason);
    }

    private ModuleStatus Status(string module) => _pool.Status().Single(m => m.Module == module);

    private FakeDecoder Decoder()
    {
        var decoder = new FakeDecoder();
        _decoders.Add(decoder);
        return decoder;
    }

    [Fact]
    public async Task Under_a_live_spike_the_start_gate_holds_a_background_job_back_having_taken_nothing()
    {
        // Background work starts when the live cameras leave room. A live frame skipped behind background work in every window keeps the
        // pace paused: the job waits at the gate, holding no place and loading nothing, then says it got no turn and is asked again later.
        var paceTime = new ManualTimeProvider(_time.GetUtcNow());
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => Interlocked.Increment(ref skips), paceTime);
        using (BackgroundPacing.Session other = pacing.Begin(BackgroundWork.Module))
        {
            for (int i = 0; i < 5; i++)
            {
                paceTime.Advance(BackgroundPace.Window);
                other.Tick();
            }

            Assert.Equal(0, other.Rate);
            Tier2Job job = Job(moments: [1000]);
            job.Klass = "catchup";
            Tier2Reply reply = await Drive(Gated(pacing).RunAsync(job, default), paceTime, TimeSpan.FromMinutes(1));

            Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded, true), (reply.State, reply.Reason, reply.PacePaused));
            Assert.Equal(0, _plates.Runs);
            Assert.Equal(0, _plates.Loads);
        }
    }

    [Fact]
    public async Task A_catch_up_job_that_makes_live_frames_skip_slows_the_next_start()
    {
        // PR 558 review: the job's pace session covers the whole job, not only its gate, so what the job does to the live frames is heard.
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => Interlocked.Read(ref skips), _time);
        _plates.OnRun = _ =>
        {
            // Each frame it runs a live frame is skipped behind it, and a second goes by.
            Interlocked.Increment(ref skips);
            _time.Advance(TimeSpan.FromSeconds(1));
        };
        Tier2Job job = Job(moments: [1000, 1500, 2000, 2500, 3000]);
        job.Klass = "catchup";

        Assert.Equal(Tier2States.Done, (await Gated(pacing).RunAsync(job, default)).State);

        using BackgroundPacing.Session next = pacing.Begin(BackgroundWork.Module);
        Assert.True(next.Paused);
    }

    [Fact]
    public async Task A_slow_live_job_during_a_catch_up_job_slows_the_next_start()
    {
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        Tier2Executor executor = Gated(pacing);
        Task<Tier2Reply>? live = null;
        _plates.OnRun = _ =>
        {
            // The catch-up's first frame: a live faces job comes, and takes 10 s.
            if (live is null)
            {
                Tier2Job alert = Job(moments: [1000], module: "faces");
                alert.JobId = "alert-1";
                alert.Klass = "alert";
                live = executor.RunAsync(alert, default);
            }
        };
        _faces.OnRun = _ => _time.Advance(TimeSpan.FromSeconds(10));
        Tier2Job job = Job(moments: [1000, 1500, 2000]);
        job.Klass = "catchup";

        Assert.Equal(Tier2States.Done, (await executor.RunAsync(job, default)).State);
        Assert.Equal(Tier2States.Done, (await live!).State);

        using BackgroundPacing.Session next = pacing.Begin(BackgroundWork.Module);
        next.Tick();
        Assert.Equal(BackgroundPace.MaxFps / 2, next.Rate, 6);
    }

    [Fact]
    public async Task With_no_live_load_a_hundred_queued_background_jobs_start_back_to_back()
    {
        // PR 558 review: a fresh pace spaced starts 4 s apart, and one not yet open about 1 s. With no live load the gate is open from the first.
        var paceTime = new ManualTimeProvider(_time.GetUtcNow());
        Tier2Executor executor = Gated(new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, paceTime));
        for (int i = 0; i < 100; i++)
        {
            Tier2Job job = Job(moments: [1000]);
            job.JobId = $"catch-up-{i}";
            job.Klass = "catchup";
            Task<Tier2Reply> run = executor.RunAsync(job, default);

            // A start the gate held would wait on the pace's clock, which never moves here.
            await Task.WhenAny(run, paceTime.UntilAsync(t => t.ActiveTimers > 0));
            Assert.True(run.IsCompleted, $"job {i} waited at the gate");
            Assert.Equal(Tier2States.Done, (await run).State);
        }
    }

    [Fact]
    public async Task With_no_live_load_a_background_job_starts_at_once_and_runs_to_its_end()
    {
        var paceTime = new ManualTimeProvider(_time.GetUtcNow());
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, paceTime);
        Tier2Job job = Job(moments: [1000, 1500, 2000]);
        job.Klass = "catchup";

        Tier2Reply reply = await Gated(pacing).RunAsync(job, default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Equal(3, _plates.Runs);
    }

    [Fact]
    public async Task Live_jobs_are_never_gated()
    {
        var paceTime = new ManualTimeProvider(_time.GetUtcNow());
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => Interlocked.Increment(ref skips), paceTime);
        using BackgroundPacing.Session other = pacing.Begin(BackgroundWork.Module);
        for (int i = 0; i < 5; i++)
        {
            paceTime.Advance(BackgroundPace.Window);
            other.Tick();
        }

        Tier2Job job = Job(moments: [1000]);
        job.Klass = "alert";

        Assert.Equal(Tier2States.Done, (await Gated(pacing).RunAsync(job, default)).State);
    }

    [Fact]
    public async Task A_live_jobs_model_load_is_not_its_latency_for_the_pace()
    {
        // A slow first load is not background work in the way; a live job slower than its target is.
        var paceTime = new ManualTimeProvider(_time.GetUtcNow());
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, paceTime);
        using BackgroundPacing.Session background = pacing.Begin(BackgroundWork.Module);
        for (int i = 0; i < 31; i++)
        {
            paceTime.Advance(BackgroundPace.Window);
            background.Tick();
        }

        Assert.True(background.Unpaced);
        _plates.OnLoad = () => _time.Advance(TimeSpan.FromSeconds(20));
        Tier2Job job = Job(moments: [1000]);
        job.Klass = "alert";

        Assert.Equal(Tier2States.Done, (await Gated(pacing).RunAsync(job, default)).State);
        paceTime.Advance(BackgroundPace.Window);
        background.Tick();
        Assert.True(background.Unpaced);
    }

    private Tier2Executor Gated(BackgroundPacing pacing) =>
        new(_pool, _recording, _ => Decoder(), new FakeJpeg(), () => _configuration, new Tier2Limits(), _time, NullLogger.Instance) { Pacing = pacing };

    // Moves the pace's own clock on while the job waits at its gate, until it answers: driven by the clock's timers, never by a real one.
    private static async Task<Tier2Reply> Drive(Task<Tier2Reply> running, ManualTimeProvider paceTime, TimeSpan within)
    {
        DateTimeOffset end = paceTime.GetUtcNow() + within;
        while (!running.IsCompleted && paceTime.GetUtcNow() < end)
        {
            await Task.WhenAny(running, paceTime.UntilAsync(t => t.ActiveTimers > 0));
            if (!running.IsCompleted)
            {
                paceTime.Advance(TimeSpan.FromMilliseconds(100));
            }
        }

        return await running;
    }

    private static Tier2Job Job(long[] moments, string module = "plates")
    {
        var job = new Tier2Job
        {
            JobId = "job-1",
            Module = module,
            CameraId = "gate",
            ObjectId = "obj-1",
            Klass = "detection",
            FromUnixMs = T0.AddSeconds(1).ToUnixTimeMilliseconds(),
            ToUnixMs = T0.AddSeconds(3).ToUnixTimeMilliseconds(),
            SubWidth = 640,
            SubHeight = 360,
            PathStartUnixMs = T0.ToUnixTimeMilliseconds(),
            BoxPath = Google.Protobuf.ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, new Bullseye.Ai.Domain.Detection.Box(0.4f, 0.4f, 0.6f, 0.6f))])),
        };
        job.MomentsUnixMs.AddRange(moments.Select(ms => T0.AddMilliseconds(ms).ToUnixTimeMilliseconds()));
        return job;
    }

    /// <summary>A recorded main stream: 10 fps from <see cref="T0"/> (or the origin given) for 10 s, a keyframe every 10 frames, read as the media core reads.</summary>
    internal sealed class FakeRecording(DateTimeOffset? origin = null) : IRecordedReader
    {
        private readonly DateTimeOffset _origin = origin ?? T0;

        public List<RecordedWindow> Windows { get; } = [];

        public string Reason { get; set; } = string.Empty;

        public bool Empty { get; set; }

        /// <summary>Units sent without bytes, which a decoder refuses: no frame comes of them.</summary>
        public HashSet<int> Damaged { get; } = [];

        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            await Task.Yield();
            lock (Windows)
            {
                Windows.Add(window);
            }

            int first = (int)((window.From - _origin).TotalMilliseconds / 100) / 10 * 10;
            var units = new List<EncodedUnit>();
            for (int i = Math.Max(0, first); !Empty && i < 100 && _origin.AddMilliseconds(i * 100) < window.To; i++)
            {
                units.Add(new EncodedUnit((ulong)i, _origin.AddMilliseconds(i * 100), i % 10 == 0, false, Damaged.Contains(i) ? Array.Empty<byte>() : new byte[] { 0, 0, 1, 0x65 }));
            }

            var format = new StreamFormat(StreamFormat.H264, 1920, 1080, ReadOnlyMemory<byte>.Empty, [new byte[] { 0, 0, 1, 0x67 }]);
            yield return new RecordedPart(units.Count > 0 ? format : null, units, End: true, Reason, 0);
        }
    }

    private sealed class ThrowingJpeg : ICropEncoder
    {
        public byte[] Encode(DecodedFrame frame, PixelRect area) => throw new KeyNotFoundException("a bug");
    }

    internal sealed class FakeJpeg : ICropEncoder
    {
        public byte[] Encode(DecodedFrame frame, PixelRect area) => [0xFF, 0xD8, (byte)area.Width];
    }
}
