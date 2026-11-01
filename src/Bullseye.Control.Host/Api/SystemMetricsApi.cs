using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Diagnostics;
using AiWire = Bullseye.Contracts.Ai;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>A verdict on the System page: <paramref name="State"/> is <c>ok</c>, <c>warning</c> or <c>problem</c>; the cameras it concerns.</summary>
public sealed record VerdictModel(string State, string Sentence, string? Evidence, IReadOnlyList<string> CameraIds);

/// <summary>
/// One figure over time: the point at index <c>i</c> is at <paramref name="StartUnixMs"/> + <c>i</c> × <paramref name="StepMs"/>;
/// a null value is a point not read.
/// </summary>
public sealed record SeriesModel(string Key, long StartUnixMs, int StepMs, IReadOnlyList<double?> Values);

/// <summary>One recorded stream of a camera now; <paramref name="Role"/> is <c>main</c> or <c>sub</c>. Null: not measured yet.</summary>
public sealed record StreamFiguresModel(string Role, double? InBitsPerSecond, double? ReceivedFps, double? WrittenFps, double? LostPercent);

/// <summary>
/// One camera now. Recording: its streams summed; <paramref name="LostPercent"/> counts only frames recording dropped (0–100), and
/// <paramref name="LostCause"/> is <c>disk too slow</c>, <c>write queue too small</c> or <c>writer stopped</c>. Detection: as the AI
/// host reports it; <paramref name="SkippedPercent"/> is the share of the last hour's asked-for frames it skipped (0–100). Null: not
/// measured yet.
/// </summary>
public sealed record CameraFiguresModel(
    string Id,
    string Name,
    double? InBitsPerSecond,
    double? ReceivedFps,
    double? WrittenFps,
    double? LostPercent,
    string? LostCause,
    double? DecodedFps,
    double? AnalysedFps,
    double? DetectMs,
    double? DecodeMs,
    string? DecodePath,
    double? SkippedPercent,
    bool Detecting,
    IReadOnlyList<StreamFiguresModel> Streams);

/// <summary>A codec in the Codecs table: <paramref name="Codec"/> is <c>h264</c>, <c>h265</c> or <c>av1</c>; <paramref name="BoxDecodes"/> is <c>hardware</c>, <c>software</c> or null (not measured yet).</summary>
public sealed record CodecModel(string Codec, bool Records, string? BoxDecodes);

/// <summary>
/// The box. <paramref name="CpuLimit"/> is the CPUs its container may use (null: no limit); <paramref name="DiskBytes"/> the size of the
/// recordings drive; <paramref name="DaysKept"/> how far back the oldest footage goes; <paramref name="GpuBusy"/> a share (0–1). Null:
/// not measured yet.
/// </summary>
public sealed record HardwareModel(
    string? Processor,
    int? Cores,
    double? CpuLimit,
    long? MemoryBytes,
    long? SwapBytes,
    long? DiskBytes,
    double? DaysKept,
    long? LinkBitsPerSecond,
    long? UpSinceUnixMs,
    string? DetectionDevice,
    bool? GpuForDetectionUnused,
    string? GpuName,
    double? GpuBusy,
    long? GpuMemoryBytes,
    IReadOnlyList<CodecModel> Codecs);

/// <summary>Everything the System page shows: the two verdicts, the hardware, each camera now, and the history of the range.</summary>
public sealed record SystemMetricsModel(
    long NowUnixMs,
    VerdictModel Recording,
    VerdictModel Detection,
    HardwareModel Hardware,
    IReadOnlyList<CameraFiguresModel> Cameras,
    IReadOnlyList<SeriesModel> Series);

