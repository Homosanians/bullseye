using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Replay;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Ai;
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

    private static RecheckRunner Runner(ReplayRig rig) => new(
        rig.Worker, rig.Recording, _ => rig.NewDecoder(), () => new BestFrameEncoder((_, _) => [0xFF, 0xD8, 0xFF, 0xD9]), () => rig.AnalysisWidth, _ => null, TimeProvider.System, NullLogger.Instance);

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

    private static Task<RecheckOutcome> Run(ReplayRig rig, Tier2Job job, CameraAnalysis? camera = null, Func<bool>? mustYield = null, CancellationToken cancellation = default) =>
        Runner(rig).RunAsync(job, camera ?? RuntimeRig.Camera("gate", rateFps: 5), "site", "auto", mustYield ?? (() => false), TimeSpan.FromSeconds(30), cancellation);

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

    private static async Task<List<ShedInterval>> ShedOf(bool on)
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
            rig.PumpUnits("gate", 0, 3, waitForWorker: false);
            CameraRunner runner = rig.Runtime.Runner("gate")!;
            RuntimeRig.Until(() => runner.Slot.Shed > 0, "a frame to be shed");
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
        Assert.StartsWith("site:" + Job(0, 10).JobId + ":", track.TrackId, StringComparison.Ordinal);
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
                Assert.Equal((ReplayRig.At(2), ReplayRig.At(4), "grant-for-gate", RecordedRole.Sub), (window.From, window.To, window.Grant, window.Role));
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
    public async Task It_gives_way_at_once_and_keeps_nothing_when_live_work_comes()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 0, 30) };
        rig.Recording.Add(0, 30);
        rig.Recording.PartGate = new SemaphoreSlim(1);
        bool live = false;

        Task<RecheckOutcome> running = Run(rig, Job(0, 30), mustYield: () => live);
        ReplayRig.Until(() => rig.DecodedNow().Count > 0, "the second look to start");
        live = true;
        RecheckOutcome outcome = await running.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded), (outcome.State, outcome.Reason));
        Assert.Empty(outcome.Found);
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

    private static Tier2Executor Executor(ReplayRig rig, AnalysisConfiguration configuration, Tier2Capacity? capacity = null, Tier2ModelPool? pool = null) =>
        new(pool ?? new Tier2ModelPool([], new Tier2Limits(), TimeProvider.System, NullLogger.Instance, residentBytes: () => 0), rig.Recording, _ => rig.NewDecoder(), null, () => configuration,
            new Tier2Limits(), TimeProvider.System, NullLogger.Instance)
        {
            Recheck = Runner(rig),
            Capacity = capacity,
        };

    [Fact]
    public async Task The_executor_runs_a_second_look_with_the_cameras_applied_analysis_and_answers_what_it_found()
    {
        using var rig = new ReplayRig { Scene = s => RuntimeRig.Walking(s, 2, 7) };
        rig.Recording.Add(0, 10);

        Tier2Reply reply = await Executor(rig, RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"))).RunAsync(Job(0, 10), default);

        Assert.Equal(Tier2States.Done, reply.State);
        Assert.Single(reply.Found);
        Assert.Equal(RecheckRunner.SubStream, reply.StreamRead);
        Assert.True(reply.WallSeconds > 0);
    }

    [Fact]
    public async Task A_camera_the_detector_does_not_run_on_is_refused()
    {
        using var rig = new ReplayRig();
        CameraAnalysis camera = RuntimeRig.Camera("gate");
        camera.Detector = false;

        Tier2Reply reply = await Executor(rig, RuntimeRig.Configuration(1, "blob-a", camera)).RunAsync(Job(0, 10), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.ModuleOff), (reply.State, reply.Reason));
    }

    [Fact]
    public async Task A_window_longer_than_a_job_may_read_is_refused()
    {
        using var rig = new ReplayRig();

        Tier2Reply reply = await Executor(rig, RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate"))).RunAsync(Job(0, RecheckRunner.MaxWindow.TotalSeconds + 1), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Invalid), (reply.State, reply.Reason));
    }

    [Fact]
    public async Task While_the_detector_is_short_of_time_nothing_is_read()
    {
        using var rig = new ReplayRig();
        rig.Recording.Add(0, 10);
        long shed = 0;
        var capacity = new Tier2Capacity(() => shed, () => 0, 4, TimeProvider.System);
        Assert.False(capacity.DetectorBusy);
        SpinWait.SpinUntil(() => false, TimeSpan.FromMilliseconds(1100));
        shed = 1;

        Tier2Reply reply = await Executor(rig, RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate")), capacity).RunAsync(Job(0, 10), default);

        Assert.Equal((Tier2States.Refused, Tier2Reasons.Yielded, true), (reply.State, reply.Reason, reply.DetectorBusy));
        Assert.Empty(rig.Recording.Windows);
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
}
