using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// One camera's share of the detector's work now, by its name as the Devices page shows it; since the last sample, the gaps in ms between its
/// analysed frames while awake (the longest to within its histogram bucket) and the lookback frames sent for each motion wake. Null: not measured
/// yet, or nothing of that kind since the last sample. The shadow confirm rule (confirm at hit 2 at min_score + 0.1, counted, never applied): tracks
/// a minute it would have confirmed sooner, the mean ms sooner, and tracks a minute it would have added; and the two counts as running totals
/// since the camera's analysis started (lower after the AI host or the camera started again).
/// </summary>
public sealed record AiLoadCameraModel(
    string Id,
    string Name,
    double? AnalysedPerSecond,
    double? SkippedBusyPerMinute,
    double? SkippedRatePerMinute,
    double? FrameGapMsP50,
    double? FrameGapMsP95,
    double? FrameGapMsMax,
    double? LookbackFramesPerWake,
    double? ShadowEarlyPerMinute,
    double? ShadowEarlyMs,
    double? ShadowRescuedPerMinute,
    long? ShadowEarlyTotal,
    long? ShadowRescuedTotal);

/// <summary>One of a module's own figures: <paramref name="Label"/> is a key of the module's text catalog (its namespace is the module id).</summary>
public sealed record AiLoadFigureModel(string Id, string Label, string Unit, string Kind, double? Value);

/// <summary>
/// One row of the AI load: the detector or a module. <paramref name="State"/>: <c>active</c>, <c>loaded</c>, <c>idle</c>, <c>failed</c>,
/// <c>stuck</c>, or null while the AI host is away. CPU and accelerator in seconds of work a minute; <paramref name="RatePerSecond"/> in
/// <paramref name="RateUnit"/> (<c>frames</c> or <c>jobs</c>) a second; skipped (the detector's frames, busy and rate cap) and errors a
/// minute; job times in ms (the detector's are the median and the 95th percentile of its frames since the last sample, all cameras). <paramref name="OverUsual"/>: its load of the last 10 minutes is
/// far over its usual. <paramref name="Spark"/> is its CPU and accelerator load over the last 24 h, a point every
/// <paramref name="SparkStepMs"/> from <paramref name="SparkStartUnixMs"/>. <paramref name="BackgroundSecondsPerMinute"/>, a module's only: of
/// its CPU and accelerator, the seconds a minute of work asked for on old footage (catch-up, re-index, measure), which
/// <paramref name="OverUsual"/> leaves out. Null: not measured yet.
/// </summary>
public sealed record AiLoadSourceModel(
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
    bool OverUsual,
    long SparkStartUnixMs,
    int SparkStepMs,
    IReadOnlyList<double?> Spark,
    IReadOnlyList<AiLoadFigureModel> Figures,
    IReadOnlyList<AiLoadCameraModel> Cameras,
    double? BackgroundSecondsPerMinute = null);

/// <summary>
/// The second look at skipped moments (<c>detection.recheck_skipped</c>) now: the moments waiting, the footage they hold in seconds and when the
/// oldest began; what came of them since <paramref name="CountsSinceUnixMs"/> (null: counted since before the box dated its counts); and whether
/// it falls behind over the last <paramref name="BehindHours"/> hours: <paramref name="GrewBy"/> more moments wait than then (null: not measured
/// then), <paramref name="Dropped"/> were let go because too many waited.
/// </summary>
public sealed record AiLoadRecheckModel(
    int Waiting,
    double WaitingSeconds,
    long? OldestUnixMs,
    int Looked,
    int Found,
    int FootageGone,
    int TooMany,
    int Failed,
    long? CountsSinceUnixMs,
    bool Behind,
    int? GrewBy,
    int Dropped,
    int BehindHours);

/// <summary>The AI load now: a row for the detector, then one per module; the second look at skipped moments while some camera has it on.</summary>
public sealed record AiLoadModel(long NowUnixMs, IReadOnlyList<AiLoadSourceModel> Sources, AiLoadRecheckModel? Recheck = null);

/// <summary>A row's series over the last 24 h, a point a minute, each keyed <c>{source}.{metric}</c> (own figures <c>{source}.own.{id}</c>).</summary>
public sealed record AiLoadSeriesModel(IReadOnlyList<SeriesModel> Series);

/// <summary>
/// <c>GET system/ai-load</c>: every row of the AI load now, with its day's sparkline; <c>GET system/ai-load/series?source=…[&amp;metric=…]</c>:
/// one row's series over the last 24 h at one point a minute (all of them without <c>metric</c>); <c>source=recheck</c> is the second look at
/// skipped moments' (<see cref="AiLoadRecheck.Metrics"/>). Admins only, as the System page.
/// </summary>
public static class AiLoadApi
{
    /// <summary>The series a row may have, besides its own figures.</summary>
    public static readonly IReadOnlyList<string> Metrics =
    [
        "load", "cpu", "accelerator", "background", "memory", "rate", "skipped", "skipped_busy", "skipped_rate", "errors", "queue", "p50", "p95", "restarts",
        .. AiLoadFrameWindow.DetectorMetrics.Except(["p50", "p95"]), .. AiLoadFrameWindow.ModuleMetrics,
    ];

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("system/ai-load", (AiLoadSampler sampler, CameraStore cameras, TimeProvider time) =>
            Results.Ok(Build(sampler, cameras.List().ToDictionary(camera => camera.Id, camera => camera.Name, StringComparer.Ordinal), time.GetUtcNow().ToUnixTimeMilliseconds())))
        .WithName("GetAiLoad").WithTags("System")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<AiLoadModel>();

