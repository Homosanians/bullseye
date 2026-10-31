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
internal sealed record SimulatedStream(string Camera, StreamRole Role, string Path, string Codec, int Width, int Height, string? CredentialsEnvironment = null, TimeSpan? Silence = null)
{
    public static readonly SimulatedStream Cam1Main = new("cam1", StreamRole.Main, "cam1/main", "h264", 1280, 720);
    public static readonly SimulatedStream Cam1Sub = new("cam1", StreamRole.Sub, "cam1/sub", "h264", 640, 360);
    public static readonly SimulatedStream Cam2Main = new("cam2", StreamRole.Main, "cam2/main", "hevc", 1280, 720);

    /// <summary>
    /// A smart-codec camera: bursts of ten frames with 2 to 3.6 s of nothing between them, and a keyframe
    /// every 5.6 to 6.6 s. It is recorded with the product's default silence timeout of 20 s, as a real
    /// camera like it is: a session that joins just after a keyframe waits up to 6.6 s for the next one, and
    /// frames dropped while waiting for a keyframe do not count as life (see <c>RtspMediaReceiver.DeliverVideo</c>),
    /// so the shorter timeout of the other streams ended such a session, and a loaded machine stretched the pauses past it too.
    /// </summary>
    public static readonly SimulatedStream SmartMain = new("smart", StreamRole.Main, "smart/main", "h264", 1280, 720, Silence: TimeSpan.FromSeconds(20));

    /// <summary>A camera whose main stream stops for about 1.5 s every 20 s while the connection stays up (Task 86). Its sub stream has no stall.</summary>
    public static readonly SimulatedStream StallMain = new("stall", StreamRole.Main, "stall/main", "h264", 1280, 720, Silence: TimeSpan.FromSeconds(20));

    public static readonly SimulatedStream StallSub = new("stall", StreamRole.Sub, "stall/sub", "h264", 640, 360, Silence: TimeSpan.FromSeconds(20));

    /// <summary>smart/main whose timestamps jump forward 8 s every 140 frames, as an encoder that restarts its counter does (Task 73).</summary>
    public static readonly SimulatedStream LeapMain = new("leap", StreamRole.Main, "leap/main", "h264", 1280, 720, Silence: TimeSpan.FromSeconds(20));

    /// <summary>H.264 with a 1 kHz tone in G.726 at 32 kbit/s, 8 kHz, mono (Phase 1e).</summary>
    public static readonly SimulatedStream Audio726Main = new("audio726", StreamRole.Main, "audio726/main", "h264", 640, 360);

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
                [.. camera.Select(stream => new StreamConfiguration(stream.Role, CameraSim.Address(stream.Path), stream.Silence ?? SilenceTimeout))])),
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
    private readonly FileSegmentStore _store;

    private RecordingRun(IReadOnlyList<SimulatedStream> streams, TimeSpan segmentLength, Func<string, string?> environment, bool withIndex)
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
        _store = new FileSegmentStore(Root);
        SegmentIndex? index = withIndex ? OpenIndex() : null;
        Core = new MediaCore(configuration, _store, _loggers, TimeProvider.System, environment, options: new MediaCoreOptions { Index = index });
        Core.Start();
    }

    /// <summary>The volume root the run records under.</summary>
    public string Root { get; }

    public MediaCore Core { get; }

    public DateTimeOffset Now => Core.Clock.Now.ToUtc();

    /// <summary>
    /// The time, on the timeline, of the newest frame that every receiving stream has received: what
    /// the recordings can be expected to reach once the core has stopped. Taken from the frames, not
    /// from the clock, because a simulator on a busy machine runs behind the clock.
    /// </summary>
    public DateTimeOffset ReceivedThrough => Receiving.Min(NewestFrame);

    /// <summary>
    /// A time, on the timeline, by which every receiving stream had begun: the newest frame of the
    /// stream that is furthest on. No stream's first frame is later than that, so the recordings can be
    /// expected to start before it.
    /// </summary>
    public DateTimeOffset ReceivedByAllFrom => Receiving.Max(NewestFrame);

    /// <summary>The streams that have delivered a frame. One whose login failed never does, and is not waited for.</summary>
    private IEnumerable<StreamPipeline> Receiving
    {
        get
        {
            // Counted over every session: right after a reconnect the meter of the new session has no frame yet.
            StreamPipeline[] receiving = [.. Core.Streams.Where(stream => stream.FramesReceived > 0)];
            Assert.NotEmpty(receiving);
            return receiving;
        }
    }

    /// <summary>True once the stream's meter has a frame of the current session, where <see cref="NewestFrame"/> reads it.</summary>
    public static bool HasFrames(StreamPipeline stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return stream.Meter.Read().LastFrame is not null;
    }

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
    /// <param name="withIndex">Keep a segment index, as the product does. The core owns it and closes it at the stop: read it afterwards with <see cref="ReopenIndex"/>.</param>
    public static RecordingRun Start(IReadOnlyList<SimulatedStream> streams, TimeSpan segmentLength, Func<string, string?>? environment = null, bool withIndex = false) =>
        new(streams, segmentLength, environment ?? (static _ => null), withIndex);

    /// <summary>The index as the file holds it, for reading after the core was stopped. The caller disposes it.</summary>
    public SegmentIndex ReopenIndex() => OpenIndex();

    private SegmentIndex OpenIndex() =>
        SegmentIndex.OpenOrRebuild(Path.Combine(Root, SegmentIndex.FileName), _store, TimeProvider.System, out _, fill: false, verify: false);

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
    public Task UntilAsync(Func<RecordingRun, bool> condition, TimeSpan timeout, string what) =>
        UntilAsync(condition, timeout, () => what);

    /// <summary>The same, with what was waited for worked out when the wait fails, so it can say how far things got.</summary>
    private async Task UntilAsync(Func<RecordingRun, bool> condition, TimeSpan timeout, Func<string> what)
    {
        var waited = Stopwatch.StartNew();
        while (!condition(this))
        {
            Assert.True(waited.Elapsed < timeout, $"Timed out after {timeout.TotalSeconds:F0} s waiting for {what()}.\n{Log}");
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
    }

    /// <summary>
    /// Waits until every stream that is receiving has received this many frames more than it has now,
    /// however long the runner takes over it: a second of camera time is 25 frames, and may take more
    /// than a second of the clock.
    /// </summary>
    public Task UntilMoreFramesAsync(int more, string what)
    {
        Dictionary<StreamPipeline, long> had = Receiving.ToDictionary(stream => stream, stream => stream.FramesReceived);
        return UntilAsync(
            _ => had.All(stream => stream.Key.FramesReceived >= stream.Value + more),
            TimeSpan.FromSeconds(Math.Max(60, more / 25.0 * 4)),
            () => $"{more} more frames of every stream ({what}); arrived: " +
                string.Join(", ", had.Select(stream => $"{stream.Key.CameraId}/{stream.Key.StreamName} {stream.Key.FramesReceived - stream.Value} of {more}")));
    }

    /// <summary>
    /// The time of the newest frame a stream has received, as its meter has it: the meter keeps it after the session
    /// ended, until a new session begins. (The GOP cache does not: live view empties it when a session ends, so that no
    /// viewer is given a picture that no longer moves.)
    /// </summary>
    public static DateTimeOffset NewestFrame(StreamPipeline stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        MediaTime? last = stream.Meter.Read().LastFrame;
        Assert.True(last is not null, $"{stream.CameraId}/{stream.StreamName} has no frame in its meter.");
        return last.Value.ToUtc();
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
