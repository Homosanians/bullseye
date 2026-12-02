using System.Globalization;
using System.Text.Json;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Ai.Inference;
using Bullseye.Contracts.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Ai.Host.Bench;

/// <summary>What <c>--bench-analysis</c> was started with.</summary>
/// <param name="Clip">A fragmented MP4 of a camera's main stream.</param>
/// <param name="Models">The folder of the module's models and their <c>models.json</c>, as the AI host's cache of sent models holds them.</param>
/// <param name="Jobs">How many jobs are run, one after another.</param>
/// <param name="Moments">How many moments each job reads, spread over the clip.</param>
/// <param name="Decode">software, vaapi or auto, as <c>analysis.hw_decode</c>.</param>
/// <param name="Devices">The inference devices to try, in order; null for the AI host's own order (<c>BULLSEYE_AI_DEVICES</c> or the default order).</param>
/// <param name="MinHeight"><c>plates.min_height</c> for the jobs; null for the family's own.</param>
/// <param name="Area">The search area in the frame (x1, y1, x2, y2, 0 to 1), as a track's box path gives it; null for the whole frame.</param>
public sealed record AnalysisBenchOptions(
    string Clip,
    string Models,
    int Jobs = 10,
    int Moments = 3,
    string Decode = "software",
    IReadOnlyList<string>? Devices = null,
    int? MinHeight = null,
    IReadOnlyList<float>? Area = null);

/// <summary>What the bench measures with: the family and the reads, decoders and crops of the executor, and the process's readings.</summary>
/// <param name="ProcessCpu">The process's CPU time so far.</param>
/// <param name="Resident">The process's resident memory now.</param>
/// <param name="Gpu">The process's GPU figures (DRM fdinfo); null or unavailable where the kernel gives none.</param>
internal sealed record AnalysisBenchRig(
    ITier2Family Family,
    IRecordedReader Reader,
    StreamFormat Format,
    DateTimeOffset From,
    DateTimeOffset To,
    Func<string, IDecoder> Decoders,
    ICropEncoder Crops,
    Func<TimeSpan> ProcessCpu,
    Func<long> Resident,
    TimeProvider Time,
    GpuFigures? Gpu = null);

/// <summary>One job's figures: the formats of its reads, and apart from them those of its consensus reads (the plates' pooled read).</summary>
internal sealed record BenchJob(string State, string Reason, double WallSeconds, double InModelsSeconds, double CpuSeconds, IReadOnlyList<string> Formats)
{
    public IReadOnlyList<string> ConsensusFormats { get; init; } = [];
}

/// <summary>A run's figures, as printed.</summary>
internal sealed record BenchFigures(
    long ResidentBefore,
    long ResidentLoaded,
    long LoadGrowth,
    long ResidentUnloaded,
    IReadOnlyList<BenchJob> Jobs,
    double? GpuSeconds);

/// <summary>
/// <c>--bench-analysis</c> (in the detector bench's shape, scoped to the tier-2 modules): runs a module's jobs over a clip through the
/// real executor (<see cref="Tier2Executor"/>: the recorded read, the decode of each moment's GOP, the cut-outs, the family, the crops)
/// and prints, per module, its resident memory before the load, loaded and after the unload, the first job's time (it loads the models),
/// and per job the wall time, the process's CPU, the time inside the models, the executor's own share (wall less the models: reading,
/// decoding, cut-outs, crops) and the GPU seconds where the kernel reports them. The figures print as Markdown rows for the gate's
/// results page. It reads the clip and the models and writes nothing: it never touches the data directory (no OpenVINO cache either),
/// and it prints no read: only how many reads fitted each format, never a text.
/// </summary>
public static class AnalysisBench
{
    public const string Usage = """
        usage: Bullseye.Ai.Host --bench-analysis --clip <fragmented mp4> --models <dir> [--jobs 10] [--moments 3]
                                [--decode software|vaapi|auto] [--devices cpu,openvino-cpu,openvino-gpu] [--min-height <px>]
                                [--area x1,y1,x2,y2]
        Runs the licence-plate module's jobs over the clip, one after another, and prints its memory and time figures.
        --models is a folder with the plate models and their models.json (the AI host's cache of the models it was sent).
        Nothing is written; no read is printed.
        """;

    /// <summary>Reads the arguments after <c>--bench-analysis</c>; null, with the problem written, when they cannot be used.</summary>
    public static AnalysisBenchOptions? Parse(IReadOnlyList<string> args, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(error);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Count; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Count || values.ContainsKey(args[i]))
            {
                error.WriteLine($"The argument {args[i]} is not one the bench takes, or has no value, or is given twice.");
                return null;
            }