/// <summary>
/// <c>GET system/metrics?range=1h|6h|24h|7d[&amp;since=…]</c>: the System page in one answer, for admins only. The range picks the
/// tier (1 h the 5-second points, 6 h and 24 h the minutes, 7 d the five minutes); with <c>since</c> only points after it come back, so
/// the page polls cheaply. Series of removed cameras are left out.
/// </summary>
public static class SystemMetricsApi
{
    private const string CameraPrefix = "cam.";
    private const int FineStepMs = 5_000;
    private const long WindowMs = 10 * 60_000;
    private const long HourMs = 60 * 60_000;
    private const long DayMs = 24 * HourMs;

    /// <summary>A stream whose newest frame is older than this keeps its last figures: they are not served as now.</summary>
    private const long StaleStreamMs = 15_000;

    private static readonly IReadOnlyList<CodecModel> Codecs =
    [
        new("h264", Records: true, BoxDecodes: null),
        new("h265", Records: true, BoxDecodes: null),
        new("av1", Records: false, BoxDecodes: null),
    ];

    private enum DropCause
    {
        SlowDisk,
        TooLarge,
        WriterStopped,
    }

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("system/metrics", (string? range, string? since, MetricHistory history, SystemFacts facts, CameraStore cameras, SettingsStore settings, ControlOptions options, TimeProvider time) =>
        {
            var errors = new List<FieldError>();
            Range? chosen = Parse(range);
            if (chosen is null)
            {
                errors.Add(new FieldError("range", "Must be 1h, 6h, 24h or 7d."));
            }

            long? after = null;
            if (since is not null)
            {
                if (long.TryParse(since, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
                {
                    after = value;
                }
                else
                {
                    errors.Add(new FieldError("since", "Must be a time in unix milliseconds."));
                }
            }

            if (errors.Count > 0)
            {
                return Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "The request cannot be used as it is", errors: errors);
            }

            SystemFactsReading reading = facts.Latest;
            StoredSettings stored = settings.Snapshot();
            return Results.Ok(Build(
                chosen!,
                after,
                time.GetUtcNow().ToUnixTimeMilliseconds(),
                history,
                reading,
                cameras.List(),
                camera => stored.Resolve(camera).Settings.DetectionEnabled,
                DiskBytes(options.RecordingsDirectory) ?? reading.Media?.Storage?.FilesystemBytes,
                ReadCpu()));
        })
        .WithName("GetSystemMetrics").WithTags("System")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces<SystemMetricsModel>()
        .ProducesProblem(StatusCodes.Status400BadRequest);
    }

    /// <summary>A range of the page: how far back it reaches, the tier that serves it and that tier's step.</summary>
    internal sealed record Range(long Ms, Tier Tier, int StepMs);

    internal static Range? Parse(string? range) => range switch
    {
        null or "1h" => new Range(HourMs, Tier.Fine, FineStepMs),
        "6h" => new Range(6 * HourMs, Tier.Minute, 60_000),
        "24h" => new Range(DayMs, Tier.Minute, 60_000),
        "7d" => new Range(7 * DayMs, Tier.FiveMinutes, 300_000),
        _ => null,
    };

    internal static SystemMetricsModel Build(
        Range range,
        long? since,
        long nowUnixMs,
        MetricHistory history,
        SystemFactsReading reading,
        IReadOnlyList<CameraRecord> cameras,
        Func<string, bool> detectionEnabled,
        long? diskBytes,
        (int? Cores, double? Limit) cpu)
    {
        var ids = new HashSet<string>(cameras.Select(camera => camera.Id), StringComparer.Ordinal);
        var figures = new List<CameraFiguresModel>(cameras.Count);
        var windows = new List<CameraWindow>(cameras.Count);
        foreach (CameraRecord camera in cameras)
        {
            (CameraFiguresModel figure, CameraWindow window) = Camera(camera, nowUnixMs, history, reading, detectionEnabled);
            figures.Add(figure);
            windows.Add(window);
        }

        BoxWindow box = Box(nowUnixMs, history, reading);
        return new SystemMetricsModel(
            nowUnixMs,
            Model(Verdicts.Recording(box, windows)),
            Model(Verdicts.Detection(box, windows)),
            Hardware(reading, nowUnixMs, diskBytes, cpu),
            figures,
            Series(history, range, Math.Max(since ?? long.MinValue, nowUnixMs - range.Ms), ids));
    }