        api.MapGet("system/ai-load/series", (string? source, string? metric, AiLoadSampler sampler, TimeProvider time) =>
        {
            // A row of the last sample, else (right after a restart, before the first sample) a row the ring still keeps a day of.
            bool recheck = source == AiLoadRecheck.Source;
            AiLoadSourceNow? row = recheck ? null : sampler.Now.Sources.FirstOrDefault(each => each.Id == source);
            string prefix = $"{source}.";
            string[] kept = [.. sampler.Ring.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Select(key => key[prefix.Length..])];
            if (row is null && kept.Length == 0 && !(recheck && sampler.Now.Recheck is not null))
            {
                return Problems.Of(StatusCodes.Status404NotFound, Problems.NotFound, "There is no such row of the AI load");
            }

            string[] metrics = recheck ? [.. AiLoadRecheck.Metrics]
                : row is null ? [.. Metrics.Where(kept.Contains), .. kept.Where(each => each.StartsWith("own.", StringComparison.Ordinal))]
                : [.. Metrics, .. row.Figures.Select(figure => "own." + figure.Id)];
            string id = row?.Id ?? source!;
            if (metric is not null && !metrics.Contains(metric, StringComparer.Ordinal))
            {
                return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "The request cannot be used as it is",
                    errors: [new FieldError("metric", "Must be one of the row's series.")]);
            }

            long now = time.GetUtcNow().ToUnixTimeMilliseconds();
            HashSet<string> held = [.. sampler.Ring.Keys];
            var series = new List<SeriesModel>();
            foreach (string each in metric is null ? metrics : [metric])
            {
                string key = $"{id}.{each}";
                if (!held.Contains(key) && metric is null)
                {
                    continue;
                }

                (long start, IReadOnlyList<double?> values) = sampler.Ring.Series(key, now);
                series.Add(new SeriesModel(key, start, AiLoadRing.StepMs, values));
            }

            return Results.Ok(new AiLoadSeriesModel(series));
        })
        .WithName("GetAiLoadSeries").WithTags("System")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<AiLoadSeriesModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }

    internal static AiLoadModel Build(AiLoadSampler sampler, IReadOnlyDictionary<string, string> cameraNames, long nowUnixMs)
    {
        AiLoadNow now = sampler.Now;
        var rows = new List<AiLoadSourceModel>(now.Sources.Count);
        foreach (AiLoadSourceNow source in now.Sources)
        {
            (long start, int step, IReadOnlyList<double?> spark) = sampler.Spark($"{source.Id}.load", nowUnixMs);
            rows.Add(new AiLoadSourceModel(
                source.Id, source.Kind, source.Name, source.State, source.StuckSinceUnixMs, source.CpuSecondsPerMinute, source.AcceleratorSecondsPerMinute,
                source.MemoryBytes, source.RatePerSecond, source.RateUnit, source.SkippedPerMinute, source.SkippedBusyPerMinute, source.SkippedRatePerMinute,
                source.ErrorsPerMinute, source.Queue, source.JobMsP50, source.JobMsP95, source.Restarts,
                sampler.Troubles.Any(trouble => trouble.Source == source.Id && !trouble.Stuck),
                start, step, spark,
                [.. source.Figures.Select(figure => new AiLoadFigureModel(figure.Id, figure.Label, figure.Unit, figure.Kind, figure.Value))],
                [
                    .. source.Cameras.Where(camera => cameraNames.ContainsKey(camera.Id)).Select(camera => new AiLoadCameraModel(
                        camera.Id, cameraNames[camera.Id], camera.AnalysedPerSecond, camera.SkippedBusyPerMinute, camera.SkippedRatePerMinute,
                        camera.FrameGapMsP50, camera.FrameGapMsP95, camera.FrameGapMsMax, camera.LookbackFramesPerWake,
                        camera.ShadowEarlyPerMinute, camera.ShadowEarlyMs, camera.ShadowRescuedPerMinute, camera.ShadowEarlyTotal, camera.ShadowRescuedTotal)),
                ],
                source.BackgroundSecondsPerMinute));
        }

        AiLoadRecheckModel? recheck = now.Recheck is { Status: var status, Trend: var trend }
            ? new AiLoadRecheckModel(status.Waiting, status.WaitingSeconds, status.Oldest?.ToUnixTimeMilliseconds(), status.Looked, status.Found, status.FootageGone,
                status.TooMany, status.Failed, status.Since?.ToUnixTimeMilliseconds(), trend.Behind, trend.GrewBy, trend.Dropped, AiLoadRecheck.BehindHours)
            : null;
        return new AiLoadModel(nowUnixMs, rows, recheck);
    }
}
