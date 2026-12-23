using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// <c>detection.recheck_skipped</c> on the AI host: the skipped frames become a few bounded spans, and a span of the recording goes through the camera's own
/// analysis below everything live, with what it finds handed back whole.
/// </summary>
public class RecheckRunnerTests
{
    private static readonly DateTimeOffset T0 = RuntimeRig.Start;

    private static DecodedFrame Frame(double seconds) => new(T0.AddSeconds(seconds), 64, 36, new byte[64 * 36 * 3], new GreyPlane(160, 90, new byte[160 * 90]));

    // On a clock that stands still unless the test moves it: a job's bound and its looks never come from how fast this machine is today. A test that
    // needs its looks moves the clock, or passes the real one.
    private static RecheckRunner Runner(ReplayRig rig, byte[]? jpeg = null, TimeProvider? time = null) => new(
        rig.Worker, rig.Recording, _ => rig.NewDecoder(), () => new BestFrameEncoder((_, _) => jpeg ?? [0xFF, 0xD8, 0xFF, 0xD9]), () => rig.AnalysisWidth, _ => null, time ?? Clock(),
        NullLogger.Instance);

    // A clock the test moves, past the footage's end: nothing waits for footage still to be written.
    private static ManualTimeProvider Clock() => new(T0.AddHours(1));

    private static Tier2Job Job(double from, double to, string stream = RecheckRunner.SubStream) => new()
    {
        JobId = "0000000000010123456789abcdef9999",
        Module = StreamOffsetJob.Module,
        Klass = RecheckRunner.Klass,
        CameraId = "gate",
        FromUnixMs = ReplayRig.Ms(from),
        ToUnixMs = ReplayRig.Ms(to),
        ReadStream = stream,
        ReadGrant = "grant-for-gate",
    };

    private static Task<RecheckOutcome> Run(
        ReplayRig rig, Tier2Job job, CameraAnalysis? camera = null, Func<bool>? mustYield = null, TimeSpan? bound = null, byte[]? jpeg = null, TimeProvider? time = null)
    {
        job.RecheckCamera = camera ?? RuntimeRig.Camera("gate", rateFps: 5);
        return Runner(rig, jpeg, time).RunAsync(job, "auto", mustYield ?? (() => false), bound ?? TimeSpan.FromSeconds(30), bound ?? TimeSpan.FromSeconds(30), default);
    }

    [Fact]
    public void Skipped_frames_close_together_are_one_span_with_their_count()
    {
        var spans = new ShedCoalescer();
        Assert.Null(spans.Note(T0));
        Assert.Null(spans.Note(T0.AddSeconds(2)));
        Assert.Null(spans.Note(T0.AddSeconds(6)));

        Assert.Equal(new ShedSpan(T0, T0.AddSeconds(6), 3), spans.Flush());
        Assert.Null(spans.Flush());
    }

    [Fact]
    public void A_quiet_gap_closes_the_span_and_the_next_frame_starts_another()
    {
        var spans = new ShedCoalescer();
        spans.Note(T0);

        Assert.Equal(new ShedSpan(T0, T0, 1), spans.Note(T0 + ShedCoalescer.JoinWithin + TimeSpan.FromSeconds(1)));
        Assert.Equal(new ShedSpan(T0 + ShedCoalescer.JoinWithin + TimeSpan.FromSeconds(1), T0 + ShedCoalescer.JoinWithin + TimeSpan.FromSeconds(1), 1), spans.Flush());
    }

