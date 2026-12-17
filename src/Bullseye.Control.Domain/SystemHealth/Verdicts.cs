using System.Globalization;

namespace Bullseye.Control.Domain.SystemHealth;

/// <summary>How a verdict reads on the System page.</summary>
public enum VerdictState
{
    Ok,
    Warning,
    Problem,
}

/// <summary>One sentence naming the bottleneck, one optional evidence line and the cameras it concerns.</summary>
public sealed record Verdict(VerdictState State, string Sentence, string? Evidence, IReadOnlyList<string> CameraIds);

/// <summary>
/// One camera over the recent window. Drop counters are frames dropped in the window by cause;
/// <see cref="UsualReceivedFps"/> is the median of the last hour's minute points;
/// <see cref="SkippedPercent"/> is the share of frames the detector skipped (0–100).
/// </summary>
public sealed record CameraWindow(
    string CameraId,
    string Name,
    double? DroppedSlowDisk,
    double? DroppedTooLarge,
    double? DroppedWriterStopped,
    double? ReceivedFps,
    double? UsualReceivedFps,
    long ReconnectsAdded,
    bool Detecting,
    double? SkippedPercent,
    double? InferenceMs);

/// <summary>
/// The box over the recent window. <see cref="WriteQueueShare"/> and <see cref="GpuBusy"/> are shares (0–1);
/// pressures are the percent of time work waited (0–100); <see cref="DetectionDevice"/> is the AI host's
/// device string (<c>openvino-gpu</c>, <c>openvino-cpu</c>, <c>cpu</c>, <c>fake</c>).
/// </summary>
public sealed record BoxWindow(
    double? WriteQueueShare,
    double? PressureCpu,
    double? PressureIo,
    double? PressureMemory,
    double? GpuBusy,
    string? DetectionDevice,
    bool MediaReachable,
    bool AiReachable);

/// <summary>
/// Names the recording and the detection bottleneck from measured frame losses and pressure stall
/// over the last 10 minutes. Lost frames never read as all well.
/// </summary>
public static class Verdicts
{
    /// <summary>A camera skipping more than this percent of its frames means the detector is at capacity.</summary>
    public const double SkippedWarningPercent = 5;

    /// <summary>A camera skipping more than this percent skips most of its frames.</summary>
    public const double SkippedProblemPercent = 50;

    /// <summary>A write queue past this share of its budget means the disk is close to its limit.</summary>
    public const double WriteQueueWarningShare = 0.5;

    /// <summary>Work waiting for a resource more than this percent of the time is a stall worth naming.</summary>
    public const double PressureHighPercent = 20;

    /// <summary>A GPU busy at least this share of the time is where detection waits.</summary>
    public const double GpuBusyHigh = 0.9;

    /// <summary>A camera receiving less than this share of its usual frame rate has a weak camera link.</summary>
    public const double CameraLinkShare = 0.8;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private enum DropCause
    {
        SlowDisk,
        TooLarge,
        WriterStopped,
    }

    /// <summary>The recording verdict: drops are a problem, a weak camera link or a near-full disk a warning.</summary>
    public static Verdict Recording(BoxWindow box, IReadOnlyList<CameraWindow> cameras)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(cameras);

        string? evidence = StallEvidence(box);

        if (!box.MediaReachable)
        {
            return new Verdict(VerdictState.Problem, "Recording is not running", evidence, Ids([.. cameras]));
        }

        List<CameraWindow> dropping = cameras.Where(Dropped).ToList();
        if (dropping.Count > 0)
        {
            string sentence = $"{Cameras(dropping.Count)} dropped frames: {CauseWords(WorstCause(dropping))}";
            return new Verdict(VerdictState.Problem, sentence, evidence, Ids(dropping));
        }

        List<CameraWindow> weakLink = cameras.Where(WeakLink).ToList();
        if (weakLink.Count > 0)
        {
            string verb = weakLink.Count == 1 ? "receives" : "receive";
            string sentence = $"{Cameras(weakLink.Count)} {verb} fewer frames than usual: camera link";
            return new Verdict(VerdictState.Warning, sentence, evidence, Ids(weakLink));
        }

        if (box.WriteQueueShare > WriteQueueWarningShare || box.PressureIo > PressureHighPercent)
        {
            return new Verdict(
                VerdictState.Warning, "Recording keeps up, but the disk is close to its limit", evidence, []);
        }