    /// <summary>
    /// Every kept series of the range, by key, each snapped to its tier's grid: a point goes to the slot its time falls in (a later
    /// point wins a slot), a slot without one is null. A slot is served when its time is after <paramref name="fromUnixMs"/>.
    /// </summary>
    private static List<SeriesModel> Series(MetricHistory history, Range range, long fromUnixMs, HashSet<string> cameras)
    {
        var series = new List<SeriesModel>();
        foreach (string key in history.Keys.Order(StringComparer.Ordinal))
        {
            if (CameraOf(key) is { } camera && !cameras.Contains(camera))
            {
                continue;
            }

            long? start = null;
            var values = new List<double?>();
            foreach (MetricPoint point in history.Read(key, range.Tier, fromUnixMs - range.StepMs))
            {
                long slot = Slot(point.UnixMs, range.StepMs);
                if (slot <= fromUnixMs)
                {
                    continue;
                }

                start ??= slot;
                int index = (int)((slot - start.Value) / range.StepMs);
                while (values.Count <= index)
                {
                    values.Add(null);
                }

                values[index] = point.Value;
            }

            if (start is long first)
            {
                series.Add(new SeriesModel(key, first, range.StepMs, values));
            }
        }

        return series;
    }

    private static long Slot(long unixMs, long stepMs) => unixMs - (((unixMs % stepMs) + stepMs) % stepMs);

    private static (CameraFiguresModel Figures, CameraWindow Window) Camera(
        CameraRecord camera, long nowUnixMs, MetricHistory history, SystemFactsReading reading, Func<string, bool> detectionEnabled)
    {
        string id = camera.Id;
        Wire.StreamStatus[] streams = reading.Media is { } media
            ? [.. media.Streams.Where(stream => stream.CameraId == id).OrderBy(stream => stream.Role)]
            : [];
        DropCause cause = LargestCause(streams);

        // Now: the figures of the last sample, rates the sampler worked out from the media core's running totals.
        double? received = Latest(history, SeriesKey.Camera(id, "received"), reading);
        double? droppedAMinute = Latest(history, SeriesKey.Camera(id, "dropped"), reading);
        double? lost = LostPercent(received, droppedAMinute);

        AiWire.CameraAnalysisStatus? seen = reading.Ai?.Cameras.FirstOrDefault(status => status.CameraId == id);
        bool asked = seen is { RateInForce: > 0 };
        double? skipped = asked ? seen!.ShedFramesHour / (seen.RateInForce * 3600.0) * 100 : null;
        double? inference = seen is { InferenceMs: > 0 } ? seen.InferenceMs : null;

        // With the AI host away nothing is reported: the cameras asked to detect still count, so the verdict says it is not running.
        bool detecting = reading.Ai is null ? detectionEnabled(id) : asked;

        var figures = new CameraFiguresModel(
            id,
            camera.Name,
            Latest(history, SeriesKey.Camera(id, "in"), reading),
            received,
            Latest(history, SeriesKey.Camera(id, "written"), reading),
            lost,
            lost > 0 ? CauseWords(cause) : null,
            seen?.DecodedFps,
            asked ? Math.Min(seen!.DecodedFps, seen.RateInForce) : null,
            inference,
            seen is { DecodeMsPerFrame: > 0 } ? seen.DecodeMsPerFrame : null,
            DecodePath: null,
            skipped,
            detecting,
            [.. streams.Select(stream => Stream(stream, reading.UnixMs))]);

        // The last 10 minutes: frames dropped (the 5-second points are frames a minute), and the receive rate against the hour's usual.
        double? dropped = Sum(history.Read(SeriesKey.Camera(id, "dropped"), Tier.Fine, nowUnixMs - WindowMs), FineStepMs / 60_000.0);
        var window = new CameraWindow(
            CameraId: id,
            Name: camera.Name,
            DroppedSlowDisk: cause == DropCause.SlowDisk ? dropped : 0,
            DroppedTooLarge: cause == DropCause.TooLarge ? dropped : 0,
            DroppedWriterStopped: cause == DropCause.WriterStopped ? dropped : 0,
            ReceivedFps: Mean(history.Read(SeriesKey.Camera(id, "received"), Tier.Fine, nowUnixMs - WindowMs)),
            UsualReceivedFps: Median(history.Read(SeriesKey.Camera(id, "received"), Tier.Minute, nowUnixMs - HourMs)),
            ReconnectsAdded: 0,
            Detecting: detecting,
            SkippedPercent: skipped,
            InferenceMs: inference);
        return (figures, window);
    }

