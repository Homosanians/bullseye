using System.Runtime.CompilerServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Ai;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>What the inference worker and a camera measure of each analysed frame, for the AI load.</summary>
public sealed class DetectorFrameMetricsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);
    private readonly FakeDetectorFactory _factory = new();

    private static DecodedFrame Frame(double seconds) =>
        new(T0.AddSeconds(seconds), 64, 36, new byte[64 * 36 * 3], new GreyPlane(160, 90, new byte[160 * 90]));

    private static double Percentile(TimeCounts counts, double share)
    {
        long[] dense = new long[TimeHistogram.Buckets];
        for (int i = 0; i < counts.Buckets.Count; i++)
        {
            dense[counts.Buckets[i]] = (long)counts.Counts[i];
        }

        return TimeHistogram.PercentileMs(dense, share)!.Value;
    }

    private static long Total(TimeCounts counts) => counts.Counts.Sum(count => (long)count);

    private static void RunFrames(InferenceWorker worker, LatestFrameSlot slot, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            slot.Offer(Frame(i), DetectionPriority.TierZero, order: i + 1);
            while (worker.Step())
            {
            }
        }
    }

    private InferenceWorker Worker(ComputingJobs? jobs = null, Func<IThreadClock?>? clock = null)
    {
        _factory.OnDetect = () => _time.Advance(TimeSpan.FromMilliseconds(220));
        return new InferenceWorker(_factory, null, _time, NullLogger.Instance, jobs, clock);
    }

    private static LatestFrameSlot Serve(InferenceWorker worker, bool measured = true)
    {
        var slot = new LatestFrameSlot("gate");
        worker.Add(slot, (frame, _, _, _) => slot.Return(frame), dropped: null, measured);
        _ = worker.UseModelAsync("blob-a");
        return slot;
    }

    [Fact]
    public void Each_analysed_frame_goes_into_the_wall_time_with_the_threads_cpu_and_wait()
    {
        var clock = new SteppingClock(cpuNsEachFrame: 180_000_000, waitNsEachFrame: 40_000_000);
        using InferenceWorker worker = Worker(clock: () => clock);
        LatestFrameSlot slot = Serve(worker);

        RunFrames(worker, slot, 10);

        DetectorFrames frames = worker.Frames.ToWire();
        Assert.Equal(10, Total(frames.Wall));
        Assert.InRange(Percentile(frames.Wall, 0.5), 216, 224);
        Assert.Equal(2_200_000, frames.Wall.SumUs);
        Assert.Equal(10, Total(frames.ThreadCpu));
        Assert.Equal(1_800_000, frames.ThreadCpu.SumUs);
        Assert.Equal(10, Total(frames.RunQueueWait));
        Assert.Equal(400_000, frames.RunQueueWait.SumUs);
    }

    [Fact]
    public void Without_a_thread_clock_the_cpu_and_the_wait_are_absent_never_zero()
    {
        using InferenceWorker worker = Worker(clock: () => null);
        LatestFrameSlot slot = Serve(worker);

        RunFrames(worker, slot, 3);

        DetectorFrames frames = worker.Frames.ToWire();
        Assert.Equal(3, Total(frames.Wall));
        Assert.Null(frames.ThreadCpu);
        Assert.Null(frames.RunQueueWait);
    }

    [Fact]
    public void A_clock_that_knows_only_the_cpu_leaves_the_wait_absent()
    {
        var clock = new SteppingClock(cpuNsEachFrame: 1_000_000, waitNsEachFrame: -1);
        using InferenceWorker worker = Worker(clock: () => clock);
        LatestFrameSlot slot = Serve(worker);

        RunFrames(worker, slot, 2);

        DetectorFrames frames = worker.Frames.ToWire();
        Assert.Equal(2, Total(frames.ThreadCpu));
        Assert.Null(frames.RunQueueWait);
    }

    [Fact]
    public void The_clock_is_opened_once_and_closed_with_the_worker()
    {
        int opened = 0;
        var clock = new SteppingClock(1, 1);
        InferenceWorker worker = Worker(clock: () =>
        {
            opened++;
            return clock;
        });
        LatestFrameSlot slot = Serve(worker);

        RunFrames(worker, slot, 3);
        worker.Dispose();

        Assert.Equal(1, opened);
        Assert.True(clock.Disposed);
    }

    [Fact]
    public void A_replays_frames_stay_out_of_the_live_figures()
    {
        using InferenceWorker worker = Worker();
        LatestFrameSlot slot = Serve(worker, measured: false);

        RunFrames(worker, slot, 3);

        Assert.Null(worker.Frames.ToWire().Wall);
    }

    [Fact]
    public void A_frame_counts_the_jobs_computing_as_it_starts()
    {
        var jobs = new ComputingJobs();
        using InferenceWorker worker = Worker(jobs);
        LatestFrameSlot slot = Serve(worker);

        RunFrames(worker, slot, 2);
        jobs.Enter();
        RunFrames(worker, slot, 1);
        jobs.Enter();
        jobs.Enter();
        jobs.Enter();
        jobs.Enter();
        RunFrames(worker, slot, 1);
        jobs.Exit();

        DetectorFrames frames = worker.Frames.ToWire();
        Assert.Equal([2L, 1L, 0L, 1L], frames.FramesByComputingJobs);
        Assert.Equal(6, frames.ComputingJobsSum);
        Assert.Equal(4, jobs.Now);
    }

    [Fact]
    public void Gaps_are_counted_between_frames_of_one_wake_only()
    {
        var gaps = new FrameGapMeter();
        gaps.Note(wake: 1, T0);
        gaps.Note(wake: 1, T0.AddMilliseconds(200));
        gaps.Note(wake: 1, T0.AddMilliseconds(600));

        // The detector slept: a floor frame, then a new wake, whose first frame has no gap.
        gaps.Note(wake: 0, T0.AddSeconds(5));
        gaps.Note(wake: 2, T0.AddSeconds(30));
        gaps.Note(wake: 2, T0.AddMilliseconds(30_200));

        // A wake with no frame delivered before it: the time before it is no gap either.
        gaps.Note(wake: 4, T0.AddSeconds(60));

        TimeCounts counts = DetectorFrameStats.ToWire(gaps.Histogram)!;
        Assert.Equal(3, Total(counts));
        Assert.Equal(800_000, counts.SumUs);
    }

    [Fact]
    public void A_frame_older_than_the_last_is_no_gap()
    {
        var gaps = new FrameGapMeter();
        gaps.Note(wake: 1, T0.AddSeconds(1));
        gaps.Note(wake: 1, T0);

        Assert.Null(DetectorFrameStats.ToWire(gaps.Histogram));
    }

    [Fact]
    public void A_frame_keeps_the_wake_it_was_offered_in_whenever_its_detections_come_back()
    {
        var slot = new LatestFrameSlot("gate");
        slot.Offer(Frame(1), DetectionPriority.TierZero, order: 1, out _, wake: 0);
        SlotFrame floor = slot.Take()!;
        slot.OfferLookback(Frame(2), DetectionPriority.TierZero, order: 2, wake: 7);
        SlotFrame lookback = slot.Take()!;
        slot.Offer(Frame(3), DetectionPriority.TierZero, order: 3, out _, wake: 7);
        SlotFrame woken = slot.Take()!;

        // The floor frame's detections arrive after the camera woke: it is still no frame of that wake, so no gap reaches across.
        var gaps = new FrameGapMeter();
        gaps.Note(floor.Wake, floor.Frame.At);
        gaps.Note(lookback.Wake, lookback.Frame.At);
        gaps.Note(woken.Wake, woken.Frame.At);

        TimeCounts counts = DetectorFrameStats.ToWire(gaps.Histogram)!;
        Assert.Equal(1, Total(counts));
        Assert.Equal(1_000_000, counts.SumUs);
    }

    [Fact]
    public async Task An_always_awake_camera_reports_its_frame_gap()
    {
        await using var rig = new RuntimeRig();
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5);
        camera.MotionSource = string.Empty;
        camera.WakeAlways = true;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));

        rig.Pump("gate", 0, 3);
        rig.Pump("gate", 3, 3.1);
        CameraRunner runner = rig.Runtime.Runner("gate")!;
        RuntimeRig.Until(() => runner.Status().FrameGap is { } gaps && Total(gaps) >= 10, "the frame gaps");

        CameraAnalysisStatus status = runner.Status();
        Assert.InRange(Percentile(status.FrameGap, 0.5), 190, 210);
        Assert.Equal(0, status.MotionWakesTotal);
        Assert.NotNull(rig.Runtime.GetStatus().DetectorFrames.Wall);
    }

    [Fact]
    public async Task Sleep_between_two_camera_events_is_no_frame_gap_and_the_second_event_is_a_new_wake()
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", RuntimeRig.Camera("gate", rateFps: 5, motionSource: "camera")));
        CameraRunner runner = rig.Runtime.Runner("gate")!;

        // An event, its end with no track alive (decoding stops), and another ten minutes later.
        rig.Runtime.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = RuntimeRig.Start.AddSeconds(2).ToUnixTimeMilliseconds() });
        rig.PumpSettled("gate", 0, 3, time);
        time.Advance(RuntimeRig.Start.AddMinutes(10) - time.GetUtcNow());
        rig.Runtime.Trigger(new TriggerRequest { CameraId = "gate", UntilUnixMs = RuntimeRig.Start.AddMinutes(10).AddSeconds(2).ToUnixTimeMilliseconds() });
        rig.PumpSettled("gate", 600, 602, time);

        RuntimeRig.Until(() => runner.Pipeline.Wakes == 2, "the second wake");
        RuntimeRig.Until(() => runner.Status().FrameGap is { } gaps && Total(gaps) >= 12, "the frame gaps");
        TimeCounts counts = runner.Status().FrameGap;
        Assert.True(counts.SumUs < Total(counts) * 300_000, $"{Total(counts)} gaps took {counts.SumUs} µs");
    }

    [Fact]
    public void A_feed_that_ended_starts_a_new_wake()
    {
        var driver = new CameraPipelineDriver(PipelineRig.Settings(source: MotionSource.Camera, always: true), () => 1, new NoSink());
        var scene = new SceneRenderer();
        driver.OnFrame(scene.Frame(PipelineRig.At(0)));
        driver.OnFrame(scene.Frame(PipelineRig.At(0.2)));
        Assert.Equal((1L, true), (driver.Pipeline.Wakes, driver.Pipeline.Awake));

        driver.FeedEnded();
        Assert.False(driver.Pipeline.Awake);

        driver.OnFrame(scene.Frame(PipelineRig.At(60)));
        Assert.Equal((2L, true), (driver.Pipeline.Wakes, driver.Pipeline.Awake));
    }

    [Fact]
    public async Task A_second_look_waiting_for_the_detector_is_not_computing()
    {
        using var inDetector = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var factory = new FakeDetectorFactory
        {
            OnDetect = () =>
            {
                inDetector.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            },
        };
        using var rig = new ReplayRig(factory);
        rig.Recording.Add(0, 1);
        var computing = new ComputingJobs();
        var whileDecoding = new List<int>();
        var runner = new RecheckRunner(
            rig.Worker, rig.Recording, _ => new WatchedDecoder(rig.NewDecoder(), computing, whileDecoding), () => null, () => rig.AnalysisWidth, _ => null,
            TimeProvider.System, NullLogger.Instance, computing);
        var job = new Tier2Job
        {
            JobId = "job",
            Module = StreamOffsetJob.Module,
            Klass = RecheckRunner.Klass,
            CameraId = "gate",
            FromUnixMs = ReplayRig.Ms(0),
            ToUnixMs = ReplayRig.Ms(1),
            ReadStream = RecheckRunner.SubStream,
            ReadGrant = "grant",
            RecheckCamera = RuntimeRig.Camera("gate"),
        };

        Task<RecheckOutcome> run = runner.RunAsync(job, "auto", () => false, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), default);
        Assert.True(inDetector.Wait(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, computing.Now);

        release.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, computing.Now);
        lock (whileDecoding)
        {
            Assert.NotEmpty(whileDecoding);
            Assert.All(whileDecoding, now => Assert.Equal(1, now));
        }
    }

    [Fact]
    public async Task An_offset_job_computes_only_between_its_reads()
    {
        var computing = new ComputingJobs();
        var whileDecoding = new List<int>();
        var whileReading = new List<int>();
        var job = new Tier2Job { JobId = "job", Module = StreamOffsetJob.Module, Klass = StreamOffsetJob.Klass, CameraId = "gate", FromUnixMs = ReplayRig.Ms(0), ToUnixMs = ReplayRig.Ms(1) };
        using var rig = new ReplayRig();
        rig.Recording.Add(-5, 5);

        await StreamOffsetJob.MeasureAsync(
            job, new WatchedReader(rig.Recording, computing, whileReading), _ => new WatchedDecoder(rig.NewDecoder(), computing, whileDecoding), "auto", TimeProvider.System, default, computing);

        Assert.NotEmpty(whileDecoding);
        Assert.All(whileDecoding, now => Assert.Equal(1, now));
        Assert.NotEmpty(whileReading);
        Assert.All(whileReading, now => Assert.Equal(0, now));
        Assert.Equal(0, computing.Now);
    }

    [Fact]
    public void On_this_system_the_real_clock_measures_or_is_absent()
    {
        using IThreadClock? clock = LinuxThreadClock.TryOpen();
        if (!OperatingSystem.IsLinux())
        {
            Assert.Null(clock);
            return;
        }

        Assert.NotNull(clock);
        ThreadClockReading before = clock.Read();
        long until = Environment.TickCount64 + 30;
        while (Environment.TickCount64 < until)
        {
            Thread.SpinWait(100);
        }

        ThreadClockReading after = clock.Read();
        Assert.True(after.CpuNanoseconds - before.CpuNanoseconds > 1_000_000);
        Assert.True(after.RunQueueWaitNanoseconds >= before.RunQueueWaitNanoseconds);
    }

    [Fact]
    public void The_schedstat_line_gives_its_second_figure()
    {
        Assert.Equal(456, LinuxThreadClock.ParseWait("123 456 7\n"u8));
        Assert.Equal(-1, LinuxThreadClock.ParseWait("0 0 0\n"u8));
        Assert.Equal(-1, LinuxThreadClock.ParseWait("garbage"u8));
        Assert.Equal(-1, LinuxThreadClock.ParseWait(""u8));
    }

    private sealed class NoSink : IPipelineSink
    {
        public void Motion(string cameraId, Bullseye.Ai.Domain.Motion.MotionChange change)
        {
        }

        public void Track(TrackReport report)
        {
        }

        public byte[] EncodeBestFrame(DecodedFrame frame) => [];
    }

    /// <summary>Notes how many jobs count as computing during each decode.</summary>
    private sealed class WatchedDecoder(IDecoder inner, ComputingJobs computing, List<int> seen) : IDecoder
    {
        public string Path => inner.Path;

        public long Failures => inner.Failures;

        public void Open(StreamFormat format, int analysisWidth) => inner.Open(format, analysisWidth);

        public DecodedFrame? Decode(in EncodedUnit unit)
        {
            lock (seen)
            {
                seen.Add(computing.Now);
            }

            return inner.Decode(unit);
        }

        public void Flush() => inner.Flush();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>Notes how many jobs count as computing each time the reader is asked for its next part.</summary>
    private sealed class WatchedReader(IRecordedReader inner, ComputingJobs computing, List<int> seen) : IRecordedReader
    {
        public async IAsyncEnumerable<RecordedPart> ReadAsync(RecordedWindow window, [EnumeratorCancellation] CancellationToken cancellation)
        {
            await foreach (RecordedPart part in inner.ReadAsync(window, cancellation))
            {
                seen.Add(computing.Now);
                yield return part;
            }

            seen.Add(computing.Now);
        }
    }

    /// <summary>A clock that moves by the given amounts between each frame's two readings; -1 is a figure it does not have.</summary>
    private sealed class SteppingClock(long cpuNsEachFrame, long waitNsEachFrame) : IThreadClock
    {
        private long _reads;

        public bool Disposed { get; private set; }

        public ThreadClockReading Read()
        {
            long frames = (_reads++ + 1) / 2;
            return new ThreadClockReading(cpuNsEachFrame < 0 ? -1 : frames * cpuNsEachFrame, waitNsEachFrame < 0 ? -1 : frames * waitNsEachFrame);
        }

        public void Dispose() => Disposed = true;
    }
}