        string allWell = cameras.Count switch
        {
            0 => "No cameras to record",
            1 => "1 camera recording every frame",
            _ => $"All {cameras.Count.ToString(Invariant)} cameras recording every frame",
        };
        return new Verdict(VerdictState.Ok, allWell, null, []);
    }

    /// <summary>The detection verdict: skipping frames is a warning, most frames or no AI host a problem.</summary>
    public static Verdict Detection(BoxWindow box, IReadOnlyList<CameraWindow> cameras)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(cameras);

        List<CameraWindow> detecting = cameras.Where(c => c.Detecting).ToList();
        if (detecting.Count == 0)
        {
            return new Verdict(VerdictState.Ok, "Detection is off", null, []);
        }

        if (!box.AiReachable)
        {
            return new Verdict(VerdictState.Problem, "Detection is not running", null, Ids(detecting));
        }

        List<CameraWindow> mostly = detecting.Where(c => c.SkippedPercent > SkippedProblemPercent).ToList();
        if (mostly.Count > 0)
        {
            string sentence = mostly.Count == 1
                ? "1 camera skips most of its frames"
                : $"{Cameras(mostly.Count)} skip most of their frames";
            return new Verdict(VerdictState.Problem, sentence, DetectorEvidence(box, mostly), Ids(mostly));
        }

        List<CameraWindow> skipping = detecting.Where(c => c.SkippedPercent > SkippedWarningPercent).ToList();
        if (skipping.Count > 0)
        {
            string verb = skipping.Count == 1 ? "skips" : "skip";
            string sentence = $"Detector is at capacity: {Cameras(skipping.Count)} {verb} frames";
            return new Verdict(VerdictState.Warning, sentence, DetectorEvidence(box, skipping), Ids(skipping));
        }

        return new Verdict(VerdictState.Ok, "Every camera analysed as asked", null, []);
    }

    private static bool Dropped(CameraWindow camera) =>
        Lost(camera.DroppedSlowDisk) + Lost(camera.DroppedTooLarge) + Lost(camera.DroppedWriterStopped) > 0;

    // Only positive, finite frames count: a reset (negative) or broken (NaN) counter must not hide another cause.
    private static double Lost(double? frames) =>
        frames is > 0 and < double.PositiveInfinity ? frames.Value : 0;

    private static bool WeakLink(CameraWindow camera) =>
        camera.ReconnectsAdded > 0
        || (camera.ReceivedFps is { } received
            && camera.UsualReceivedFps is { } usual
            && received < CameraLinkShare * usual);

    private static DropCause WorstCause(List<CameraWindow> dropping)
    {
        (DropCause Cause, double Frames)[] totals =
        [
            (DropCause.SlowDisk, dropping.Sum(c => Lost(c.DroppedSlowDisk))),
            (DropCause.TooLarge, dropping.Sum(c => Lost(c.DroppedTooLarge))),
            (DropCause.WriterStopped, dropping.Sum(c => Lost(c.DroppedWriterStopped))),
        ];

        // MaxBy keeps the first of equals, so a tie names the cause listed first.
        return totals.MaxBy(t => t.Frames).Cause;
    }

    private static string CauseWords(DropCause cause) => cause switch
    {
        DropCause.SlowDisk => "disk too slow",
        DropCause.TooLarge => "write queue too small",
        _ => "writer stopped",
    };

    /// <summary>The strongest of the CPU, I/O and memory stalls above the threshold, or null.</summary>
    private static string? StallEvidence(BoxWindow box)
    {
        (string Resource, double? Percent)[] stalls =
        [
            ("CPU", box.PressureCpu),
            ("disk", box.PressureIo),
            ("memory", box.PressureMemory),
        ];

        (string Resource, double? Percent) worst = stalls.MaxBy(s => s.Percent ?? double.MinValue);
        return worst.Percent > PressureHighPercent ? Waited(worst.Resource, worst.Percent.Value) : null;
    }

    /// <summary>Where the detector waits: a stalled CPU it runs on, a full GPU, its frame time, else the box stall.</summary>
    private static string? DetectorEvidence(BoxWindow box, List<CameraWindow> skipping)
    {
        double? inferenceMs = skipping.Max(c => c.InferenceMs);

        if (RunsOnCpu(box.DetectionDevice) && box.PressureCpu is { } cpu && cpu > PressureHighPercent)
        {
            string runs = inferenceMs is { } ms
                ? $"Detection runs on the CPU and takes {Whole(ms)} ms a frame. "
                : "Detection runs on the CPU. ";
            return runs + Waited("CPU", cpu);
        }

        if (box.GpuBusy is { } gpu && gpu >= GpuBusyHigh)
        {
            return $"The GPU was {Whole(gpu * 100)}% busy.";
        }

        if (inferenceMs is { } time)
        {
            return $"Detection takes {Whole(time)} ms a frame.";
        }

        return StallEvidence(box);
    }

    // The AI host reports "cpu" or "openvino-cpu" for the CPU, "openvino-gpu" or "cuda" for a GPU.
    private static bool RunsOnCpu(string? device) =>
        device is not null && device.EndsWith("cpu", StringComparison.OrdinalIgnoreCase);

    private static string Waited(string resource, double percent) =>
        $"Work waited for the {resource} {Whole(percent)}% of the last 10 minutes.";

    private static string Cameras(int count) =>
        count == 1 ? "1 camera" : $"{count.ToString(Invariant)} cameras";

    private static string Whole(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", Invariant);

    private static List<string> Ids(List<CameraWindow> cameras) => cameras.Select(c => c.CameraId).ToList();
}