    private static StreamFiguresModel Stream(Wire.StreamStatus stream, long sampleUnixMs)
    {
        bool fresh = stream.HasLastFrameUnixMs && sampleUnixMs - stream.LastFrameUnixMs <= StaleStreamMs;
        return new StreamFiguresModel(
            stream.Role == Wire.StreamRole.Sub ? "sub" : "main",
            fresh && stream.HasBitsPerSecond ? stream.BitsPerSecond : null,
            fresh && stream.HasFramesPerSecond ? stream.FramesPerSecond : null,
            WrittenFps: null,
            LostPercent: null);
    }

    private static BoxWindow Box(long nowUnixMs, MetricHistory history, SystemFactsReading reading)
    {
        long from = nowUnixMs - WindowMs;
        Wire.StatusReply? media = reading.Media;
        AiWire.AiStatusReply? ai = reading.Ai;
        return new BoxWindow(
            WriteQueueShare: media is { WriteQueueBudgetBytes: > 0 } ? (double)media.WriteQueueUsedBytes / media.WriteQueueBudgetBytes : null,
            PressureCpu: Mean(history.Read(SeriesKey.PressureCpu, Tier.Fine, from)),
            PressureIo: Mean(history.Read(SeriesKey.PressureIo, Tier.Fine, from)),
            PressureMemory: Mean(history.Read(SeriesKey.PressureMemory, Tier.Fine, from)),
            GpuBusy: GpuBusy(ai),
            DetectionDevice: ai is { Device.Length: > 0 } ? ai.Device : null,
            MediaReachable: media is not null,
            AiReachable: ai is not null);
    }

    private static HardwareModel Hardware(SystemFactsReading reading, long nowUnixMs, long? diskBytes, (int? Cores, double? Limit) cpu)
    {
        AiWire.AiStatusReply? ai = reading.Ai;
        Wire.StatusReply? media = reading.Media;
        string? device = ai is { Device.Length: > 0 } ? ai.Device : null;

        // The oldest footage is known per stream under the space strategy only.
        long? oldest = media?.Storage?.Estimates.Where(estimate => estimate.HasOldestUnixMs).Select(estimate => (long?)estimate.OldestUnixMs).Min();
        return new HardwareModel(
            reading.Processor,
            cpu.Cores,
            cpu.Limit,
            reading.Host?.Memory.TotalBytes,
            reading.Host?.Memory.SwapTotalBytes,
            diskBytes,
            oldest is long first ? Math.Max(0, nowUnixMs - first) / (double)DayMs : null,
            reading.LinkBitsPerSecond,
            media is { StartedUnixMs: > 0 } ? media.StartedUnixMs : null,
            device,

            // Whether a GPU sits unused needs the GPU's name, which the AI host does not report yet; on the GPU it is in use.
            string.Equals(device, "openvino-gpu", StringComparison.Ordinal) ? false : null,
            GpuName: null,
            GpuBusy(ai),
            ai is { GpuMemoryBytes: > 0 } ? ai.GpuMemoryBytes : null,
            Codecs);
    }

    /// <summary>The AI host reports −1 when it cannot read the GPU and 0 before it has: both are not measured yet.</summary>
    private static double? GpuBusy(AiWire.AiStatusReply? ai) => ai is { GpuBusy: > 0 } ? ai.GpuBusy : null;

