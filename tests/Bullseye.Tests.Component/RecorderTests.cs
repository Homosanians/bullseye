using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Tools.GapCheck;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The recorder against the simulator, judged the way the 24-hour gate will be judged: by the gap
/// checker over the files left on disk.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class RecorderTests(ITestOutputHelper results)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How far a stream's first and last recorded frames may be from the clock readings taken
    /// around them. A frame's time comes from its timestamp, not from its arrival: the first frames
    /// of a session arrive in a burst and so lie a little ahead of the clock, and the last frame
    /// before a stop is still in flight. The expected range is therefore taken this much inside.
    /// </summary>
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest a stream may take to deliver a keyframe again once a paused camera runs: the
    /// silence timeout, when the session had not yet noticed the silence, and then eight seconds
    /// for the longest wait between connection attempts (five), the handshake and a keyframe interval.
    /// </summary>
    private static readonly TimeSpan ComingBack = SimulatedStream.SilenceTimeout + TimeSpan.FromSeconds(8);

    private static Task AllReceivingAsync(RecordingRun run) =>
        run.UntilAsync(r => r.Core.Streams.All(stream => stream.FramesReceived > 0), Soon, "the first frame of every stream");

    private static Coverage CoverageOf(GapReport report, SimulatedStream stream) =>
        Assert.Single(report.Coverage, covered => covered.CameraId == stream.Camera && covered.Stream == stream.Role);

    [SimulatorFact]
    public async Task Forty_seconds_of_three_streams_are_recorded_without_a_gap_in_files_ffprobe_reads()
    {
        await using RecordingRun run = RecordingRun.Start(SimulatedStream.Three, SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.Now + Slack;

        await Task.Delay(TimeSpan.FromSeconds(40));
        DateTimeOffset to = run.Now - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = RecordingRun.Describe(report) + "\n" + run.Log;
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.IsClean, what);
        Assert.Empty(report.TruncatedFiles);
        Assert.Equal(3, report.Coverage.Count);
        Assert.DoesNotContain(" FAIL ", run.Log, StringComparison.Ordinal);

        foreach (SimulatedStream stream in SimulatedStream.Three)
        {
            StreamPipeline pipeline = Assert.Single(run.Core.Streams, s => s.CameraId == stream.Camera && s.Role == stream.Role);
            RecorderCounters counters = pipeline.Recorder.Counters;
            List<string> files = RecordingRun.SegmentFiles(run.Root, stream);

            // 40 s in 10 s segments, each cut at the next keyframe, one second apart.
            Assert.InRange(files.Count, 4, 6);
            Assert.Equal(files.Count, counters.SegmentsCompleted);
            Assert.Equal(0, counters.StorageFailures);
            Assert.Equal(0, counters.FramesDropped + pipeline.Feed.FramesDropped);
            Assert.Equal(pipeline.FramesReceived, counters.FramesWritten);
            Assert.InRange(counters.FramesWritten, 25 * 38, 25 * 50);
            Assert.Equal(0, pipeline.Reconnects);

            // A whole segment in the middle: ten seconds, 250 frames, the right codec and size.
            string? probed = await RecordingRun.ProbeAsync(files[1]);
            if (probed is not null)
            {
                Assert.Equal($"{stream.Codec},{stream.Width},{stream.Height},250", probed);
            }

            using FileStream whole = File.OpenRead(files[1]);
            FragmentScan scan = FragmentReader.Read(whole);
            Assert.False(scan.Truncated);
            Assert.Equal(10, scan.Fragments.Count);
            Assert.All(scan.Fragments, fragment => Assert.Equal(25, fragment.SampleCount));
            Assert.Equal(10 * MediaTime.ClockRate, scan.Fragments.Sum(fragment => fragment.Duration));
        }
    }

    [SimulatorPauseFact]
    public async Task A_paused_camera_leaves_exactly_one_gap_per_stream_and_recording_goes_on_after_it()
    {
        await using RecordingRun run = RecordingRun.Start(SimulatedStream.Three, SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.Now + Slack;
        await Task.Delay(TimeSpan.FromSeconds(8));

        DateTimeOffset pausing;
        DateTimeOffset paused;
        DateTimeOffset resuming;
        DateTimeOffset resumed;
        DateTimeOffset to;
        try
        {
            pausing = run.Now;
            await CameraSim.PauseAsync();
            paused = run.Now;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
            }
            finally
            {
                resuming = run.Now;
                await CameraSim.UnpauseAsync();
                resumed = run.Now;
            }

            await run.UntilAsync(r => r.Core.Streams.All(stream => stream.Reconnects >= 1), TimeSpan.FromSeconds(40), "every stream to come back");
            await Task.Delay(TimeSpan.FromSeconds(12));
            to = run.Now - Slack;
            Assert.True(await run.Core.StopAsync(), run.Log);
        }
        finally
        {
            // Leave the simulator on the clock for the tests that follow.
            await CameraSim.RestartAsync();
        }

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = $"paused {pausing:O}..{paused:O}, resumed {resuming:O}..{resumed:O}\n{RecordingRun.Describe(report)}\n{run.Log}";
        results.WriteLine($"paused {pausing:O}..{paused:O}, resumed {resuming:O}..{resumed:O}");
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.Overlaps.Count == 0 && report.UnreadableFiles.Count == 0 && report.TruncatedFiles.Count == 0, what);
        Assert.True(report.Gaps.Count == 3, what);
        foreach (SimulatedStream stream in SimulatedStream.Three)
        {
            // The gap opens when the camera stops and closes with the first keyframe of the new session.
            // Its ends are frame times, which come from the camera's timestamps and lie up to Slack from
            // the clock readings taken here: frames in flight when the pause began are still recorded, and
            // a session's timeline can run a little ahead of the clock or behind it. So the gap must begin
            // around the moment of pausing, must not end before the camera was resumed, and must end once
            // the stream could be back: after the silence timeout, if the session had not noticed yet, the
            // wait before the next connection attempt, the handshake and one keyframe interval.
            Gap gap = Assert.Single(report.Gaps, g => g.CameraId == stream.Camera && g.Stream == stream.Role);
            TimeSpan shortestPause = resuming - paused;
            TimeSpan longestPause = resumed - pausing;
            Assert.True(gap.From >= pausing - Slack && gap.From <= paused + Slack, $"{stream.Name}: the gap begins at {gap.From:O}\n{what}");
            Assert.True(gap.To >= resuming - Slack && gap.To <= resumed + ComingBack + Slack, $"{stream.Name}: the gap ends at {gap.To:O}\n{what}");
            Assert.True(
                gap.Length >= shortestPause - Slack && gap.Length <= longestPause + ComingBack + Slack,
                $"{stream.Name}: a gap of {gap.Length} for a pause of {shortestPause} to {longestPause}\n{what}");

            StreamPipeline pipeline = Assert.Single(run.Core.Streams, s => s.CameraId == stream.Camera && s.Role == stream.Role);
            Assert.Equal(1, pipeline.Reconnects);
            Assert.Equal(0, pipeline.Recorder.Counters.StorageFailures);
            Assert.Equal(pipeline.FramesReceived, pipeline.Recorder.Counters.FramesWritten);

            // Recording went on: the stream is covered up to the end, and the last ten seconds lie in new files.
            Assert.True(CoverageOf(report, stream).To >= to, $"{stream.Name}\n{what}");
            Assert.Contains(RecordingRun.SegmentFiles(run.Root, stream), file => SegmentStart(run.Root, file) >= gap.To - Tolerance);
        }
    }

    [SimulatorFact]
    public async Task A_camera_whose_login_fails_stops_alone_and_one_whose_login_is_in_the_environment_records()
    {
        const string WrongPassword = "not-the-password";
        var open = new SimulatedStream("open", StreamRole.Main, "cam1/sub", "h264", 640, 360);
        var withLogin = new SimulatedStream("login", StreamRole.Main, "secure/main", "h264", 640, 360, "SIM_LOGIN");
        var wrongLogin = new SimulatedStream("wrong", StreamRole.Main, "secure/main", "h264", 640, 360, "SIM_WRONG");
        var noLogin = new SimulatedStream("unset", StreamRole.Main, "secure/main", "h264", 640, 360, "SIM_UNSET");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SIM_LOGIN_USER"] = CameraSim.User,
            ["SIM_LOGIN_PASSWORD"] = CameraSim.Password,
            ["SIM_WRONG_USER"] = CameraSim.User,
            ["SIM_WRONG_PASSWORD"] = WrongPassword,
        };

        await using RecordingRun run = RecordingRun.Start([open, withLogin, wrongLogin, noLogin], SegmentLength, environment.GetValueOrDefault);
        StreamPipeline Pipeline(SimulatedStream stream) => Assert.Single(run.Core.Streams, s => s.CameraId == stream.Camera);
        await run.UntilAsync(
            _ => Pipeline(open).FramesReceived > 0 && Pipeline(withLogin).FramesReceived > 0
                && Pipeline(wrongLogin).State == StreamState.Stopped && Pipeline(noLogin).State == StreamState.Stopped,
            Soon,
            "two streams to play and two to be refused");
        DateTimeOffset from = run.Now + Slack;

        await Task.Delay(TimeSpan.FromSeconds(6));
        DateTimeOffset to = run.Now - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = RecordingRun.Describe(report) + "\n" + run.Log;
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.IsClean, what);
        Assert.Equal(["login", "open"], report.Coverage.Select(covered => covered.CameraId));
        Assert.Equal(0, Pipeline(wrongLogin).FramesReceived + Pipeline(noLogin).FramesReceived);
        Assert.Equal([], RecordingRun.SegmentFiles(run.Root, wrongLogin));
        Assert.Equal([], RecordingRun.SegmentFiles(run.Root, noLogin));

        // Each failure is said once at Error, with the camera named; no password is in the log, right or wrong.
        Assert.Contains("wrong/main stopped for good", run.Log, StringComparison.Ordinal);
        Assert.Contains("unset/main stopped for good", run.Log, StringComparison.Ordinal);
        Assert.Contains("SIM_UNSET_USER is not set", run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.Password, run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(WrongPassword, run.Log, StringComparison.Ordinal);
    }


    [SimulatorFact]
    public async Task The_host_process_killed_hard_leaves_files_that_read_up_to_their_last_whole_fragment()
    {
        await using HostProcess host = HostProcess.Start(SimulatedStream.Three, segmentSeconds: 5);
        await host.UntilRecordingAsync(SimulatedStream.Three);
        await Task.Delay(TimeSpan.FromSeconds(15));
        Assert.False(host.HasExited, host.Log);

        DateTimeOffset killed = DateTimeOffset.UtcNow;
        await host.KillAsync();

        GapReport report = GapScanner.Scan(host.Root, Tolerance);
        string what = $"killed {killed:O}\n{RecordingRun.Describe(report)}\n{host.Log}";
        results.WriteLine($"killed {killed:O}");
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.IsClean, what);
        Assert.DoesNotContain(" FAIL ", host.Log, StringComparison.Ordinal);
        foreach (SimulatedStream stream in SimulatedStream.Three)
        {
            // The status line of the start.
            Assert.Contains($"{stream.Name}: ", host.Log, StringComparison.Ordinal);
            List<string> files = RecordingRun.SegmentFiles(host.Root, stream);
            Assert.InRange(files.Count, 3, 6);

            var truncated = new List<string>();
            foreach (string file in files)
            {
                using FileStream input = File.OpenRead(file);
                FragmentScan scan = FragmentReader.Read(input);

                // Every file starts with a whole header, and what follows reads up to the last whole fragment.
                Assert.True(scan.Timescales.ContainsKey(1), $"{file}\n{what}");
                if (scan.Truncated || scan.Fragments.Count == 0)
                {
                    truncated.Add(file);
                }
                else
                {
                    Assert.All(scan.Fragments, fragment => Assert.Equal(25, fragment.SampleCount));
                }
            }

            // Only the file that was open when the process died can be cut short.
            Assert.True(truncated.Count <= 1 && truncated.All(file => file == files[^1]), $"{string.Join(", ", truncated)}\n{what}");
            Assert.True(files.Count(file => report.TruncatedFiles.Any(name => file.Replace('\\', '/').EndsWith(name, StringComparison.Ordinal))) <= 1, what);

            // No gap before the kill: what is on disk runs up to the last group of pictures that was whole when the process died.
            Coverage coverage = CoverageOf(report, stream);
            Assert.True(coverage.To >= killed - TimeSpan.FromSeconds(3) && coverage.To <= killed + TimeSpan.FromSeconds(1), $"{stream.Name}\n{what}");
            Assert.True(coverage.To - coverage.From >= TimeSpan.FromSeconds(14), $"{stream.Name}\n{what}");
        }
    }

    [SimulatorUnixFact]
    public async Task The_host_process_told_to_stop_completes_every_open_segment_within_a_few_seconds()
    {
        await using HostProcess host = HostProcess.Start(SimulatedStream.Three, segmentSeconds: 5);
        await host.UntilRecordingAsync(SimulatedStream.Three);
        await Task.Delay(TimeSpan.FromSeconds(8));

        DateTimeOffset asked = DateTimeOffset.UtcNow;
        host.Terminate();
        bool exited = await host.ExitsWithinAsync(TimeSpan.FromSeconds(5));
        TimeSpan took = DateTimeOffset.UtcNow - asked;

        Assert.True(exited, host.Log);
        Assert.Equal(0, host.ExitCode);
        GapReport report = GapScanner.Scan(host.Root, Tolerance);
        string what = $"asked to stop {asked:O}, gone after {took.TotalSeconds:F1} s\n{RecordingRun.Describe(report)}\n{host.Log}";
        results.WriteLine($"asked to stop {asked:O}, gone after {took.TotalSeconds:F1} s");
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.IsClean, what);
        Assert.True(report.TruncatedFiles.Count == 0, what);
        Assert.Contains("every open segment was completed", host.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(" FAIL ", host.Log, StringComparison.Ordinal);
        foreach (SimulatedStream stream in SimulatedStream.Three)
        {
            // Nothing was left in memory: the files run up to the frames that arrived just before the signal.
            Assert.True(CoverageOf(report, stream).To >= asked - Slack, $"{stream.Name}\n{what}");
            Assert.Contains($"{stream.Name}: Stopped; ", host.Log, StringComparison.Ordinal);
        }
    }

    private static DateTimeOffset SegmentStart(string root, string file) =>
        SegmentPath.TryParse(Path.GetRelativePath(root, file), out SegmentId id)
            ? id.StartUtc
            : throw new InvalidOperationException($"{file} is not a segment path.");
}
