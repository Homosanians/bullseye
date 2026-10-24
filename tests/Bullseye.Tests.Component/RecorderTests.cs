using System.Globalization;
using System.Text.RegularExpressions;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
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

    /// <summary>The segment length the host process is started with in the tests that end it.</summary>
    private static readonly TimeSpan HostSegmentLength = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How far short of the newest frame received the recordings may end, and how far a frame's time
    /// may lie from a reading of the clock where the two are compared from below. The range the
    /// recordings must cover is taken from the frames the streams delivered, not from the clock
    /// (<see cref="RecordingRun.ReceivedThrough"/>); the last frame before a stop may still be on its
    /// way to the recorder when it is read, so the end of the range is taken this much inside.
    /// </summary>
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(1);

    /// <summary>How long after a paused camera runs again a stream's recording may begin again; reasoned where it is used.</summary>
    private static readonly TimeSpan MostAfterResume = TimeSpan.FromSeconds(40);

    /// <summary>One frame of the simulator's 25 a second.</summary>
    private static readonly TimeSpan FrameStep = TimeSpan.FromMilliseconds(40);

    private static Task AllReceivingAsync(RecordingRun run) =>
        run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), Soon, "the first frame of every stream");

    private static StreamPipeline PipelineOf(RecordingRun run, SimulatedStream stream) =>
        Assert.Single(run.Core.Streams, pipeline => pipeline.CameraId == stream.Camera && pipeline.Role == stream.Role);

    private static Coverage CoverageOf(GapReport report, SimulatedStream stream) =>
        Assert.Single(report.Coverage, covered => covered.CameraId == stream.Camera && covered.Stream == stream.Role);

    /// <summary>The most one restart of a stream may cost in footage: the session ends and the next keyframe starts a new segment (the simulator sends one a second).</summary>
    private static readonly TimeSpan RestartGap = TimeSpan.FromSeconds(6);

    [SimulatorFact]
    public async Task A_restart_asked_for_by_the_control_plane_completes_the_segment_and_recording_goes_on_with_only_the_stated_gap()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.Cam1Main], SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.ReceivedByAllFrom;
        await run.UntilMoreFramesAsync(200, "eight seconds of video");
        StreamPipeline before = PipelineOf(run, SimulatedStream.Cam1Main);

        // The control plane raises the stream's restart counter, as it does after the camera's encoder was set.
        CoreConfiguration now = run.Core.Configuration;
        CoreConfiguration asked = now with
        {
            Version = now.Version + 1,
            Cameras = [.. now.Cameras.Select(camera => new CoreCamera(camera.Id, camera.UserName, camera.Password, [.. camera.Streams.Select(stream => stream with { RestartGeneration = 1 })], camera.Retention))],
        };
        ApplyResult result = await run.Core.ApplyAsync(asked);
        Assert.Equal(1, result.Restarted);
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), Soon, "the first frame after the restart");
        await run.UntilMoreFramesAsync(400, "sixteen seconds of video after the restart");
        DateTimeOffset to = run.ReceivedThrough - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        results.WriteLine(RecordingRun.Describe(report));
        Assert.NotSame(before, PipelineOf(run, SimulatedStream.Cam1Main));
        Assert.Empty(report.TruncatedFiles);
        Assert.Empty(report.Overlaps);
        Assert.All(report.Gaps, gap => Assert.True(gap.Length <= RestartGap, $"A gap of {gap.Length.TotalSeconds:F1} s is more than the restart explains. {RecordingRun.Describe(report)} {run.Log}"));
        Assert.True(report.Gaps.Count <= 1, RecordingRun.Describe(report));

        // Recording went on after the restart: footage reaches the end of the range.
        Coverage covered = CoverageOf(report, SimulatedStream.Cam1Main);
        Assert.True(covered.To >= to - FrameStep * 50, $"{covered.To:O} is short of {to:O}");
        Assert.True(RecordingRun.SegmentFiles(run.Root, SimulatedStream.Cam1Main).Count >= 3);
    }

    [SimulatorFact]
    public async Task Forty_seconds_of_three_streams_are_recorded_without_a_gap_in_files_ffprobe_reads()
    {
        await using RecordingRun run = RecordingRun.Start(SimulatedStream.Three, SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.ReceivedByAllFrom;

        // A thousand frames are forty seconds of camera time; the runner may take longer over them.
        await run.UntilMoreFramesAsync(1000, "forty seconds of video");
        DateTimeOffset to = run.ReceivedThrough - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = RecordingRun.Describe(report) + "\n" + run.Log;
        results.WriteLine($"expected {from:O} -> {to:O}");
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

            Coverage covered = CoverageOf(report, stream);
            double seconds = (covered.To - covered.From).TotalSeconds;
            Assert.True(files.Count >= 4, $"{stream.Name}: {files.Count} files\n{what}");
            Assert.Equal(files.Count, counters.SegmentsCompleted);
            Assert.Equal(0, counters.StorageFailures);
            Assert.Equal(0, counters.FramesDropped + pipeline.Feed.FramesDropped);
            Assert.Equal(pipeline.FramesReceived, counters.FramesWritten);

            // What was written is what the files cover at 25 frames a second, and at least the thousand
            // waited for. To one frame: the coverage is the sum of the frames' lengths, the last of
            // which repeats the one before it, so it is the frame count times 40 ms exactly while the
            // timeline does not follow the clock, and within half a frame over these forty seconds
            // when it does (0.05 %).
            Assert.InRange((double)counters.FramesWritten, (seconds * 25) - 1, (seconds * 25) + 1);
            Assert.True(counters.FramesWritten >= 1000, $"{stream.Name}: {counters.FramesWritten} frames written\n{what}");
            Assert.Equal(0, pipeline.Reconnects);

            // Every segment but the last was cut where the recorder says it cuts: at the first keyframe
            // at or after ten seconds. Asked of each file's own fragments, a group of pictures each: all
            // of them reach ten seconds, and all but the last do not. A cut one group early or late
            // breaks one of the two, with nothing allowed for. On a simulator that keeps to the clock
            // that is ten groups and ten seconds exactly. When it runs more than 200 ms ahead of the
            // clock the timeline holds back by up to 0.05 %, ten groups fall a few milliseconds short,
            // and the cut rightly waits for the eleventh; the rule holds either way.
            foreach (string file in files[..^1])
            {
                using FileStream whole = File.OpenRead(file);
                FragmentScan scan = FragmentReader.Read(whole);
                long duration = scan.Fragments.Sum(fragment => fragment.Duration);
                string cut = $"{stream.Name}: {file} holds {scan.Fragments.Count} fragments of {string.Join(", ", scan.Fragments.Select(fragment => fragment.Duration))} ticks\n{what}";
                Assert.False(scan.Truncated, cut);
                Assert.All(scan.Fragments, fragment => Assert.Equal(25, fragment.SampleCount));
                Assert.True(duration >= SegmentLength.TotalSeconds * MediaTime.ClockRate, cut);
                Assert.True(duration - scan.Fragments[^1].Duration < SegmentLength.TotalSeconds * MediaTime.ClockRate, cut);
            }

            // A whole segment in the middle, as ffprobe reads it: every frame, the right codec and size.
            using FileStream middle = File.OpenRead(files[1]);
            int frames = FragmentReader.Read(middle).Fragments.Sum(fragment => fragment.SampleCount);
            string? probed = await RecordingRun.ProbeAsync(files[1]);
            if (probed is not null)
            {
                Assert.Equal($"{stream.Codec},{stream.Width},{stream.Height},{frames}", probed);
            }
        }
    }

    [SimulatorFact]
    public async Task A_smart_codec_that_pauses_for_two_to_four_seconds_between_bursts_is_one_unbroken_recording()
    {
        // smart/main sends ten frames, then 2 to 3.6 s of nothing, six times in 18.4 s, with a keyframe every
        // 5.6 to 6.6 s. The silence timeout is the default 20 s, longer than a group of pictures
        // (a session that joins after a keyframe has to wait one out), so the session lives through every pause.
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.SmartMain], SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.ReceivedByAllFrom;

        // Seventy frames are one pass of the clip (18.4 s, six pauses): two passes are twelve pauses.
        await run.UntilAsync(r => r.Core.Streams.All(stream => stream.FramesReceived >= 150), TimeSpan.FromSeconds(90), "two passes of the clip");
        DateTimeOffset to = run.ReceivedThrough - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = RecordingRun.Describe(report) + "\n" + run.Log;
        results.WriteLine(RecordingRun.Describe(report));
        results.WriteLine($"{report.Stalls.Count} stalls: {string.Join(", ", report.Stalls.Select(stall => stall.Length.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture)))}");

        // No gap, no overlap, and the recorder never said it broke the recording: the pauses are in the files.
        Assert.True(report.IsClean, what);
        Assert.Empty(report.TruncatedFiles);
        Assert.DoesNotContain("breaks here", run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(" FAIL ", run.Log, StringComparison.Ordinal);

        StreamPipeline pipeline = PipelineOf(run, SimulatedStream.SmartMain);
        RecorderCounters counters = pipeline.Recorder.Counters;
        List<string> files = RecordingRun.SegmentFiles(run.Root, SimulatedStream.SmartMain);
        Assert.True(pipeline.Reconnects == 0, $"{pipeline.Reconnects} reconnects\n{run.Log}");
        Assert.Equal(0, counters.FramesDropped + pipeline.Feed.FramesDropped);
        Assert.Equal(pipeline.FramesReceived, counters.FramesWritten);
        Assert.Equal(files.Count, counters.SegmentsCompleted);

        // Segments of at least ten seconds, cut at keyframes: two to six in a minute, not one per pause.
        Assert.InRange(files.Count, 2, 8);

        // The pauses really were in the stream, as long samples that the files hold: at least three of two seconds or more.
        int pauses = 0;
        foreach (string file in files)
        {
            using FileStream whole = File.OpenRead(file);
            foreach (FragmentSampleStats stats in FragmentReader.Read(whole).SampleStats)
            {
                pauses += stats.LongestDuration >= 2 * MediaTime.ClockRate ? 1 : 0;
            }
        }

        Assert.True(pauses >= 3, $"Only {pauses} fragments hold a pause of two seconds or more.\n{what}");
        Assert.NotEmpty(report.Stalls);
    }

    [SimulatorPauseFact]
    public async Task A_paused_camera_leaves_exactly_one_gap_per_stream_and_recording_goes_on_after_it()
    {
        await using RecordingRun run = RecordingRun.Start(SimulatedStream.Three, SegmentLength);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.ReceivedByAllFrom;
        await run.UntilMoreFramesAsync(200, "eight seconds of video before the pause");

        DateTimeOffset paused;
        DateTimeOffset resuming;
        DateTimeOffset resumed;
        DateTimeOffset to;
        Dictionary<SimulatedStream, DateTimeOffset> lastBefore;
        try
        {
            await CameraSim.PauseAsync();
            paused = run.Now;
            try
            {
                // Nothing arrives during a pause, so there are no frames to count: the pause is given
                // time on the clock to outlast the silence timeout. A longer pause on a busy runner does no harm.
                await Task.Delay(TimeSpan.FromSeconds(8));

                // What each stream delivered before the camera stopped. Read at the end of the pause,
                // seconds after the last frame came in, so nothing is still on its way.
                lastBefore = SimulatedStream.Three.ToDictionary(stream => stream, stream => RecordingRun.NewestFrame(PipelineOf(run, stream)));
            }
            finally
            {
                resuming = run.Now;
                await CameraSim.UnpauseAsync();
                resumed = run.Now;
            }

            await run.UntilAsync(r => r.Core.Streams.All(stream => stream.Reconnects >= 1), StreamRun.Patient, "every stream to come back");
            await run.UntilMoreFramesAsync(300, "twelve seconds of video after the pause");
            to = run.ReceivedThrough - Slack;
            Assert.True(await run.Core.StopAsync(), run.Log);
        }
        finally
        {
            // Leave the simulator on the clock for the tests that follow.
            await CameraSim.RestartAsync();
        }

        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string pause = $"paused by {paused:O}, resumed between {resuming:O} and {resumed:O}; last frames before it: {string.Join(", ", lastBefore.Select(last => $"{last.Key.Name} {last.Value:O}"))}";
        string what = $"{pause}\n{RecordingRun.Describe(report)}\n{run.Log}";
        results.WriteLine(pause);
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.Overlaps.Count == 0 && report.UnreadableFiles.Count == 0 && report.TruncatedFiles.Count == 0, what);
        Assert.True(report.Gaps.Count == 3, what);
        foreach (SimulatedStream stream in SimulatedStream.Three)
        {
            // The gap opens after the last frame the camera delivered before it stopped, and closes with
            // the first keyframe of the new session. Where it opens is asked of the frames: everything
            // that arrived before the outage is in the files, to the frame, so the gap begins one frame
            // after the last of them. That is what a recorder would break that kept the end of a dead
            // session in memory. Where it closes is the new session's doing, and a new session is anchored
            // to the clock when it begins, which is after the camera was resumed: a lower bound against
            // the clock, which a busy runner cannot break, since it only makes the stream come back later.
            //
            // The gap begins one frame after the last frame, not two: the recorder gives the last frame
            // of a session the length of the one before it, 40 ms, and both ends are frame times, so
            // only the gap checker's own tolerance is allowed for.
            //
            // And it ends no later than forty seconds after the camera was resumed: the new session is
            // anchored to a reading of the clock taken after that one, and its first keyframe is at most
            // a second on. Once the camera answers again the receiver needs its longest wait between
            // attempts (5 s), a handshake and a keyframe interval: a few seconds, and ten at the very
            // worst if an attempt begun during the pause had to time out first. A runner would have to
            // lose half a minute to break this; a stream that is not gone back for until much later,
            // or a recorder that does not start a file with the new session's first keyframe, does.
            Gap gap = Assert.Single(report.Gaps, g => g.CameraId == stream.Camera && g.Stream == stream.Role);
            TimeSpan shortestPause = resuming - paused;
            Assert.True(
                gap.From >= lastBefore[stream] + FrameStep - Tolerance && gap.From <= lastBefore[stream] + FrameStep + Tolerance,
                $"{stream.Name}: the gap begins at {gap.From:O}, the last frame before the pause was at {lastBefore[stream]:O}\n{what}");
            Assert.True(gap.To >= resuming - Slack, $"{stream.Name}: the gap ends at {gap.To:O}\n{what}");
            Assert.True(gap.To <= resumed + MostAfterResume, $"{stream.Name}: the gap ends at {gap.To:O}, {(gap.To - resumed).TotalSeconds:F1} s after the camera was resumed\n{what}");
            Assert.True(gap.Length >= shortestPause - Slack, $"{stream.Name}: a gap of {gap.Length} for a pause of at least {shortestPause}\n{what}");

            StreamPipeline pipeline = PipelineOf(run, stream);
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
            _ => RecordingRun.HasFrames(Pipeline(open)) && RecordingRun.HasFrames(Pipeline(withLogin))
                && Pipeline(wrongLogin).State == StreamState.Stopped && Pipeline(noLogin).State == StreamState.Stopped,
            Soon,
            "two streams to play and two to be refused");
        DateTimeOffset from = run.ReceivedByAllFrom;

        // Six seconds of camera time of the two streams that play; the two that were refused deliver nothing to wait for.
        await run.UntilMoreFramesAsync(150, "six seconds of video");
        DateTimeOffset to = run.ReceivedThrough - Slack;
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

        // Four files of five seconds each: three whole segments and the one being written.
        await host.UntilSegmentsAsync(SimulatedStream.Three, 4);

        // And part of a segment in the file each stream is writing, so the kill finds every stream in
        // the middle of one. A fragment is a group of pictures, a second long, so a segment has five.
        IReadOnlyDictionary<SimulatedStream, OpenSegment> open = await host.UntilOpenSegmentsHoldFootageAsync(SimulatedStream.Three, fragmentsInSegment: 5);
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
            Assert.True(files.Count >= 4, $"{stream.Name}: {files.Count} files\n{what}");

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

            // No hole before the kill. Every file but the newest is a whole segment of five seconds, so
            // the files cover that many segments at least, in one piece (the report is clean). And what
            // was written of the open segment before the kill is still there after it: the file that was
            // seen with whole fragments reads at least as many, and the stream is covered through them,
            // a second each. When the process died is printed, and not compared with a frame's time.
            Coverage coverage = CoverageOf(report, stream);
            TimeSpan whole = (files.Count - 1) * HostSegmentLength;
            Assert.True(coverage.To - coverage.From >= whole - Tolerance, $"{stream.Name}: {files.Count} files cover {coverage.To - coverage.From}\n{what}");
            OpenSegment seen = open[stream];
            using FileStream written = File.OpenRead(seen.File);
            Assert.True(FragmentReader.Read(written).Fragments.Count >= seen.Fragments, $"{stream.Name}: {seen.File} held {seen.Fragments} fragments before the kill\n{what}");
            Assert.True(
                coverage.To >= SegmentStart(host.Root, seen.File) + TimeSpan.FromSeconds(seen.Fragments) - Tolerance,
                $"{stream.Name}: covered to {coverage.To:O}; {seen.File} held {seen.Fragments} fragments before the kill\n{what}");
        }
    }

    [SimulatorUnixFact]
    public async Task The_host_process_told_to_stop_completes_every_open_segment_within_a_few_seconds()
    {
        await using HostProcess host = HostProcess.Start(SimulatedStream.Three, segmentSeconds: 5);
        await host.UntilRecordingAsync(SimulatedStream.Three);

        // Two files of five seconds each: one whole segment and the one being written.
        await host.UntilSegmentsAsync(SimulatedStream.Three, 2);

        // A bound on the clock on purpose: stopping in time is the promise under test. Five seconds is
        // what this test has always asked; the core's own stop budget is 8 s (MediaCoreOptions.StopBudget),
        // so that it is gone before a container runtime's 10 s are up.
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
            // Nothing was left in memory: every frame the stream received is in its files. Counted, not
            // timed: the last status line says how many frames the process received, and the files are
            // read for how many they hold. When the signal was sent is printed, and not compared with a frame's time.
            Match status = Regex.Match(
                host.Log,
                Regex.Escape(stream.Name) + @": Stopped; (\d+) frames received, (\d+) written",
                RegexOptions.CultureInvariant | RegexOptions.RightToLeft);
            Assert.True(status.Success, $"{stream.Name}: no status line after the stop\n{what}");
            long received = long.Parse(status.Groups[1].Value, CultureInfo.InvariantCulture);
            long inFiles = RecordingRun.SegmentFiles(host.Root, stream).Sum(SamplesIn);
            Assert.True(received >= 125, $"{stream.Name}: only {received} frames received before the stop\n{what}");
            Assert.True(received == inFiles, $"{stream.Name}: {received} frames received, {inFiles} in the files\n{what}");
        }
    }

    [SimulatorUnixFact]
    public async Task The_process_leaves_an_index_beside_the_recordings_that_knows_every_closed_segment()
    {
        await using HostProcess host = HostProcess.Start(SimulatedStream.Three, segmentSeconds: 2);
        await host.UntilRecordingAsync(SimulatedStream.Three);
        await host.UntilSegmentsAsync(SimulatedStream.Three, 3); // files are counted, seconds are not
        host.Terminate();
        Assert.True(await host.ExitsWithinAsync(TimeSpan.FromSeconds(15)), host.Log);
        Assert.Equal(0, host.ExitCode);

        // Opened without reading anything back from the files: every row is one the recorders reported.
        string indexFile = Path.Combine(host.Root, SegmentIndex.FileName);
        Assert.True(File.Exists(indexFile), host.Log);
        var store = new FileSegmentStore(host.Root);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(indexFile, store, TimeProvider.System, out IndexRecovery recovery, fill: false);
        Assert.False(recovery.Rebuilt, host.Log);
        SegmentEntry[] files = [.. store.List()];
        IReadOnlyList<IndexedSegment> rows = index.AllClosed();
        Assert.Equal(files.Select(file => SegmentPath.For(file.Id)).Order(), rows.Select(row => SegmentPath.For(row.Id)).Order());
        foreach (SegmentEntry file in files)
        {
            IndexedSegment row = rows.Single(segment => segment.Id == file.Id);
            Assert.Equal(file.SizeBytes, row.SizeBytes);
            Assert.NotNull(index.Keyframes(file.Id));
        }

        // And a reconcile finds nothing the index lacks.
        Assert.Equal(0, index.AddMissing(store).Added);
        Assert.DoesNotContain("segment index could not", host.Log, StringComparison.Ordinal);
    }

    /// <summary>How many frames a segment file holds.</summary>
    private static long SamplesIn(string file)
    {
        using FileStream input = File.OpenRead(file);
        return FragmentReader.Read(input).Fragments.Sum(fragment => (long)fragment.SampleCount);
    }

    [SimulatorFact]
    public async Task A_stall_of_the_main_stream_alone_is_a_gap_in_main_coverage_only_and_the_recording_is_unbroken()
    {
        // stall/main stops for about 1.5 s every 20 s with the connection up; stall/sub does not. Two passes of the clip: two stalls.
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.StallMain, SimulatedStream.StallSub], SegmentLength, withIndex: true);
        await AllReceivingAsync(run);
        DateTimeOffset from = run.ReceivedByAllFrom;
        await run.UntilAsync(r => r.Core.Streams.All(stream => stream.Meter.Read().LastFrame is { } last && last.ToUtc() - from >= TimeSpan.FromSeconds(45)), TimeSpan.FromSeconds(120), "two passes of the clip");
        DateTimeOffset to = run.ReceivedThrough - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        // The files are as they always were: no gap, no overlap, the pause held as one long sample of main only.
        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        string what = RecordingRun.Describe(report) + "\n" + run.Log;
        Assert.True(report.IsClean, what);
        Assert.Empty(report.TruncatedFiles);
        Assert.Contains(report.Stalls, stall => stall.Stream == StreamRole.Main && stall.Length >= TimeSpan.FromSeconds(1.4));
        Assert.DoesNotContain(report.Stalls, stall => stall.Stream == StreamRole.Sub && stall.Length >= TimeSpan.FromSeconds(1));

        // Reading the index leaves the segment files alone (the same bytes before and after). That the recorder's marking of
        // gaps does not change the media is proven by the unit tests: it writes only index rows, never to the store.
        string[] before = [.. RecordingRun.SegmentFiles(run.Root, SimulatedStream.StallMain).Select(file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))))];
        Assert.NotEmpty(before);

        // The index holds the stalls as gaps of main, 1.5 s each, and none of sub.
        using SegmentIndex index = run.ReopenIndex();
        string[] after = [.. RecordingRun.SegmentFiles(run.Root, SimulatedStream.StallMain).Select(file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))))];
        Assert.Equal(before, after);
        IReadOnlyList<DropRange> drops = index.Drops("stall", from, to);
        DropRange[] main = [.. drops.Where(drop => drop.Stream == StreamRole.Main)];
        Assert.True(main.Length >= 2, $"{main.Length} gaps of main\n{what}");
        Assert.All(main, drop =>
        {
            Assert.Equal(DropCause.Stall, drop.Cause);
            Assert.InRange((drop.End - drop.Start).TotalSeconds, 1.3, 1.8);
        });
        Assert.DoesNotContain(drops, drop => drop.Stream == StreamRole.Sub);
    }

    private static DateTimeOffset SegmentStart(string root, string file) =>
        SegmentPath.TryParse(Path.GetRelativePath(root, file), out SegmentId id)
            ? id.StartUtc
            : throw new InvalidOperationException($"{file} is not a segment path.");
}
