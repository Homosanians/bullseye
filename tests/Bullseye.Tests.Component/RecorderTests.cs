using System.Diagnostics;
using System.Text;
using System.Text.Json;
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
            // The gap opens when the camera stops and closes with the first keyframe of the new session:
            // the pause, and then at most the wait before the next connection attempt and one keyframe interval.
            Gap gap = Assert.Single(report.Gaps, g => g.CameraId == stream.Camera && g.Stream == stream.Role);
            Assert.True(gap.From >= pausing - TimeSpan.FromSeconds(1) && gap.From <= paused + TimeSpan.FromSeconds(1), $"{stream.Name}\n{what}");
            Assert.True(gap.To >= resuming && gap.To <= resumed + TimeSpan.FromSeconds(8), $"{stream.Name}\n{what}");
            Assert.True(gap.Length >= resuming - paused && gap.Length <= (resumed - pausing) + TimeSpan.FromSeconds(9), $"{stream.Name}\n{what}");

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
    public async Task The_host_process_killed_hard_leaves_files_that_read_up_to_their_last_whole_fragment()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bullseye-component", Guid.NewGuid().ToString("N"));
        string root = Path.Combine(directory, "recordings");
        Directory.CreateDirectory(directory);
        string configuration = Path.Combine(directory, "media.json");
        await File.WriteAllTextAsync(configuration, JsonSerializer.Serialize(new
        {
            volumeRoot = root,
            segmentSeconds = 5,
            cameras = SimulatedStream.Cameras(SimulatedStream.Three).Select(camera => new
            {
                id = camera.Id,
                streams = camera.Streams.Select(stream => new { role = stream.Role == StreamRole.Main ? "main" : "sub", address = stream.Address.OriginalString }),
            }),
        }));

        var output = new StringBuilder();
        DateTimeOffset killed;
        using (Process host = StartHost(configuration, output))
        {
            try
            {
                var waited = Stopwatch.StartNew();
                while (!SimulatedStream.Three.All(stream => RecordingRun.SegmentFiles(root, stream).Count > 0))
                {
                    Assert.False(host.HasExited, $"The host ended by itself with exit code {(host.HasExited ? host.ExitCode : 0)}.\n{Text(output)}");
                    Assert.True(waited.Elapsed < Soon, $"No segment file of every stream after {Soon.TotalSeconds:F0} s.\n{Text(output)}");
                    await Task.Delay(TimeSpan.FromMilliseconds(100));
                }

                await Task.Delay(TimeSpan.FromSeconds(15));
                Assert.False(host.HasExited, Text(output));
            }
            finally
            {
                // Not a shutdown: the process gets no chance to complete anything.
                killed = DateTimeOffset.UtcNow;
                host.Kill(entireProcessTree: true);
                await host.WaitForExitAsync().WaitAsync(Soon);
            }
        }

        try
        {
            string log = Text(output);
            GapReport report = GapScanner.Scan(root, Tolerance);
            string what = $"killed {killed:O}\n{RecordingRun.Describe(report)}\n{log}";
            results.WriteLine($"killed {killed:O}");
            results.WriteLine(RecordingRun.Describe(report));
            Assert.True(report.IsClean, what);
            Assert.DoesNotContain(" FAIL ", log, StringComparison.Ordinal);
            foreach (SimulatedStream stream in SimulatedStream.Three)
            {
                Assert.Contains($"{stream.Name}: ", log, StringComparison.Ordinal);
                List<string> files = RecordingRun.SegmentFiles(root, stream);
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
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static DateTimeOffset SegmentStart(string root, string file) =>
        SegmentPath.TryParse(Path.GetRelativePath(root, file), out SegmentId id)
            ? id.StartUtc
            : throw new InvalidOperationException($"{file} is not a segment path.");

    private static string Text(StringBuilder output)
    {
        lock (output)
        {
            return output.ToString();
        }
    }

    /// <summary>Starts the real media core process, built next to these tests, with its output collected.</summary>
    private static Process StartHost(string configuration, StringBuilder output)
    {
        string assembly = Path.Combine(AppContext.BaseDirectory, "Bullseye.Media.Host.dll");
        Assert.True(File.Exists(assembly), $"{assembly} is missing: the host is built with the tests.");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(configuration),
        };
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add(configuration);

        Process process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start.");
        void Collect(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is not null)
            {
                lock (output)
                {
                    output.AppendLine(line.Data);
                }
            }
        }

        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }
}