    [Fact]
    public void A_span_goes_out_once_nothing_was_skipped_for_a_while()
    {
        var spans = new ShedCoalescer();
        spans.Note(T0);

        Assert.Null(spans.Due(T0 + ShedCoalescer.JoinWithin));
        Assert.Equal(new ShedSpan(T0, T0, 1), spans.Due(T0 + ShedCoalescer.JoinWithin + TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public void A_detector_that_never_catches_up_still_gives_spans_of_bounded_length()
    {
        var spans = new ShedCoalescer();
        var closed = new List<ShedSpan>();
        for (int second = 0; second < 300; second++)
        {
            if (spans.Note(T0.AddSeconds(second)) is { } span)
            {
                closed.Add(span);
            }
        }

        Assert.InRange(closed.Count, 9, 10);
        Assert.All(closed, span => Assert.True(span.To - span.From <= ShedCoalescer.LongestSpan));
    }

    [Fact]
    public void The_slot_says_when_the_frame_it_replaced_was_from()
    {
        var slot = new LatestFrameSlot("gate");
        DecodedFrame first = Frame(0);
        DecodedFrame second = Frame(1);

        Assert.False(slot.Offer(first, DetectionPriority.TierZero, 1, out DateTimeOffset? none));
        Assert.Null(none);
        Assert.True(slot.Offer(second, DetectionPriority.TierZero, 2, out DateTimeOffset? shed));
        Assert.Equal(T0, shed);
    }

    private static Task<List<ShedInterval>> ShedOf(bool on, bool rechecking = false, bool recheckInDetector = false) =>
        ShedOf(on, rechecking, recheckInDetector, _ => { });

    private static async Task<List<ShedInterval>> ShedOf(bool on, bool rechecking, bool recheckInDetector, Action<LatestFrameSlot> slotAfter)
    {
        var gate = new ManualResetEventSlim(false);
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DetectGate = gate });
        try
        {
            CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 10, motionSource: "server");
            camera.WakeAlways = true;
            camera.RecheckSkipped = on;
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
            rig.Scenes["gate"] = _ => [];
            if (rechecking)
            {
                rig.Runtime.Worker.RecheckStarted();
            }

            if (recheckInDetector)
            {
                // A second-look frame goes into the detector first and stays there: every live frame waits behind it.
                var recheck = new LatestFrameSlot("recheck");
                rig.Runtime.Worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
                recheck.Offer(Frame(0), DetectionPriority.Recheck, 0);
                rig.Runtime.Worker.Wake();
                RuntimeRig.Until(() => rig.Runtime.Worker.Rechecks.Stamp().RunningSince != 0, "the second-look frame to be in the detector");
            }

            rig.PumpUnits("gate", 0, 3, waitForWorker: false);
            CameraRunner runner = rig.Runtime.Runner("gate")!;
            RuntimeRig.Until(() => runner.Slot.Shed > 0, "a frame to be shed");
            slotAfter(runner.Slot);
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a"));
            rig.SettleResults();
            lock (rig.Received)
            {
                return [.. rig.Received.Where(result => result.Shed is not null).Select(result => result.Shed)];
            }
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task With_the_option_on_a_busy_cameras_skipped_frames_are_reported_as_a_span()
    {
        ShedInterval span = Assert.Single(await ShedOf(on: true));

        Assert.Equal("gate", span.CameraId);
        Assert.True(span.Frames > 0);
        Assert.True(span.ToUnixMs >= span.FromUnixMs);
    }

    [Fact]
    public async Task What_a_camera_skips_while_a_second_look_runs_is_still_reported_unless_the_second_look_caused_it()
    {
        // A skip of the box's own while a second look runs (no second-look frame in the detector): queued, and not the second look's.
        long byRecheck = -1;
        ShedInterval span = Assert.Single(await ShedOf(on: true, rechecking: true, recheckInDetector: false, slot => byRecheck = slot.ShedByRecheck));
        Assert.True(span.Frames > 0);
        Assert.Equal(0, byRecheck);

        // Frames that waited behind a second-look frame and were replaced: the second look's, and not queued, or it would feed itself.
        Assert.Empty(await ShedOf(on: true, rechecking: true, recheckInDetector: true, slot => byRecheck = slot.ShedByRecheck));
        Assert.True(byRecheck > 0);
    }

    [Fact]
    public async Task A_ptz_trip_ends_the_span_and_what_it_skipped_is_reported_as_an_away_span()
    {
        var gate = new ManualResetEventSlim(false);
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DetectGate = gate });
        try
        {
            CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 10, motionSource: "server");
            camera.WakeAlways = true;
            camera.RecheckSkipped = true;
            camera.Ptz = true;
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
            rig.Scenes["gate"] = _ => [];
            rig.PumpUnits("gate", 0, 2, waitForWorker: false);
            rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = false });
            rig.PumpUnits("gate", 2, 4, waitForWorker: false);
            rig.Runtime.SetPtzState(new PtzStateRequest { CameraId = "gate", AtHome = true });
            rig.PumpUnits("gate", 4, 6, waitForWorker: false);
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a"));
            rig.SettleResults();

            List<ShedInterval> spans;
            lock (rig.Received)
            {
                spans = [.. rig.Received.Where(result => result.Shed is not null).Select(result => result.Shed)];
            }

            // Home, the trip (away, read on its own), home again: the frames skipped while away are no longer dropped.
            Assert.Equal(3, spans.Count);
            Assert.True(spans[0].CutAfter);
            Assert.False(spans[0].Away);
            Assert.True(spans[0].ToUnixMs <= ReplayRig.Ms(2.2));
            Assert.True(spans[1].Away);
            Assert.True(spans[1].CutBefore && spans[1].CutAfter);
            Assert.True(spans[1].Frames > 0 && spans[1].ToUnixMs < ReplayRig.Ms(4.1));
            Assert.True(spans[2].CutBefore);
            Assert.False(spans[2].Away);
            Assert.True(spans[2].FromUnixMs >= ReplayRig.Ms(4));
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public void Frames_skipped_away_are_looked_at_again_as_a_ptz_camera_away_so_its_zones_stay_paused()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 10);
        camera.Ptz = true;

        Assert.False(RecheckRunner.Sampled(camera).Ptz);
        Assert.True(RecheckRunner.Sampled(camera, away: true).Ptz);
        Assert.False(RecheckRunner.Sampled(RuntimeRig.Camera("fixed", rateFps: 10), away: true).Ptz);
    }

    [Fact]
    public async Task With_the_option_off_nothing_is_reported()
    {
        Assert.Empty(await ShedOf(on: false));
    }

    [Fact]
    public void The_second_look_runs_awake_at_a_bounded_rate_with_the_cameras_own_filters()
    {
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 10);
        camera.WakeMotion = true;
        camera.WeakFloor = 0.2;
        camera.MotionLookbackSeconds = 2;
        camera.Labels.Add("person");
        camera.Zones.Add(new Zone { Id = "mask", Kind = "object_mask" });

        CameraAnalysis sampled = RecheckRunner.Sampled(camera);

        Assert.True(sampled.WakeAlways);
        Assert.False(sampled.WakeMotion);
        Assert.False(sampled.MeasureMotion);
        Assert.Equal(RecheckRunner.MaxFps, sampled.RateFps);
        Assert.Equal(0, sampled.WeakFloor);
        Assert.Equal(0, sampled.MotionLookbackSeconds);
        Assert.Equal(camera.MinScore, sampled.MinScore);
        Assert.Equal(camera.Labels, sampled.Labels);
        Assert.Equal(camera.Zones, sampled.Zones);
        Assert.Equal(1, RecheckRunner.Sampled(RuntimeRig.Camera("gate", rateFps: 1)).RateFps);
    }

    [Fact]
    public async Task A_person_in_the_skipped_moment_comes_back_as_one_whole_track_with_its_true_times()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);

        RecheckOutcome outcome = await Run(rig, Job(0, 10));

        Assert.Equal(Tier2States.Done, outcome.State);
        TrackChange track = Assert.Single(outcome.Found);
        Assert.Equal("ended", track.Phase);
        Assert.Equal("gate", track.CameraId);
        Assert.StartsWith("recheck:" + Job(0, 10).JobId + ":", track.TrackId, StringComparison.Ordinal);
        Assert.InRange(track.StartUnixMs, ReplayRig.Ms(2), ReplayRig.Ms(3));
        Assert.InRange(track.EndUnixMs, ReplayRig.Ms(6), ReplayRig.Ms(10));
        Assert.False(track.BoxPath.IsEmpty);
        Assert.False(track.BestFrameJpeg.IsEmpty);
        Assert.Equal("blob-a", track.Model);
        Assert.InRange(outcome.Frames, 20, 31);
    }

    [Fact]
    public async Task It_reads_only_the_jobs_window_with_the_jobs_grant_from_the_stream_named()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 10);

        await Run(rig, Job(2, 4));
        await Run(rig, Job(2, 4, stream: string.Empty));

        Assert.Collection(
            rig.Recording.Windows,
            window =>
            {
                Assert.Equal((ReplayRig.At(2), ReplayRig.At(4), "grant-for-gate", RecordedRole.Sub, true), (window.From, window.To, window.Grant, window.Role, window.Background));
            },
            window => Assert.Equal(RecordedRole.Main, window.Role));
    }

    [Fact]
    public async Task Object_masks_of_the_camera_hold_for_the_second_look()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5);
        var mask = new Zone { Id = "mask", Kind = "object_mask" };
        mask.Points.AddRange([new Point { X = 0, Y = 0 }, new Point { X = 1, Y = 0 }, new Point { X = 1, Y = 1 }, new Point { X = 0, Y = 1 }]);
        camera.Zones.Add(mask);

        RecheckOutcome outcome = await Run(rig, Job(0, 10), camera);

        Assert.Equal(Tier2States.Done, outcome.State);
        Assert.Empty(outcome.Found);
    }

    [Fact]
    public async Task It_gives_way_at_once_when_live_work_comes()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 0, 30) };
        rig.Recording.Add(0, 30);
        rig.Recording.PartGate = new SemaphoreSlim(1);
        ManualTimeProvider time = Clock();
        bool live = false;

        Task<RecheckOutcome> running = Run(rig, Job(0, 30), mustYield: () => Volatile.Read(ref live), time: time);
        await rig.UntilDecodedAsync(1);
        Volatile.Write(ref live, true);

        // Its next look, set on the clock, finds the live work.
        await time.UntilAsync(t => t.ActiveTimers > 0);
        time.Advance(TimeSpan.FromSeconds(1));
        RecheckOutcome outcome = await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (outcome.State, outcome.Reason));
    }

    [Fact]
    public async Task Giving_way_hands_over_what_it_saw_and_where_to_go_on_from()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 1, 30) };
        rig.Recording.Add(0, 30);

        // Two parts of the recording come, its first 5 s, and the rest waits: it gives way at its first look after those are decoded.
        rig.Recording.PartGate = new SemaphoreSlim(2);
        ManualTimeProvider time = Clock();
        bool live = false;
        Task<RecheckOutcome> running = Run(rig, Job(0, 30), mustYield: () => Volatile.Read(ref live), time: time);
        await rig.UntilDecodedAsync(50);
        Volatile.Write(ref live, true);
        await time.UntilAsync(t => t.ActiveTimers > 0);
        time.Advance(TimeSpan.FromSeconds(1));
        RecheckOutcome outcome = await running.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (outcome.State, outcome.Reason));
        Assert.InRange(outcome.ResumeFromUnixMs, ReplayRig.Ms(1), ReplayRig.Ms(5));
        Assert.Equal("ended", Assert.Single(outcome.Found).Phase);
    }

    [Fact]
    public async Task A_model_switch_under_it_gives_way_with_nothing_kept_and_its_whole_window_left()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 1, 30) };
        rig.Recording.Add(0, 30);
        int seen = 0;
        Task<string?>? switched = null;
        rig.Factory.OnDetect = () =>
        {
            if (Interlocked.Increment(ref seen) == 6)
            {
                Volatile.Write(ref switched, rig.Worker.UseModelAsync("blob-b"));
            }
        };

        RecheckOutcome outcome = await Run(rig, Job(0, 30)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotNull(Volatile.Read(ref switched));
        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded, 0L), (outcome.State, outcome.Reason, outcome.ResumeFromUnixMs));
        Assert.Empty(outcome.Found);
    }

    [Fact]
    public async Task Stopped_before_it_got_anywhere_it_fails_on_time_and_keeps_nothing()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 0, 30) };
        rig.Recording.Add(0, 30);
        rig.Recording.PartGate = new SemaphoreSlim(0);

        // The read never comes back: on the real clock, however slow the machine, it is over at its bound.
        RecheckOutcome outcome = await Run(rig, Job(0, 30), bound: TimeSpan.FromMilliseconds(200), time: TimeProvider.System).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((Tier2States.Failed, Tier2Reasons.Timeout, 0L), (outcome.State, outcome.Reason, outcome.ResumeFromUnixMs));
        Assert.Empty(outcome.Found);
    }

    [Fact]
    public async Task Slowed_by_its_pace_it_stops_at_its_time_limit_and_gives_way_without_failing()
    {
        // 2026-11-29: paced work is slowed on purpose; a look that only waited for its pace and got nowhere failed on time, and after three tries its moment
        // was given up. It still stops at its limit, inside the control host's call and its read grant, but gives way to go on later.
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 0, 30) };
        rig.Recording.Add(0, 30);
        ManualTimeProvider time = Clock();
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, time, startAtFloor: true);
        var runner = new RecheckRunner(
            rig.Worker, rig.Recording, _ => rig.NewDecoder(), () => null, () => rig.AnalysisWidth, _ => null, time, NullLogger.Instance, pacing: pacing);
        Tier2Job job = Job(0, 30);
        job.RecheckCamera = RuntimeRig.Camera("gate", rateFps: 5);
        TimeSpan limit = TimeSpan.FromMilliseconds(500);

        Task<RecheckOutcome> running = runner.RunAsync(job, "auto", () => false, limit, TimeSpan.FromSeconds(30), default);

        // The pace starts at its floor: a frame at once, the next one only seconds later. Each of the job's looks, every 100 ms, finds that frame
        // waiting for its turn (the pace's own look and its delay set beside the job's look), until the fifth reaches the limit.
        for (int look = 0; look < 5; look++)
        {
            await time.UntilAsync(t => t.ActiveTimers == 3);
            time.Advance(TimeSpan.FromMilliseconds(100));
        }

        RecheckOutcome outcome = await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded, 0L, true), (outcome.State, outcome.Reason, outcome.ResumeFromUnixMs, outcome.RanOut));
        Assert.Equal(limit, outcome.Paced);
    }

    [Fact]
    public async Task Its_lowered_decoding_thread_never_asks_the_recording_for_a_part_itself()
    {
        // The read goes through the thread pool, and a pool thread started from a lowered thread stays lowered on Linux.
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);
        var reader = new AskingThreads(rig.Recording);
        var runner = new RecheckRunner(
            rig.Worker, reader, _ => rig.NewDecoder(), () => null, () => rig.AnalysisWidth, _ => null, Clock(), NullLogger.Instance);
        Tier2Job job = Job(0, 10);
        job.RecheckCamera = RuntimeRig.Camera("gate", rateFps: 5);

        RecheckOutcome outcome = await runner.RunAsync(job, "auto", () => false, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), default);

        Assert.Equal(Tier2States.Done, outcome.State);
        Assert.True(reader.Names.Count >= 4, $"{reader.Names.Count} parts asked for");

        // The thread is lowered at its first unit: the first part it asks for before that, at its normal priority.
        Assert.DoesNotContain(reader.Names.Skip(1), name => name?.StartsWith("decode ", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task On_the_main_stream_it_reads_at_the_offset_and_answers_on_the_sub_streams_timeline()
    {
        // The main stream shows everything a second later: someone there from 3 s was there from 2 s on the sub stream.
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 3, 8) };
        rig.Recording.Add(0, 12);
        Tier2Job job = Job(1, 9, stream: string.Empty);
        job.SubToMainOffsetMs = 1000;

        RecheckOutcome outcome = await Run(rig, job);

        RecordedWindow window = Assert.Single(rig.Recording.Windows);
        Assert.Equal((ReplayRig.At(2), ReplayRig.At(10), RecordedRole.Main), (window.From, window.To, window.Role));
        TrackChange track = Assert.Single(outcome.Found);
        Assert.InRange(track.StartUnixMs, ReplayRig.Ms(2), ReplayRig.Ms(3));
        Assert.InRange(track.BestFrameAtUnixMs, ReplayRig.Ms(2), ReplayRig.Ms(7.5));
    }

    [Fact]
    public async Task An_answer_stays_within_what_the_link_carries()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);

        RecheckOutcome outcome = await Run(rig, Job(0, 10), jpeg: new byte[RecheckRunner.MostBytes + 1]);

        TrackChange track = Assert.Single(outcome.Found);
        Assert.True(track.BestFrameJpeg.IsEmpty);
        Assert.True(track.CalculateSize() < RecheckRunner.MostBytes);
    }

    [Fact]
    public async Task A_full_answer_stops_the_job_and_leaves_the_rest_for_the_next_run()
    {
        // Each person's picture fills the answer: the job ends after the first, and goes on after it.
        using var rig = new ReplayRig { Scene = s => s is >= 1 and < 4 or >= 14 and < 17 ? [PipelineRig.Walker(0.1 + ((s % 13) * 0.05))] : [] };
        rig.Recording.Add(0, 30);
        int reads = 0;

        // Its looks, which see the answer full, come on the real clock.
        RecheckOutcome outcome = await Run(
            rig, Job(0, 30), mustYield: () => Interlocked.Increment(ref reads) < 0, jpeg: new byte[RecheckRunner.EnoughBytes + 1], time: TimeProvider.System);

        if (outcome.State == Tier2States.Refused)
        {
            Assert.Equal(Tier2Reasons.Yielded, outcome.Reason);
            Assert.True(outcome.ResumeFromUnixMs > ReplayRig.Ms(0));
        }

        Assert.True(outcome.Found.Sum(track => track.CalculateSize()) <= RecheckRunner.MostBytes);
    }

    [Theory]
    [InlineData("gone", Tier2States.NoFootage, "gone")]
    [InlineData("start_gone", Tier2States.NoFootage, "start_gone")]
    [InlineData("not_written", Tier2States.NoFootage, "not_written")]
    [InlineData("busy", Tier2States.Refused, Tier2Reasons.ReadBusy)]
    public async Task What_the_media_core_says_of_missing_footage_is_the_answer(string said, string state, string reason)
    {
        using var rig = new ReplayRig();
        rig.Recording.Reason = said;

        RecheckOutcome outcome = await Run(rig, Job(0, 10));

        Assert.Equal((state, reason), (outcome.State, outcome.Reason));
    }

    [Fact]
    public async Task A_window_with_nothing_recorded_is_no_footage()
    {
        using var rig = new ReplayRig();

        RecheckOutcome outcome = await Run(rig, Job(0, 10));

        Assert.Equal((Tier2States.NoFootage, Tier2Reasons.Empty), (outcome.State, outcome.Reason));
    }

    private static Tier2Executor Executor(ReplayRig rig, Tier2Capacity? capacity = null, Func<bool>? replayRunning = null, ManualTimeProvider? time = null)
    {
        // The job's bound around the second look on the standing clock too.
        time ??= Clock();
        return new(new Tier2ModelPool([], new Tier2Limits(), time, NullLogger.Instance, residentBytes: () => 0), rig.Recording, _ => rig.NewDecoder(), null, () => null,
            new Tier2Limits(), time, NullLogger.Instance)
        {
            Recheck = Runner(rig, time: time),
            Capacity = capacity,
            ReplayRunning = replayRunning,
        };
    }

    private static Tier2Job WithCamera(Tier2Job job)
    {
        job.RecheckCamera = RuntimeRig.Camera("gate");
        return job;
    }

    [Fact]
    public async Task The_executor_runs_a_second_look_on_the_analysis_the_job_brings_with_nothing_applied_here()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);

        // Its read waits until a second has passed on the clock: that second is its wall time.
        rig.Recording.PartGate = new SemaphoreSlim(0);
        ManualTimeProvider time = Clock();
        Task<Tier2Reply> running = Executor(rig, time: time).RunAsync(WithCamera(Job(0, 10)), default);
        await time.UntilAsync(t => t.ActiveTimers > 0); // the second look's next look: it runs
        time.Advance(TimeSpan.FromSeconds(1));
        rig.Recording.PartGate.Release(10);
        Tier2Reply reply = await running;

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Single(reply.Found);
        Assert.Equal(RecheckRunner.SubStream, reply.StreamRead);
        Assert.Equal(1, reply.WallSeconds);
    }

    [Fact]
    public async Task A_job_that_brings_no_analysis_is_refused()
    {
        using var rig = new ReplayRig();

        Tier2Reply reply = await Executor(rig).RunAsync(Job(0, 10), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Invalid), (reply.State, reply.Reason));
    }

    [Fact]
    public async Task While_an_analysis_replay_runs_nothing_is_read()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 10);

        Tier2Reply reply = await Executor(rig, replayRunning: () => true).RunAsync(WithCamera(Job(0, 10)), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (reply.State, reply.Reason));
        Assert.Empty(rig.Recording.Windows);
    }

    [Fact]
    public async Task A_module_job_already_answered_whose_work_is_still_out_does_not_keep_the_second_look_waiting()
    {
        // 2026-11-29: a faces job that ran out of time kept its slot while its work was out, and every second look gave way to it until a restart.
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var faces = new FakeTier2Family("faces", "face")
        {
            OnLoad = () =>
            {
                loading.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(30));
            },
        };
        var time = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var pool = new Tier2ModelPool([faces], new Tier2Limits(), time, NullLogger.Instance, residentBytes: () => 0);
        var configuration = new AnalysisConfiguration { Cameras = { new CameraAnalysis { CameraId = "gate", Modules = { "faces" } } } };
        var executor = new Tier2Executor(pool, rig.Recording, _ => rig.NewDecoder(), null, () => configuration, new Tier2Limits(), time, NullLogger.Instance) { Recheck = Runner(rig, time: time) };
        var facesJob = new Tier2Job { JobId = "faces-1", Module = "faces", CameraId = "gate", Klass = "detection", FromUnixMs = ReplayRig.Ms(1), ToUnixMs = ReplayRig.Ms(3) };

        Task<Tier2Reply> answered = executor.RunAsync(facesJob, default);
        await loading.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The job's bound is set on the clock before its time is moved past it.
        await time.UntilAsync(t => t.ActiveTimers > 0);
        time.Advance(new Tier2Limits().JobBound);
        Assert.Equal(Tier2Reasons.Timeout, (await answered.WaitAsync(TimeSpan.FromSeconds(10))).Reason);
        Assert.Equal(1, pool.RunningAll);

        Tier2Reply reply = await executor.RunAsync(WithCamera(Job(0, 10)), default).WaitAsync(TimeSpan.FromSeconds(20));
        release.Set();

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Single(reply.Found);
    }

    [Fact]
    public async Task A_window_longer_than_a_job_may_read_is_refused()
    {
        using var rig = new ReplayRig();

        Tier2Reply reply = await Executor(rig).RunAsync(WithCamera(Job(0, RecheckRunner.MaxWindow.TotalSeconds + 1)), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Invalid), (reply.State, reply.Reason));
    }

    [Fact]
    public async Task A_detector_short_of_time_neither_refuses_a_second_look_nor_makes_it_give_way()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);
        long shed = 0;
        // The detector's skip is seen a second after the first reading, and stays seen however long the second look takes.
        var time = new ManualTimeProvider(T0.AddHours(1));
        var capacity = new Tier2Capacity(() => Volatile.Read(ref shed), () => 0, 4, time);
        Assert.False(capacity.DetectorBusy);
        time.Advance(TimeSpan.FromSeconds(1));
        Volatile.Write(ref shed, 1);

        Tier2Reply reply = await Executor(rig, capacity).RunAsync(WithCamera(Job(0, 10)), default);

        // The pace slows it for the live frames instead; the answer still says the detector is busy.
        Assert.True(capacity.DetectorBusy);
        Assert.Equal((Tier2States.Done, true), (reply.State, reply.DetectorBusy));
        Assert.NotEmpty(rig.Recording.Windows);
        Assert.Single(reply.Found);
    }

    [Fact]
    public async Task Its_frames_wait_behind_a_live_cameras_frame()
    {
        using var rig = new ReplayRig(startWorker: false);
        var live = new LatestFrameSlot("live");
        var order = new List<string>();
        rig.Worker.Add(live, (frame, _, _, _) =>
        {
            order.Add("live");
            live.Return(frame);
        });
        using var recheck = new ReplaySlot("gate", rig.Worker, DetectionPriority.Recheck);
        using var replay = new ReplaySlot("other", rig.Worker);

        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> second = recheck.DetectAsync(Frame(0), default);
        Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> first = replay.DetectAsync(Frame(0), default);
        live.Offer(Frame(0), DetectionPriority.TierZero, 1);

        Assert.True(rig.Worker.Step());
        Assert.Equal(["live"], order);
        Assert.False(first.IsCompleted);
        Assert.True(rig.Worker.Step());
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(second.IsCompleted);
        Assert.True(rig.Worker.Step());
        await second.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>Notes the name of each thread that asks for the next part.</summary>
    private sealed class AskingThreads(IRecordedReader inner) : IRecordedReader
    {
        public List<string?> Names { get; } = [];

        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            Names.Add(Thread.CurrentThread.Name);
            await foreach (RecordedPart part in inner.ReadAsync(window, cancellation))
            {
                yield return part;
                Names.Add(Thread.CurrentThread.Name);
            }
        }
    }
}
