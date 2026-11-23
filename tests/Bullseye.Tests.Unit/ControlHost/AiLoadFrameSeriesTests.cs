using Bullseye.Ai.Host;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.AiLoad;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Control;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using AiWire = Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The detector's per-frame figures, from the AI host's running counts to the row and the day's series.</summary>
public sealed class AiLoadFrameSeriesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 8, 0, 0, TimeSpan.Zero);

    private readonly TimeHistogram _wall = new();
    private readonly TimeHistogram _cpu = new();
    private readonly TimeHistogram _wait = new();
    private readonly TimeHistogram _gap = new();
    private readonly TimeHistogram _run = new();
    private long _lookback;
    private long _wakes;
    private long _shadowEarly;
    private long _shadowEarlyMs;
    private long _shadowRescued;
    private string _startId = "s1";

    private static void Add(TimeHistogram histogram, double ms, int times)
    {
        for (int i = 0; i < times; i++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(ms));
        }
    }

    private AiWire.AiStatusReply Status(bool threadTimes = true, long[]? jobs = null, long jobsSum = 0)
    {
        var frames = new AiWire.DetectorFrames { Wall = DetectorFrameStats.ToWire(_wall), ComputingJobsSum = jobsSum };
        frames.FramesByComputingJobs.AddRange(jobs ?? [0, 0, 0, 0]);
        if (threadTimes)
        {
            frames.ThreadCpu = DetectorFrameStats.ToWire(_cpu);
            frames.RunQueueWait = DetectorFrameStats.ToWire(_wait);
        }

        var ai = new AiWire.AiStatusReply { StartId = _startId, Device = "cpu", Model = "yolo", ModelLoaded = true, DetectorFrames = frames };
        ai.Cameras.Add(new AiWire.CameraAnalysisStatus
        {
            CameraId = "gate",
            InferenceMs = 999,
            LookbackFramesTotal = _lookback,
            MotionWakesTotal = _wakes,
            ShadowEarlyTotal = _shadowEarly,
            ShadowEarlyMsTotal = _shadowEarlyMs,
            ShadowRescuedTotal = _shadowRescued,
            FrameGap = DetectorFrameStats.ToWire(_gap),
        });
        ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded", ModelRun = DetectorFrameStats.ToWire(_run) });
        return ai;
    }

    private static ModuleRegistry Registry() => new([("m.json", ModuleManifestTests.Plates().ToJsonString())], ManifestSchema.Builtin());

    private static (AiLoadNow Now, Dictionary<string, double?> Values) Sample(AiLoadBuilder builder, AiWire.AiStatusReply? ai, long unixMs) =>
        builder.Sample(ai, unixMs, "Detection", [Registry().Find("plates")!], new Dictionary<string, int>(), (_, _) => null);

    [Fact]
    public void The_frame_time_is_the_true_median_of_the_window_and_not_the_cameras_average()
    {
        var builder = new AiLoadBuilder();
        Sample(builder, Status(), 0);

        Add(_wall, 200, 90);
        Add(_wall, 800, 10);
        (AiLoadNow now, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);

        AiLoadSourceNow detector = now.Sources[0];
        Assert.InRange(detector.JobMsP50!.Value, 197, 203);
        Assert.InRange(detector.JobMsP95!.Value, 785, 815);
        Assert.InRange(values["detection.p50"]!.Value, 197, 203);
        Assert.InRange(values["detection.p95"]!.Value, 785, 815);
        Assert.InRange(values["detection.p99"]!.Value, 785, 815);
        Assert.Equal(260, values["detection.frame_mean"]!.Value, 3);
    }

    [Fact]
    public void Only_the_frames_since_the_last_sample_count()
    {
        var builder = new AiLoadBuilder();
        Add(_wall, 900, 50);
        Sample(builder, Status(), 0);

        Add(_wall, 100, 10);
        (_, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);
        Assert.InRange(values["detection.p99"]!.Value, 98, 102);

        // Nothing analysed since: no figure, not the last one.
        (AiLoadNow quiet, Dictionary<string, double?> none) = Sample(builder, Status(), 20_000);
        Assert.Null(quiet.Sources[0].JobMsP50);
        Assert.Null(none["detection.p50"]);
    }

    [Fact]
    public void The_cpu_and_the_wait_are_means_a_frame_and_absent_where_they_are_not_measured()
    {
        var builder = new AiLoadBuilder();
        Sample(builder, Status(), 0);
        Add(_wall, 250, 4);
        Add(_cpu, 200, 4);
        Add(_wait, 10, 3);
        Add(_wait, 130, 1);

        (_, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);
        Assert.Equal(200, values["detection.frame_cpu"]!.Value, 3);
        Assert.Equal(40, values["detection.frame_wait"]!.Value, 3);
        Assert.InRange(values["detection.frame_wait_p95"]!.Value, 127, 133);

        var other = new AiLoadBuilder();
        Sample(other, Status(threadTimes: false), 0);
        Add(_wall, 250, 4);
        (_, Dictionary<string, double?> absent) = Sample(other, Status(threadTimes: false), 10_000);
        Assert.NotNull(absent["detection.p50"]);
        Assert.Null(absent["detection.frame_cpu"]);
        Assert.Null(absent["detection.frame_wait"]);
        Assert.Null(absent["detection.frame_wait_p95"]);
    }

    [Fact]
    public void The_jobs_at_each_frames_start_are_summed_up_for_the_window()
    {
        var builder = new AiLoadBuilder();
        Sample(builder, Status(jobs: [5, 0, 0, 0], jobsSum: 0), 0);
        Add(_wall, 100, 4);

        (_, Dictionary<string, double?> values) = Sample(builder, Status(jobs: [6, 2, 1, 0], jobsSum: 4), 10_000);

        Assert.Equal(1, values["detection.jobs_at_frame"]!.Value, 3);
        Assert.Equal(75, values["detection.frames_with_jobs"]!.Value, 3);
    }

    [Fact]
    public void A_camera_row_gives_its_gaps_and_its_lookback_a_wake()
    {
        var builder = new AiLoadBuilder();
        Sample(builder, Status(), 0);
        Add(_gap, 200, 19);
        Add(_gap, 640, 1);
        _lookback = 10;
        _wakes = 2;

        (AiLoadNow now, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);

        AiLoadCameraNow camera = Assert.Single(now.Sources[0].Cameras);
        Assert.InRange(camera.FrameGapMsP50!.Value, 197, 203);
        Assert.InRange(camera.FrameGapMsP95!.Value, 197, 203);
        Assert.InRange(camera.FrameGapMsMax!.Value, 640, 660);
        Assert.Equal(5, camera.LookbackFramesPerWake);
        Assert.InRange(values["detection.gap_p95"]!.Value, 197, 203);

        // No wake in this window: nothing to divide by.
        (AiLoadNow later, _) = Sample(builder, Status(), 20_000);
        Assert.Null(later.Sources[0].Cameras[0].LookbackFramesPerWake);
        Assert.Null(later.Sources[0].Cameras[0].FrameGapMsP50);
    }

    [Fact]
    public void The_shadow_confirm_counts_are_the_windows_growth_with_the_camera_row_a_minute()
    {
        var builder = new AiLoadBuilder();
        (AiLoadNow first, Dictionary<string, double?> none) = Sample(builder, Status(), 0);
        Assert.Null(first.Sources[0].Cameras[0].ShadowEarlyPerMinute);
        Assert.Null(none["detection.shadow_early"]);
        Assert.Null(none["detection.shadow_rescued"]);

        _shadowEarly = 3;
        _shadowEarlyMs = 900;
        _shadowRescued = 1;
        (AiLoadNow now, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);

        Assert.Equal(3, values["detection.shadow_early"]);
        Assert.Equal(300, values["detection.shadow_early_ms"]);
        Assert.Equal(1, values["detection.shadow_rescued"]);
        AiLoadCameraNow camera = Assert.Single(now.Sources[0].Cameras);
        Assert.Equal(18, camera.ShadowEarlyPerMinute);
        Assert.Equal(300, camera.ShadowEarlyMs);
        Assert.Equal(6, camera.ShadowRescuedPerMinute);

        // Nothing new: zero, not absent; no mean of no tracks.
        (AiLoadNow later, Dictionary<string, double?> quiet) = Sample(builder, Status(), 20_000);
        Assert.Equal(0, quiet["detection.shadow_early"]);
        Assert.Null(quiet["detection.shadow_early_ms"]);
        Assert.Equal(0, quiet["detection.shadow_rescued"]);
        Assert.Equal(0, later.Sources[0].Cameras[0].ShadowEarlyPerMinute);
        Assert.Null(later.Sources[0].Cameras[0].ShadowEarlyMs);
    }

    [Fact]
    public void A_camera_row_carries_the_shadow_running_totals_even_before_a_rate()
    {
        _shadowEarly = 7;
        _shadowRescued = 2;
        var builder = new AiLoadBuilder();

        // The first sample has nothing to compare with: no rate, but the totals since the camera's analysis started.
        (AiLoadNow first, _) = Sample(builder, Status(), 0);
        AiLoadCameraNow camera = Assert.Single(first.Sources[0].Cameras);
        Assert.Null(camera.ShadowEarlyPerMinute);
        Assert.Equal(7, camera.ShadowEarlyTotal);
        Assert.Equal(2, camera.ShadowRescuedTotal);

        _shadowEarly = 9;
        (AiLoadNow later, _) = Sample(builder, Status(), 10_000);
        AiLoadCameraNow next = Assert.Single(later.Sources[0].Cameras);
        Assert.Equal(12, next.ShadowEarlyPerMinute);
        Assert.Equal(9, next.ShadowEarlyTotal);
        Assert.Equal(2, next.ShadowRescuedTotal);
    }

    [Fact]
    public void A_minutes_shadow_counts_add_up_its_samples()
    {
        var minute = new AiLoadFrameWindow();
        var first = new AiLoadFrameWindow();
        first.AddCameraShadow(2, 400, 1);
        var second = new AiLoadFrameWindow();
        second.AddCameraShadow(1, 500, 0);
        second.AddCameraShadow(0, 0, 2);
        minute.Add(first);
        minute.Add(second);

        var values = new Dictionary<string, double?>();
        minute.WriteTo(values);

        Assert.Equal(3, values["detection.shadow_early"]);
        Assert.Equal(300, values["detection.shadow_early_ms"]);
        Assert.Equal(3, values["detection.shadow_rescued"]);
    }

    [Fact]
    public void A_camera_whose_analysis_started_again_counts_from_zero()
    {
        var builder = new AiLoadBuilder();
        Add(_gap, 900, 50);
        Sample(builder, Status(), 0);

        var restarted = new TimeHistogram();
        Add(restarted, 200, 3);
        AiWire.AiStatusReply ai = Status();
        ai.Cameras[0].FrameGap = DetectorFrameStats.ToWire(restarted);

        (AiLoadNow now, _) = Sample(builder, ai, 10_000);
        Assert.InRange(now.Sources[0].Cameras[0].FrameGapMsMax!.Value, 200, 208);
    }

    [Fact]
    public void A_new_start_of_the_ai_host_gives_no_figures_until_its_second_sample()
    {
        var builder = new AiLoadBuilder();
        Add(_wall, 100, 5);
        Sample(builder, Status(), 0);

        _startId = "s2";
        (AiLoadNow first, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);
        Assert.Null(first.Sources[0].JobMsP50);
        Assert.Null(values["detection.p50"]);

        Add(_wall, 300, 5);
        (AiLoadNow second, _) = Sample(builder, Status(), 20_000);
        Assert.InRange(second.Sources[0].JobMsP50!.Value, 295, 305);
    }

    [Fact]
    public void A_modules_model_runs_get_their_own_series()
    {
        var builder = new AiLoadBuilder();
        Sample(builder, Status(), 0);
        Add(_run, 900, 19);
        Add(_run, 2000, 1);

        (_, Dictionary<string, double?> values) = Sample(builder, Status(), 10_000);

        Assert.InRange(values["plates.run_p50"]!.Value, 880, 920);
        Assert.InRange(values["plates.run_p95"]!.Value, 880, 920);
    }

    [Fact]
    public void Without_the_ai_host_every_frame_figure_is_absent()
    {
        var builder = new AiLoadBuilder();
        (AiLoadNow now, Dictionary<string, double?> values) = Sample(builder, null, 0);

        Assert.Null(now.Sources[0].JobMsP50);
        Assert.Null(now.Sources[0].JobMsP95);
        foreach (string metric in AiLoadFrameWindow.DetectorMetrics)
        {
            Assert.Null(values[$"detection.{metric}"]);
        }
    }

    [Fact]
    public void A_minutes_percentile_is_that_of_all_its_frames_and_not_the_mean_of_its_samples()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var facts = new SystemFacts();
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ModuleRegistry registry = Registry();
        var sampler = new AiLoadSampler(
            facts, ring, registry, new ModuleFigureIntake(registry, time, NullLogger<ModuleFigureIntake>.Instance),
            () => new Dictionary<string, int>(), time, NullLogger<AiLoadSampler>.Instance);

        void Tick()
        {
            long now = time.GetUtcNow().ToUnixTimeMilliseconds();
            facts.Set(new SystemFactsReading(null, null, Status(), null, null, now));
            sampler.SampleOnce();
        }

        Tick();

        // Two samples of the minute, very unequal: 1000 frames at 100 ms, then 30 at 900 ms. The mean of their p50s would be 500.
        time.Advance(TimeSpan.FromSeconds(10));
        Add(_wall, 100, 1000);
        Tick();
        time.Advance(TimeSpan.FromSeconds(10));
        Add(_wall, 900, 30);
        Tick();

        // The next minute's first sample closes this one; its own frames belong to the new minute.
        time.Advance(TimeSpan.FromSeconds(40));
        Add(_wall, 5000, 500);
        Tick();

        long at = T0.ToUnixTimeMilliseconds();
        double? p50 = ring.Series("detection.p50", at).Values[^1];
        double? p99 = ring.Series("detection.p99", at).Values[^1];
        Assert.InRange(p50!.Value, 98, 102);
        Assert.InRange(p99!.Value, 880, 920);
    }
}
