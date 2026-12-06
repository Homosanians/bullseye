using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// One camera's share of the detector's work now: frames analysed a second, frames skipped a minute because the detector was busy or the rate cap
/// was not due; since the last sample, the gaps between its analysed frames while awake (the longest known to its histogram bucket), and the
/// lookback frames sent for each motion wake. The shadow confirm rule (confirm at hit 2 at min_score + 0.1, counted, never applied): tracks a
/// minute it would have confirmed sooner, by how many ms on average, and tracks a minute it would have added. Null: nothing of that kind in the
/// window.
/// </summary>
public sealed record AiLoadCameraNow(
    string Id,
    double? AnalysedPerSecond,
    double? SkippedBusyPerMinute,
    double? SkippedRatePerMinute,
    double? FrameGapMsP50 = null,
    double? FrameGapMsP95 = null,
    double? FrameGapMsMax = null,
    double? LookbackFramesPerWake = null,
    double? ShadowEarlyPerMinute = null,
    double? ShadowEarlyMs = null,
    double? ShadowRescuedPerMinute = null,
    long? ShadowEarlyTotal = null,
    long? ShadowRescuedTotal = null);

/// <summary>One of a module's own figures now: a gauge's value, or a counter's rate a second; null until it reports one.</summary>
public sealed record AiLoadFigureNow(string Id, string Label, string Unit, string Kind, double? Value);

/// <summary>
/// One row of the AI load: the detector (<paramref name="Kind"/> <c>detector</c>) or a module (<c>module</c>). <paramref name="State"/> is
/// <c>active</c> (working now), <c>loaded</c> (models in memory, no work now), <c>idle</c> (nothing loaded: the detector's model unloads
/// after its idle minutes and loads again at the next motion), <c>failed</c> (a module cut off, or the detector's model refused) or <c>stuck</c> (a job that does not return), null while the AI host is away. CPU and accelerator are seconds of work a
/// minute; <paramref name="RateUnit"/> says what <paramref name="RatePerSecond"/> counts (<c>frames</c> or <c>jobs</c>). Null: not measured
/// (the first sample after a start has no rates yet). <paramref name="BackgroundSecondsPerMinute"/>, a module's only: of its CPU and accelerator
/// seconds, those of work asked for on old footage (catch-up, re-index, measure), never live; the "over its usual load" check leaves it out.
/// </summary>
public sealed record AiLoadSourceNow(
    string Id,
    string Kind,
    string Name,
    string? State,
    long? StuckSinceUnixMs,
    double? CpuSecondsPerMinute,
    double? AcceleratorSecondsPerMinute,
    long? MemoryBytes,
    double? RatePerSecond,
    string RateUnit,
    double? SkippedPerMinute,
    double? SkippedBusyPerMinute,
    double? SkippedRatePerMinute,
    double? ErrorsPerMinute,
    int? Queue,
    double? JobMsP50,
    double? JobMsP95,
    int? Restarts,
    IReadOnlyList<AiLoadFigureNow> Figures,
    IReadOnlyList<AiLoadCameraNow> Cameras,
    double? BackgroundSecondsPerMinute = null)
{
    /// <summary>CPU and accelerator seconds a minute together: what the sparkline and the "over its usual load" check read.</summary>
    public double? Load => CpuSecondsPerMinute is null && AcceleratorSecondsPerMinute is null ? null : (CpuSecondsPerMinute ?? 0) + (AcceleratorSecondsPerMinute ?? 0);
}

/// <summary>Every row of the AI load at one sample.</summary>
public sealed record AiLoadNow(long UnixMs, IReadOnlyList<AiLoadSourceNow> Sources)
{
    public static AiLoadNow Empty { get; } = new(0, []);

    /// <summary>The second look at skipped moments; null while no camera has it on.</summary>
    public AiLoadRecheckNow? Recheck { get; init; }
}

/// <summary>
/// Turns the AI host's running totals into the AI load's figures (2026-11-15): each sample's rates are the change since the previous
/// one over the time between them, a total that went down (a camera's analysis or the AI host started again) counts from zero, and the
/// first sample after the AI host starts (a new <c>start_id</c>) has no rates. Also gives each series' value for the history. Not
/// thread-safe: one sampler calls it.
/// </summary>
public sealed class AiLoadBuilder
{
    /// <summary>The detector's row id: the core's detection module.</summary>
    public const string Detector = "detection";