    /// <summary>Frames dropped as a share of frames that arrived (received a second, dropped a minute).</summary>
    private static double? LostPercent(double? receivedFps, double? droppedAMinute)
    {
        if (receivedFps is not double received || droppedAMinute is not double dropped)
        {
            return null;
        }

        double droppedFps = Math.Max(0, dropped) / 60;
        double arrived = Math.Max(0, received) + droppedFps;
        return arrived > 0 ? droppedFps / arrived * 100 : 0;
    }

    /// <summary>
    /// The cause with the most frames dropped since the media core started, over the camera's streams. The history keeps one drop
    /// figure per camera, so its drops are put to this cause; with no count by cause, to the first, so drops are never left out.
    /// </summary>
    private static DropCause LargestCause(Wire.StreamStatus[] streams)
    {
        (DropCause Cause, long Frames)[] totals =
        [
            (DropCause.SlowDisk, streams.Sum(stream => stream.FramesDroppedSlowDisk)),
            (DropCause.TooLarge, streams.Sum(stream => stream.FramesDroppedTooLarge)),
            (DropCause.WriterStopped, streams.Sum(stream => stream.FramesDroppedWriterStopped)),
        ];
        return totals.MaxBy(total => total.Frames).Cause;
    }

    private static string CauseWords(DropCause cause) => cause switch
    {
        DropCause.SlowDisk => "disk too slow",
        DropCause.TooLarge => "write queue too small",
        _ => "writer stopped",
    };

    private static VerdictModel Model(Verdict verdict) => new(
        verdict.State switch
        {
            VerdictState.Ok => "ok",
            VerdictState.Warning => "warning",
            _ => "problem",
        },
        verdict.Sentence,
        verdict.Evidence,
        verdict.CameraIds);

    /// <summary>The point of the last sample, or null when the series has none (not sampled yet, or not read then).</summary>
    private static double? Latest(MetricHistory history, string key, SystemFactsReading reading) =>
        reading.UnixMs > 0 && history.Read(key, Tier.Fine, reading.UnixMs - 1) is [.., var last] ? last.Value : null;

    private static double? Sum(IReadOnlyList<MetricPoint> points, double scale)
    {
        double[] values = Measured(points);
        return values.Length == 0 ? null : values.Sum() * scale;
    }

    private static double? Mean(IReadOnlyList<MetricPoint> points)
    {
        double[] values = Measured(points);
        return values.Length == 0 ? null : values.Average();
    }

    private static double? Median(IReadOnlyList<MetricPoint> points)
    {
        double[] values = Measured(points);
        if (values.Length == 0)
        {
            return null;
        }

        Array.Sort(values);
        int middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static double[] Measured(IReadOnlyList<MetricPoint> points) =>
        [.. points.Where(point => point.Value is double value && double.IsFinite(value)).Select(point => point.Value!.Value)];

    private static string? CameraOf(string key)
    {
        int figure = key.LastIndexOf('.');
        return key.StartsWith(CameraPrefix, StringComparison.Ordinal) && figure > CameraPrefix.Length ? key[CameraPrefix.Length..figure] : null;
    }

    /// <summary>The size of the drive the recordings are on; null where it cannot be read (no such folder on a dev box).</summary>
    private static long? DiskBytes(string path)
    {
        try
        {
            return Directory.Exists(path) ? new DriveInfo(path).TotalSize : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The CPUs of the container's cpuset (else the processors) and its quota from cgroup v2 <c>cpu.max</c> (null: no limit).</summary>
    private static (int? Cores, double? Limit) ReadCpu() => (
        CpuMeter.CountCpuset(HostFiles.Read("/sys/fs/cgroup/cpuset.cpus.effective")) ?? Environment.ProcessorCount,
        CpuMeter.ParseCpuMax(HostFiles.Read("/sys/fs/cgroup/cpu.max")));
}
