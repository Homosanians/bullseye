using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The space strategy against the simulator: one camera, both streams, a space limit far below what they write,
/// and the retention executor running beside the recorder. Judged the way the 24-hour gate is judged: by the gap checker over
/// what is left on disk, and by the streams' sizes against the budgets the executor reports.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class SpaceRetentionTests(ITestOutputHelper results)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    /// <summary>How long the camera is recorded: long enough for both streams to fill their budgets and rotate.</summary>
    private static readonly TimeSpan Recording = TimeSpan.FromSeconds(60);

    [SimulatorFact]
    public async Task With_a_small_space_limit_main_rotates_within_its_budget_the_protected_sub_stream_stays_whole_and_a_gap_is_only_where_the_camera_reconnected()
    {
        string root = Path.Combine(Path.GetTempPath(), "bullseye-component", Guid.NewGuid().ToString("N"));
        var log = new StringWriter();
        TextWriter writer = TextWriter.Synchronized(log);
        using var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Information)), writer, TimeProvider.System);
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(provider));
        var store = new FileSegmentStore(root);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(Path.Combine(root, SegmentIndex.FileName), store, TimeProvider.System, out _);

        // The camera's two streams. The simulator's sub stream writes a tenth of what its main stream does, so the share of
        // the main stream is ninety percent: both streams then fill their budgets within a minute, and the limit binds on both.
        IReadOnlyList<SimulatedStream> streams = [SimulatedStream.Cam1Main, SimulatedStream.Cam1Sub];
        var host = new HostConfiguration(root, SegmentLength, HostConfiguration.DefaultGopCacheBytes, new LogRuleSet(LogLevel.Information), SimulatedStream.Cameras(streams));
        const long limit = 4_500_000;
        CameraRetention retention = CoreConfiguration.DefaultRetention with { HighQualityShare = 90, QualitySplit = QualitySplit.Space };
        CoreConfiguration started = host.ToCore(static _ => null, out _);
        CoreConfiguration configuration = started with
        {
            SpaceLimitBytes = limit,
            RetentionStrategy = RetentionStrategy.Space,
            GlobalRetention = retention,
            Cameras = [.. started.Cameras.Select(camera => new CoreCamera(camera.Id, camera.UserName, camera.Password, camera.Streams, retention))],
        };

        await using var core = new CoreRun(root, configuration, store, loggers, index);
        core.Start();
        using var executor = new RetentionExecutor(
            index,
            store,
            core.Core.Writer.Post,
            () => core.Core.Configuration,
            () => VolumeFigures.Read(root),
            TimeProvider.System,
            loggers.CreateLogger("Bullseye.Media.Retention"),
            new RetentionExecutorOptions { Interval = Interval, MinReserveBytes = 0, ReserveShare = 0 },
            core.Core.RecordedBitsPerSecond);

        await core.UntilAsync(r => r.Streams.All(RecordingRun.HasFrames), Soon, "the first frame of every stream");
        DateTime until = DateTime.UtcNow + Recording;
        int deleted = 0;
        RetentionReport live = await executor.RunOnceAsync(CancellationToken.None);
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(Interval);
            live = await executor.RunOnceAsync(CancellationToken.None);
            deleted += live.Deleted;
        }

        // Stop the recorder: every open segment is completed. The core closes the index with it, so the footage is judged from a new one.
        await core.StopAsync();
        using SegmentIndex after = SegmentIndex.OpenOrRebuild(Path.Combine(root, SegmentIndex.FileName), store, TimeProvider.System, out _);
        IndexedSegment[] left = [.. after.AllClosed()];
        long Held(StreamRole role) => left.Where(s => s.Id.Stream == role).Sum(s => s.SizeBytes);
        results.WriteLine($"deleted {deleted} segments; limit {live.LimitBytes}, used {live.UsedBytes} at the last pass");
        foreach (StreamBudget budget in live.Streams)
        {
            results.WriteLine($"{budget.CameraId}/{budget.Stream}: budget {budget.BudgetBytes}, used {budget.UsedBytes}, estimate {budget.EstimatedDays}");
        }

        Assert.True(deleted > 0, $"the footage never rotated; raise the recording time or lower the limit{Environment.NewLine}{log}");
        Assert.Equal(RetentionStrategy.Space, live.Strategy);
        Assert.DoesNotContain(live.Alerts, alert => alert.Kind is RetentionAlertKind.PolicyInvalid or RetentionAlertKind.LimitNotMet);

        // The main stream holds no more than its budget, give or take what was written since the last pass: at the last pass,
        // within two segments; on disk after the stop, within the few written since.
        StreamBudget main = Assert.Single(live.Streams, budget => budget.Stream == StreamRole.Main);
        long largest = left.Where(s => s.Id.Stream == StreamRole.Main).Max(s => s.SizeBytes);
        Assert.True(main.UsedBytes <= main.BudgetBytes + (2 * largest), $"main held {main.UsedBytes} of {main.BudgetBytes}{Environment.NewLine}{log}");
        Assert.True(Held(StreamRole.Main) <= main.BudgetBytes + (4 * largest), $"main holds {Held(StreamRole.Main)} of {main.BudgetBytes}{Environment.NewLine}{log}");
        Assert.True(Held(StreamRole.Main) > 0, "the main stream was emptied");

        // The sub stream is all within its newest hour, which space never takes, so it is whole although it holds more than its
        // budget; the main stream gives up the rest, and the limit holds.
        Assert.DoesNotContain("of cam1/sub", log.ToString(), StringComparison.Ordinal);
        Assert.True(left.Count(s => s.Id.Stream == StreamRole.Sub) >= 20, "the sub stream lost footage");
        Assert.True(Held(StreamRole.Main) + Held(StreamRole.Sub) <= limit, $"{Held(StreamRole.Main) + Held(StreamRole.Sub)} bytes are kept under a limit of {limit}");

        // The files left on disk are the rows of the index, and the footage that is left is unbroken.
        GapReport report = GapScanner.Scan(root, Tolerance);
        results.WriteLine(RecordingRun.Describe(report));
        // Retention takes the oldest footage and so leaves no hole. A hole that is there was made by the camera, and the log says
        // so: the recorder connected to that stream again. (The simulator is shared and a busy one drops a stream now and then.)
        // The reconnect must have been logged inside the gap (give or take two seconds), not merely at some time in the run.
        Assert.All(report.Gaps, gap => Assert.True(ReconnectedDuring(log.ToString(), gap), $"no reconnect in {gap.CameraId}/{gap.Stream} {gap.From:O} -> {gap.To:O}"));
        Assert.Equal(left.Length, report.Segments);
        Assert.DoesNotContain(" FAIL ", log.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Whether the log has the recorder connecting to the gap's stream again (attempt 2 or later) within the gap, give or take two seconds.</summary>
    private static bool ReconnectedDuring(string log, Gap gap)
    {
        string stream = $"{gap.CameraId}/{(gap.Stream == StreamRole.Main ? "main" : "sub")}";
        foreach (System.Text.RegularExpressions.Match line in System.Text.RegularExpressions.Regex.Matches(
            log,
            @"^(\d{2}):(\d{2}):(\d{2})\.(\d{3}) INFO Bullseye\.Media\.Ingest\.Rtsp: Connecting to \S*/" + System.Text.RegularExpressions.Regex.Escape(stream) + @" \(attempt (\d+)\)",
            System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            if (int.Parse(line.Groups[5].Value, System.Globalization.CultureInfo.InvariantCulture) < 2)
            {
                continue;
            }

            DateTimeOffset at = new DateTimeOffset(gap.From.UtcDateTime.Date, TimeSpan.Zero)
                + new TimeSpan(0, int.Parse(line.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), int.Parse(line.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), int.Parse(line.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture), int.Parse(line.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture));
            if (at >= gap.From - TimeSpan.FromSeconds(2) && at <= gap.To + TimeSpan.FromSeconds(2))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A media core of this process with an index, started and stopped by the test.</summary>
    private sealed class CoreRun : IAsyncDisposable
    {
        private readonly string _root;

        public CoreRun(string root, CoreConfiguration configuration, FileSegmentStore store, ILoggerFactory loggers, SegmentIndex index)
        {
            _root = root;
            Core = new MediaCore(root, configuration, store, loggers, TimeProvider.System, options: new MediaCoreOptions { Index = index });
        }

        public MediaCore Core { get; }

        public IReadOnlyList<StreamPipeline> Streams => Core.Streams;

        public void Start() => Core.Start();

        public async Task UntilAsync(Func<CoreRun, bool> condition, TimeSpan timeout, string what)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (!condition(this))
            {
                Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}.");
                await Task.Delay(100);
            }
        }

        public async Task StopAsync() => await Core.StopAsync();

        public async ValueTask DisposeAsync()
        {
            await Core.StopAsync();
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // A temporary directory the system will clear.
            }
        }
    }
}
