using System.ComponentModel;
using System.Diagnostics;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Component;

/// <summary>A stream of the simulator to record: which camera and role it is recorded as, and its path on the simulator.</summary>
internal sealed record SimulatedStream(string Camera, StreamRole Role, string Path, string Codec, int Width, int Height, string? CredentialsEnvironment = null)
{
    public static readonly SimulatedStream Cam1Main = new("cam1", StreamRole.Main, "cam1/main", "h264", 1280, 720);
    public static readonly SimulatedStream Cam1Sub = new("cam1", StreamRole.Sub, "cam1/sub", "h264", 640, 360);
    public static readonly SimulatedStream Cam2Main = new("cam2", StreamRole.Main, "cam2/main", "hevc", 1280, 720);

    public static IReadOnlyList<SimulatedStream> Three { get; } = [Cam1Main, Cam1Sub, Cam2Main];

    /// <summary>
    /// Shorter than the default of 20 s, which is sized for real cameras with long GOPs: the simulator
    /// sends a keyframe every second, and the tests that pause it would otherwise have to pause for longer.
    /// </summary>
    public static TimeSpan SilenceTimeout { get; } = TimeSpan.FromSeconds(5);

    public string RoleName => Role == StreamRole.Main ? "main" : "sub";

    public string Name => $"{Camera}/{RoleName}";

    public static List<CameraConfiguration> Cameras(IEnumerable<SimulatedStream> streams) =>
    [
        .. streams
            .GroupBy(stream => stream.Camera, StringComparer.Ordinal)
            .Select(camera => new CameraConfiguration(
                camera.Key,
                camera.First().CredentialsEnvironment,
                [.. camera.Select(stream => new StreamConfiguration(stream.Role, CameraSim.Address(stream.Path), SilenceTimeout))])),
    ];
}

/// <summary>
/// The media core running in this process against the simulator, recording into a temporary
/// directory of its own: the same wiring the host process uses, without the process.
/// </summary>
internal sealed class RecordingRun : IAsyncDisposable
{
    private readonly StringWriter _log = new();
    private readonly TextWriter _logWriter;
    private readonly ILoggerFactory _loggers;

    private RecordingRun(IReadOnlyList<SimulatedStream> streams, TimeSpan segmentLength, Func<string, string?> environment)
    {
        Root = Path.Combine(Path.GetTempPath(), "bullseye-component", Guid.NewGuid().ToString("N"));
        _logWriter = TextWriter.Synchronized(_log);
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Information)), _logWriter, TimeProvider.System);
        _loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        var configuration = new HostConfiguration(
            Root,
            segmentLength,
            HostConfiguration.DefaultGopCacheBytes,
            new LogRuleSet(LogLevel.Information),
            SimulatedStream.Cameras(streams));
        Core = new MediaCore(configuration, new FileSegmentStore(Root), _loggers, TimeProvider.System, environment);
        Core.Start();
    }

    /// <summary>The volume root the run records under.</summary>
    public string Root { get; }

    public MediaCore Core { get; }

    public DateTimeOffset Now => Core.Clock.Now.ToUtc();

    /// <summary>Everything logged so far.</summary>
    public string Log
    {
        get
        {
            lock (_logWriter)
            {
                return _log.ToString();
            }
        }
    }

    /// <param name="streams">What to record.</param>
    /// <param name="segmentLength">The segment length.</param>
    /// <param name="environment">Stands in for the process environment, where camera logins are read from.</param>
    public static RecordingRun Start(IReadOnlyList<SimulatedStream> streams, TimeSpan segmentLength, Func<string, string?>? environment = null) =>
        new(streams, segmentLength, environment ?? (static _ => null));

    /// <summary>What the gap checker prints for a report, for a failure message.</summary>
    public static string Describe(GapReport report) => string.Join(
        '\n',
        [
            $"{report.Segments} segments",
            .. report.Coverage.Select(stream => $"COVERS {stream.CameraId}/{stream.Stream} {stream.From:O} -> {stream.To:O}"),
            .. report.Gaps.Select(gap => $"GAP {gap.CameraId}/{gap.Stream} {gap.From:O} -> {gap.To:O} ({gap.Length.TotalSeconds:F3} s)"),
            .. report.Overlaps.Select(overlap => $"OVERLAP {overlap.CameraId}/{overlap.Stream} {overlap.From:O} -> {overlap.To:O}"),
            .. report.TruncatedFiles.Select(file => $"TRUNCATED {file}"),
            .. report.UnreadableFiles.Select(file => $"UNREADABLE {file}"),
        ]);

    /// <summary>The segment files of one stream under a root, oldest first.</summary>
    public static List<string> SegmentFiles(string root, SimulatedStream stream)
    {
        string directory = Path.Combine(root, stream.Camera, stream.RoleName);
        return Directory.Exists(directory)
            ? [.. Directory.EnumerateFiles(directory, "*.mp4", SearchOption.AllDirectories).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>
    /// What ffprobe finds in a file: "codec,width,height,packets" of its first video stream.
    /// Null when ffprobe is not installed; with <c>BULLSEYE_CAMERASIM_REQUIRED=1</c> that fails instead.
    /// </summary>
    public static async Task<string?> ProbeAsync(string file)
    {
        var start = new ProcessStartInfo("ffprobe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in (string[])["-v", "error", "-select_streams", "v:0", "-count_packets", "-show_entries", "stream=codec_name,width,height,nb_read_packets", "-of", "csv=p=0", file])
        {
            start.ArgumentList.Add(argument);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("ffprobe did not start.");
        }
        catch (Win32Exception) when (!CameraSim.Required)
        {
            return null;
        }

        using (process)
        {
            Task<string> errors = process.StandardError.ReadToEndAsync();
            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(process.ExitCode == 0, $"ffprobe failed on {file}: {await errors}");
            Assert.Equal(string.Empty, (await errors).Trim());
            return output.Trim();
        }
    }

    /// <summary>Waits until the condition holds, and fails with the log when it does not in time.</summary>
    public async Task UntilAsync(Func<RecordingRun, bool> condition, TimeSpan timeout, string what)
    {
        var waited = Stopwatch.StartNew();
        while (!condition(this))
        {
            Assert.True(waited.Elapsed < timeout, $"Timed out after {timeout.TotalSeconds:F0} s waiting for {what}.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Core.DisposeAsync();
        _loggers.Dispose();
        await _logWriter.DisposeAsync();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left for whoever empties the temporary directory.
        }
    }
}