    private string? _startId;
    private long _lastUnixMs;
    private Dictionary<string, CameraAnalysisStatus> _cameras = new(StringComparer.Ordinal);
    private Dictionary<string, ModuleStatus> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Module, string Id), double> _counters = [];
    private readonly Dictionary<string, long> _dropped = new(StringComparer.Ordinal);
    private DetectorFrames? _frames;

    /// <summary>The detector's frames and the modules' model runs between the last two samples: what the sampler adds up over a minute. Valid until the next sample.</summary>
    public AiLoadFrameWindow LastWindow { get; } = new();

    /// <summary>
    /// One sample. <paramref name="ai"/> is the AI host's status (null: away or detection off); <paramref name="modules"/> the modules
    /// to show a row for; <paramref name="queue"/> the jobs each module has waiting; <paramref name="figure"/> a module's latest own figure;
    /// <paramref name="dropped"/> the jobs the control host's queue dropped for a module since it started (footage gone, attempts used up).
    /// </summary>
    public (AiLoadNow Now, Dictionary<string, double?> Values) Sample(
        AiStatusReply? ai,
        long unixMs,
        string detectorName,
        IReadOnlyList<ModuleManifest> modules,
        IReadOnlyDictionary<string, int> queue,
        Func<string, string, KeptFigure?> figure,
        Func<string, long>? dropped = null,
        double? elapsedSeconds = null)
    {
        _droppedNow = dropped ?? (_ => 0);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(figure);

        // The time since the previous sample: the monotonic clock's when the caller has it (a wall clock stepped back or forward then
        // changes nothing), else the wall clock's. None, or none forward, gives no rates and the totals start again from this sample.
        double? since = elapsedSeconds ?? (unixMs > _lastUnixMs ? (unixMs - _lastUnixMs) / 1000.0 : null);
        double? seconds = ai is not null && _startId == ai.StartId && since > 0 ? since : null;
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        LastWindow.Clear();
        var sources = new List<AiLoadSourceNow> { DetectorRow(ai, seconds, detectorName, values) };
        foreach (ModuleManifest module in modules.Where(module => module.Id != Detector))
        {
            sources.Add(ModuleRow(ai, seconds, module, queue, figure, values));
        }

        // The rows' frame times, and the series of this sample's frames, come from what the window now holds.
        (double? p50, double? p95) = LastWindow.FrameMs;
        sources[0] = sources[0] with { JobMsP50 = p50, JobMsP95 = p95 };
        LastWindow.WriteTo(values);

        if (ai is not null)
        {
            _startId = ai.StartId;
            _lastUnixMs = unixMs;
            _cameras = ai.Cameras.ToDictionary(camera => camera.CameraId, StringComparer.Ordinal);
            _modules = ai.Modules.ToDictionary(module => module.Module, StringComparer.Ordinal);
            _frames = ai.DetectorFrames;
        }

        return (new AiLoadNow(unixMs, sources), values);
    }

    private Func<string, long> _droppedNow = _ => 0;

    private AiLoadSourceNow DetectorRow(AiStatusReply? ai, double? seconds, string name, Dictionary<string, double?> values)
    {
        if (ai is null)
        {
            Keep(values, Detector, null, null, null, null, null, null, null, null, null, null, null);
            return new AiLoadSourceNow(Detector, "detector", name, null, null, null, null, null, null, "frames", null, null, null, null, null, null, null, null, [], []);
        }

        bool onAccelerator = OnAccelerator(ai.Device);
        double analysed = 0, busy = 0, capped = 0, decodeMs = 0, inferenceMs = 0;
        var cameras = new List<AiLoadCameraNow>();
        foreach (CameraAnalysisStatus camera in ai.Cameras.OrderBy(camera => camera.CameraId, StringComparer.Ordinal))
        {
            _cameras.TryGetValue(camera.CameraId, out CameraAnalysisStatus? before);
            double dAnalysed = Grew(camera.AnalysedFramesTotal, before?.AnalysedFramesTotal);
            double dBusy = Grew(camera.ShedFramesTotal, before?.ShedFramesTotal);
            double dCapped = Grew(camera.RateSkippedFramesTotal, before?.RateSkippedFramesTotal);
            analysed += dAnalysed;
            busy += dBusy;
            capped += dCapped;
            decodeMs += Grew(camera.DecodeMsTotal, before?.DecodeMsTotal);
            inferenceMs += Grew(camera.InferenceMsTotal, before?.InferenceMsTotal);
            if (seconds is double s)
            {
                // A camera first seen now has no earlier counts to compare: what it brings is from before this window.
                (double? gapP50, double? gapP95, double? gapMax) = before is null ? (null, null, null) : LastWindow.AddCameraGaps(camera.FrameGap, before.FrameGap);
                double wakes = Grew(camera.MotionWakesTotal, before?.MotionWakesTotal);
                double? perWake = wakes > 0 ? Round(Grew(camera.LookbackFramesTotal, before?.LookbackFramesTotal) / wakes) : null;
                double? early = null, earlyMs = null, rescued = null;
                if (before is not null)
                {
                    double dEarly = Grew(camera.ShadowEarlyTotal, before.ShadowEarlyTotal);
                    double dEarlyMs = Grew(camera.ShadowEarlyMsTotal, before.ShadowEarlyMsTotal);
                    double dRescued = Grew(camera.ShadowRescuedTotal, before.ShadowRescuedTotal);
                    LastWindow.AddCameraShadow((long)dEarly, (long)dEarlyMs, (long)dRescued);
                    early = Round(dEarly / s * 60);
                    earlyMs = dEarly > 0 ? Round(dEarlyMs / dEarly) : null;
                    rescued = Round(dRescued / s * 60);
                }

                cameras.Add(new AiLoadCameraNow(camera.CameraId, Round(dAnalysed / s), Round(dBusy / s * 60), Round(dCapped / s * 60), gapP50, gapP95, gapMax, perWake,
                    early, earlyMs, rescued, camera.ShadowEarlyTotal, camera.ShadowRescuedTotal));
            }
            else
            {
                // No rate yet, but the running totals since the camera's analysis started are known already.
                cameras.Add(new AiLoadCameraNow(camera.CameraId, null, null, null, ShadowEarlyTotal: camera.ShadowEarlyTotal, ShadowRescuedTotal: camera.ShadowRescuedTotal));
            }
        }

        if (seconds is not null)
        {
            LastWindow.AddDetector(ai.DetectorFrames, _frames);
        }

        double? cpu = null, accelerator = null, rate = null, skippedBusy = null, skippedRate = null;
        if (seconds is double sec)
        {
            double perMinute = 60 / sec;
            cpu = Round((decodeMs + (onAccelerator ? 0 : inferenceMs)) / 1000 * perMinute);
            accelerator = Round((onAccelerator ? inferenceMs : 0) / 1000 * perMinute);
            rate = Round(analysed / sec);
            skippedBusy = Round(busy * perMinute);
            skippedRate = Round(capped * perMinute);
        }

        // Failed only when the model asked for was refused. A model unloaded after its idle minutes loads again at the next motion: idle.
        bool refused = ai.Models.Any(model => model.Name == ai.Model && model.Refused.Length > 0);
        string state = rate > 0 ? "active"
            : refused ? "failed"
            : ai.ModelLoaded ? "loaded"
            : "idle";
        double? skipped = skippedBusy is null ? null : skippedBusy + skippedRate;
        Keep(values, Detector, cpu, accelerator, null, rate, skipped, null, null, null, null, null, (skippedBusy, skippedRate));
        return new AiLoadSourceNow(Detector, "detector", name, state, null, cpu, accelerator, null, rate, "frames", skipped, skippedBusy, skippedRate,
            null, null, null, null, null, [], cameras);
    }

    private AiLoadSourceNow ModuleRow(AiStatusReply? ai, double? seconds, ModuleManifest module, IReadOnlyDictionary<string, int> queue,
        Func<string, string, KeptFigure?> figure, Dictionary<string, double?> values)
    {
        int? waiting = queue.TryGetValue(module.Id, out int count) ? count : 0;
        List<AiLoadFigureNow> own = [.. module.Metrics.Select(metric => Own(module.Id, metric, seconds, figure))];
        if (ai is null)
        {
            Keep(values, module.Id, null, null, null, null, null, null, waiting, null, null, null, null);
            values[$"{module.Id}.background"] = null;
            KeepOwn(values, module.Id, own.Select(f => f with { Value = null }));
            return new AiLoadSourceNow(module.Id, "module", module.Name, null, null, null, null, null, null, "jobs", null, null, null, null, waiting, null, null, null,
                [.. own.Select(f => f with { Value = null })], []);
        }

        ModuleStatus status = ai.Modules.FirstOrDefault(m => m.Module == module.Id) ?? new ModuleStatus { Module = module.Id, State = "idle" };
        _modules.TryGetValue(module.Id, out ModuleStatus? before);
        double? cpu = null, accelerator = null, background = null, rate = null, refused = null, failed = null;
        long droppedTotal = _droppedNow(module.Id);
        bool hadDropped = _dropped.TryGetValue(module.Id, out long droppedBefore);
        _dropped[module.Id] = droppedTotal;
        if (seconds is double s)
        {
            double perMinute = 60 / s;
            cpu = Round(Grew(status.CpuSecondsTotal, before?.CpuSecondsTotal) * perMinute);
            accelerator = Round(Grew(status.AcceleratorSecondsTotal, before?.AcceleratorSecondsTotal) * perMinute);
            background = Round(Grew(status.BackgroundSecondsTotal, before?.BackgroundSecondsTotal) * perMinute);
            rate = Round(Grew(status.JobsDoneTotal + status.JobsFailedTotal, before is null ? null : before.JobsDoneTotal + before.JobsFailedTotal) / s);

            // Skipped: jobs the module's slot refused, and jobs the queue dropped for it.
            refused = Round((Grew(status.JobsRefusedTotal, before?.JobsRefusedTotal) + Grew(droppedTotal, hadDropped ? droppedBefore : null)) * perMinute);
            failed = Round(Grew(status.JobsFailedTotal, before?.JobsFailedTotal) * perMinute);
            if (before is not null)
            {
                LastWindow.AddModelRuns(module.Id, status.ModelRun, before.ModelRun);
            }
        }

        string state = status.StuckSinceUnixMs > 0 ? "stuck"
            : status.State == "failed" ? "failed"
            : status.State == "running" || rate > 0 ? "active"
            : status.State == "loaded" ? "loaded"
            : "idle";
        double? p50 = status.JobMsP50 > 0 ? Round(status.JobMsP50) : null;
        double? p95 = status.JobMsP95 > 0 ? Round(status.JobMsP95) : null;
        Keep(values, module.Id, cpu, accelerator, status.ResidentBytes, rate, refused, failed, waiting, p50, p95, status.Restarts, null);
        values[$"{module.Id}.background"] = background;
        KeepOwn(values, module.Id, own);
        return new AiLoadSourceNow(module.Id, "module", module.Name, state, status.StuckSinceUnixMs > 0 ? status.StuckSinceUnixMs : null,
            cpu, accelerator, status.ResidentBytes, rate, "jobs", refused, null, null, failed, waiting, p50, p95, status.Restarts, own, [], background);
    }

    /// <summary>A module's figure now: a gauge's latest value; a counter's rate a second since the previous sample (0 when it did not move).</summary>
    private AiLoadFigureNow Own(string module, ModuleMetric metric, double? seconds, Func<string, string, KeptFigure?> figure)
    {
        KeptFigure? latest = figure(module, metric.Id);
        double? value;
        if (!metric.Counter)
        {
            value = latest?.Value;
        }
        else
        {
            bool had = _counters.TryGetValue((module, metric.Id), out double before);
            value = latest is { } now && had && seconds is double s ? Round(Grew(now.Value, before) / s) : null;
            if (latest is { } kept)
            {
                _counters[(module, metric.Id)] = kept.Value;
            }
        }

        return new AiLoadFigureNow(metric.Id, metric.Label, metric.Unit, metric.Kind, value is double v ? Round(v) : null);
    }

    private static void Keep(Dictionary<string, double?> values, string id, double? cpu, double? accelerator, double? memory, double? rate,
        double? skipped, double? errors, double? queue, double? p50, double? p95, double? restarts, (double? Busy, double? Rate)? detector)
    {
        values[$"{id}.load"] = cpu is null && accelerator is null ? null : (cpu ?? 0) + (accelerator ?? 0);
        values[$"{id}.cpu"] = cpu;
        values[$"{id}.accelerator"] = accelerator;
        values[$"{id}.rate"] = rate;
        values[$"{id}.skipped"] = skipped;
        values[$"{id}.p50"] = p50;
        if (detector is { } split)
        {
            values[$"{id}.skipped_busy"] = split.Busy;
            values[$"{id}.skipped_rate"] = split.Rate;
            return;
        }

        values[$"{id}.memory"] = memory;
        values[$"{id}.errors"] = errors;
        values[$"{id}.queue"] = queue;
        values[$"{id}.p95"] = p95;
        values[$"{id}.restarts"] = restarts;
    }

    private static void KeepOwn(Dictionary<string, double?> values, string id, IEnumerable<AiLoadFigureNow> own)
    {
        foreach (AiLoadFigureNow figure in own)
        {
            values[$"{id}.own.{figure.Id}"] = figure.Value;
        }
    }

    /// <summary>How much a running total grew; a total lower than before started again, so all of it is new.</summary>
    private static double Grew(double now, double? before) => before is double b && now >= b ? now - b : before is null ? 0 : now;

    private static bool OnAccelerator(string device) => device.Length > 0 && device is not ("cpu" or "openvino-cpu" or "fake");

    private static double Round(double value) => Math.Round(value, 3);
}