            values[args[i]] = args[i + 1];
        }

        string[] known = ["--clip", "--models", "--jobs", "--moments", "--decode", "--devices", "--min-height", "--area"];
        if (values.Keys.FirstOrDefault(key => !known.Contains(key)) is { } unknown)
        {
            error.WriteLine($"The argument {unknown} is not one the bench takes.");
            return null;
        }

        if (!values.TryGetValue("--clip", out string? clip) || !File.Exists(clip))
        {
            error.WriteLine("--clip must name a clip file that exists.");
            return null;
        }

        if (!values.TryGetValue("--models", out string? models) || !Directory.Exists(models))
        {
            error.WriteLine("--models must name a folder that exists.");
            return null;
        }

        int jobs = 10, moments = 3;
        int? minHeight = null;
        if ((values.TryGetValue("--jobs", out string? jobsText) && !Count(jobsText, 1, 1000, out jobs))
            || (values.TryGetValue("--moments", out string? momentsText) && !Count(momentsText, 1, 10, out moments)))
        {
            error.WriteLine("--jobs must be 1 to 1000 and --moments 1 to 10.");
            return null;
        }

        if (values.TryGetValue("--min-height", out string? heightText))
        {
            if (!Count(heightText, 1, 1000, out int height))
            {
                error.WriteLine("--min-height must be a whole number of pixels.");
                return null;
            }

            minHeight = height;
        }

        string decode = values.GetValueOrDefault("--decode", "software");
        if (decode is not ("software" or "vaapi" or "auto"))
        {
            error.WriteLine("--decode must be software, vaapi or auto.");
            return null;
        }

        float[]? area = null;
        if (values.TryGetValue("--area", out string? areaText))
        {
            string[] parts = areaText.Split(',');
            area = [.. parts.Select(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : float.NaN)];
            if (area.Length != 4 || area.Any(value => !(value >= 0 && value <= 1)) || area[2] <= area[0] || area[3] <= area[1])
            {
                error.WriteLine("--area must be x1,y1,x2,y2, each 0 to 1, the second corner below and right of the first.");
                return null;
            }
        }

        IReadOnlyList<string>? devices = values.TryGetValue("--devices", out string? devicesText)
            ? [.. devicesText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
            : null;
        return new AnalysisBenchOptions(clip, models, jobs, moments, decode, devices, minHeight, area);
    }

    /// <summary>The mode: the clip and the real plate family, decoders and crops; 0 when every job ran, 1 when one did not, 2 when it cannot start.</summary>
    public static async Task<int> RunAsync(AnalysisBenchOptions options, TextWriter output, TextWriter error, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ClipRecording clip;
        try
        {
            clip = ClipRecording.Read(options.Clip);
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error.WriteLine($"The clip cannot be used: {problem.Message}");
            return 2;
        }

        FfmpegAvailability ffmpeg = FfmpegLibraries.Load();
        if (!ffmpeg.Available || Tier2.FfmpegCropEncoder.Create() is not { } crops)
        {
            error.WriteLine($"Decoding is unavailable: {ffmpeg.Problem ?? "no JPEG encoder"}");
            return 2;
        }

        // No cache directory: the OpenVINO cache lives in the data directory, which the bench never touches (a first load compiles).
        var devices = new DetectorOptions
        {
            DeviceOrder = options.Devices ?? DetectorOptions.FromEnvironment(".", Environment.GetEnvironmentVariable).DeviceOrder,
            OpenVinoLibrary = Environment.GetEnvironmentVariable("BULLSEYE_OPENVINO_EP_LIBRARY") is { Length: > 0 } library ? library : null,
        };
        string models = options.Models;
        var family = new Bullseye.Ai.Domain.Plates.PlateTier2Family(token => Bullseye.Ai.Inference.Plates.PlateModelFiles.Load(models, devices, token));
        var rig = new AnalysisBenchRig(
            family,
            clip,
            clip.Format,
            ClipRecording.Origin,
            clip.End,
            hardware => new FfmpegDecoder(hardware switch { "vaapi" => HardwareDecode.Vaapi, "auto" => HardwareDecode.Auto, _ => HardwareDecode.Software }),
            crops,
            static () => Environment.CpuUsage.TotalTime,
            static () => Environment.WorkingSet,
            TimeProvider.System,
            GpuFigures.ForThisProcess(TimeProvider.System));
        output.WriteLine($"clip: {clip.Format.Codec} {clip.Format.Width}x{clip.Format.Height}, {clip.Units.Count} units over {(clip.End - ClipRecording.Origin).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s; " +
            $"{options.Jobs} jobs of {options.Moments} moments, decode {options.Decode}, devices {string.Join(',', devices.DeviceOrder)}");
        BenchFigures figures = await MeasureAsync(rig, options, cancellation).ConfigureAwait(false);
        Print(figures, family.ModuleId, output);
        return figures.Jobs.All(job => job.State == Tier2States.Done) ? 0 : 1;
    }

    /// <summary>Runs the jobs one after another and takes the readings around them; the models are loaded by the first and unloaded at the end.</summary>
    internal static async Task<BenchFigures> MeasureAsync(AnalysisBenchRig rig, AnalysisBenchOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentNullException.ThrowIfNull(options);
        var configuration = new AnalysisConfiguration
        {
            HwDecode = options.Decode,
            Cameras = { new CameraAnalysis { CameraId = BenchCamera, Modules = { rig.Family.ModuleId } } },
        };
        var limits = new Tier2Limits();
        Settle();
        long before = rig.Resident();
        long loaded;
        long growth;
        var jobs = new List<BenchJob>(options.Jobs);
        _ = rig.Gpu?.Read(); // the first read only sets the mark the busy fraction is measured from
        long started = rig.Time.GetTimestamp();
        var pool = new Tier2ModelPool([rig.Family], limits, rig.Time, NullLogger.Instance, residentBytes: rig.Resident);
        try
        {
            var executor = new Tier2Executor(pool, rig.Reader, rig.Decoders, rig.Crops, () => configuration, limits, rig.Time, NullLogger.Instance);
            for (int n = 0; n < options.Jobs; n++)
            {
                TimeSpan cpu = rig.ProcessCpu();
                Tier2Reply reply = await executor.RunAsync(Job(rig, options, n), cancellation).ConfigureAwait(false);
                jobs.Add(new BenchJob(
                    reply.State,
                    reply.Reason,
                    reply.WallSeconds,
                    reply.AcceleratorSeconds,
                    (rig.ProcessCpu() - cpu).TotalSeconds,
                    [.. reply.Enrichments.Where(enrichment => !Pooled(enrichment.ValueJson)).Select(enrichment => FormatOf(enrichment.ValueJson))])
                {
                    ConsensusFormats = [.. reply.Enrichments.Where(enrichment => Pooled(enrichment.ValueJson)).Select(enrichment => FormatOf(enrichment.ValueJson))],
                });
            }

            loaded = rig.Resident();
            IReadOnlyList<ModuleStatus> status = pool.Status();
            growth = status.Count > 0 ? status[0].ResidentBytes : 0;
        }
        finally
        {
            pool.Dispose();
        }

        double? gpuSeconds = null;
        if (rig.Gpu?.Read() is { Busy: >= 0 } gpuEnd)
        {
            gpuSeconds = gpuEnd.Busy * rig.Time.GetElapsedTime(started).TotalSeconds;
        }

        Settle();
        return new BenchFigures(before, loaded, growth, rig.Resident(), jobs, gpuSeconds);
    }

    /// <summary>The camera id the bench's jobs name.</summary>
    internal const string BenchCamera = "bench";

    /// <summary>
    /// Job <paramref name="n"/>: the whole clip as its window and its moments spread evenly inside it, each job's a little later than the
    /// one before, so no two jobs read the very same frames.
    /// </summary>
    internal static Tier2Job Job(AnalysisBenchRig rig, AnalysisBenchOptions options, int n)
    {
        long from = rig.From.ToUnixTimeMilliseconds();
        long to = rig.To.ToUnixTimeMilliseconds() + 1;
        long span = to - from;
        var job = new Tier2Job
        {
            JobId = $"bench-{n + 1}",
            Module = rig.Family.ModuleId,
            CameraId = BenchCamera,
            ObjectId = $"bench-object-{n + 1}",
            Klass = "detection",
            FromUnixMs = from,
            ToUnixMs = to,
            SubWidth = rig.Format.Width,
            SubHeight = rig.Format.Height,
            PathStartUnixMs = from,
        };
        for (int k = 0; k < options.Moments; k++)
        {
            double share = (k + 1.0) / (options.Moments + 1.0);
            double shift = (n % 5) / (5.0 * (options.Moments + 1.0));
            job.MomentsUnixMs.Add(from + (long)(span * Math.Min(0.999, share + shift)));
        }

        if (options.Area is [float x1, float y1, float x2, float y2])
        {
            job.BoxPath = Google.Protobuf.ByteString.CopyFrom(Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, new Bullseye.Ai.Domain.Detection.Box(x1, y1, x2, y2))]));
        }

        if (options.MinHeight is { } height)
        {
            job.Settings[Bullseye.Ai.Domain.Plates.PlateModule.MinHeightSetting] = height.ToString(CultureInfo.InvariantCulture);
        }

        return job;
    }

    /// <summary>The figures as Markdown rows for the gate's results page; no read's text.</summary>
    internal static void Print(BenchFigures figures, string module, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(output);
        IReadOnlyList<BenchJob> jobs = figures.Jobs;
        IReadOnlyList<BenchJob> later = jobs.Count > 1 ? [.. jobs.Skip(1)] : jobs;
        output.WriteLine();
        output.WriteLine($"| {module}: figure | value |");
        output.WriteLine("| --- | --- |");
        output.WriteLine($"| resident memory before the load (the clip already read into it) | {MiB(figures.ResidentBefore)} |");
        output.WriteLine($"| resident memory loaded (after the jobs) | {MiB(figures.ResidentLoaded)} ({Signed(figures.ResidentLoaded - figures.ResidentBefore)}) |");
        output.WriteLine($"| the pool's own reading of the load | {MiB(figures.LoadGrowth)} |");
        output.WriteLine($"| resident memory after the unload | {MiB(figures.ResidentUnloaded)} ({Signed(figures.ResidentUnloaded - figures.ResidentBefore)}) |");
        if (jobs.Count > 0)
        {
            output.WriteLine($"| first job, the models' load included: wall | {Seconds(jobs[0].WallSeconds)} |");
        }

        output.WriteLine($"| job wall (the AI host's part of capture to read), p50 / p95 / max | {Spread(later.Select(job => job.WallSeconds))} |");
        output.WriteLine($"| process CPU per job, p50 / p95 / max | {Spread(later.Select(job => job.CpuSeconds))} |");
        output.WriteLine($"| inside the models per job, p50 / p95 / max | {Spread(later.Select(job => job.InModelsSeconds))} |");
        output.WriteLine($"| the executor's own share per job (wall less the models: read, decode, cut-outs, crops), p50 / p95 / max | {Spread(later.Select(job => job.WallSeconds - job.InModelsSeconds))} |");
        output.WriteLine($"| GPU seconds per job (DRM fdinfo) | {(figures.GpuSeconds is { } gpu && jobs.Count > 0 ? Seconds(gpu / jobs.Count) : "not reported")} |");
        output.WriteLine($"| jobs: done / no footage / failed / refused | {Count(jobs, Tier2States.Done)} / {Count(jobs, Tier2States.NoFootage)} / {Count(jobs, Tier2States.Failed)} / {Count(jobs, Tier2States.Refused)} |");
        string reasons = string.Join(", ", jobs.Where(job => job.Reason.Length > 0).GroupBy(job => job.Reason, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key} {group.Count()}"));
        if (reasons.Length > 0)
        {
            output.WriteLine($"| reasons | {reasons} |");
        }

        string formats = Counted(jobs.SelectMany(job => job.Formats));
        output.WriteLine($"| reads by format (no text) | {(formats.Length > 0 ? formats : "none")} |");
        string pooled = Counted(jobs.SelectMany(job => job.ConsensusFormats));
        if (pooled.Length > 0)
        {
            output.WriteLine($"| consensus reads by format (no text) | {pooled} |");
        }
    }

    private static string Counted(IEnumerable<string> formats) =>
        string.Join(", ", formats.GroupBy(format => format, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key} {group.Count()}"));

    /// <summary>Whether a read is a consensus read (its value has <see cref="Domain.Plates.PlateModule.ConsensusKey"/>).</summary>
    private static bool Pooled(string valueJson)
    {
        try
        {
            using var document = JsonDocument.Parse(valueJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(Domain.Plates.PlateModule.ConsensusKey, out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A read's format id from its value, never its text: <c>unknown</c> when it names none.</summary>
    private static string FormatOf(string valueJson)
    {
        try
        {
            using var document = JsonDocument.Parse(valueJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("format", out JsonElement format) && format.ValueKind == JsonValueKind.String
                ? format.GetString()!
                : "unknown";
        }
        catch (JsonException)
        {
            return "unknown";
        }
    }

    private static bool Count(string text, int least, int most, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= least && value <= most;

    private static int Count(IEnumerable<BenchJob> jobs, string state) => jobs.Count(job => job.State == state);

    /// <summary>Two full collections, so the resident readings do not count garbage still waiting.</summary>
    private static void Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static string Spread(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted.Length == 0
            ? "none"
            : $"{Seconds(Percentile(sorted, 0.5))} / {Seconds(Percentile(sorted, 0.95))} / {Seconds(sorted[^1])}";
    }

    /// <summary>The nearest-rank percentile of sorted values.</summary>
    private static double Percentile(double[] sorted, double share) => sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Length) - 1, 0, sorted.Length - 1)];

    private static string Seconds(double seconds) => seconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";

    private static string MiB(long bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";

    private static string Signed(long bytes) => (bytes >= 0 ? "+" : "-") + MiB(Math.Abs(bytes));
}
