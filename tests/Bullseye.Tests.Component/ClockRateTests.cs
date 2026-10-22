using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Tools.GapCheck;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Cameras whose media clock runs at the wrong rate (Task 69): slow/main stamps 25 frames a second as if time ran at
/// half speed, fast/main at double. After the first window (about 70 s, in which the rate is measured) a minute of
/// real time must be a minute of footage, and the written files must hold the real frame spacing in their sample
/// durations, which is what the browser plays by.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class ClockRateTests(ITestOutputHelper results)
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FirstWindow = TimeSpan.FromSeconds(110);
    private static readonly TimeSpan Measured = TimeSpan.FromSeconds(75);

    private static SimulatedStream Stream(string name) => new(name, StreamRole.Main, $"{name}/main", "hevc", 1280, 720, Silence: TimeSpan.FromSeconds(20));

    [SimulatorTheory]
    [InlineData("slow")]
    [InlineData("fast")]
    public async Task A_camera_with_a_clock_at_the_wrong_rate_records_real_time_with_real_sample_durations_after_the_first_window(string name)
    {
        SimulatedStream stream = Stream(name);
        await using RecordingRun run = RecordingRun.Start([stream], TimeSpan.FromSeconds(10));
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");

        // The rate is found in the first minute or so and the footage switches to real time at a keyframe.
        await Task.Delay(FirstWindow);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        Assert.Equal(ClockCorrectionMode.RateCorrected, pipeline.ClockCorrection.Mode);
        double expected = name == "slow" ? 0.5 : 2.0;
        Assert.InRange(pipeline.ClockCorrection.MediaRate, expected * 0.97, expected * 1.03);

        DateTimeOffset from = run.ReceivedThrough;
        await Task.Delay(Measured);
        DateTimeOffset to = run.ReceivedThrough - Slack;
        Assert.True(await run.Core.StopAsync(), run.Log);

        // Continuous footage, with correct wall times, for the whole of the measured stretch.
        GapReport report = GapScanner.Scan(run.Root, Tolerance, from, to);
        results.WriteLine(RecordingRun.Describe(report));
        Assert.True(report.IsClean, RecordingRun.Describe(report) + "\n" + run.Log);
        Assert.Empty(report.TruncatedFiles);
        Assert.InRange((to - from).TotalSeconds, Measured.TotalSeconds * 0.9, Measured.TotalSeconds * 1.1);

        // The sample durations in the files: the real spacing of 25 frames a second (40 ms), within 5 %, in the segments
        // written after the correction began (the last ones; every file but the one still open).
        List<string> files = RecordingRun.SegmentFiles(run.Root, stream);
        Assert.True(files.Count >= 6, $"{files.Count} segments\n{run.Log}");
        int checkedFragments = 0;
        foreach (string file in files.TakeLast(4).SkipLast(1))
        {
            using FileStream whole = File.OpenRead(file);
            FragmentScan scan = FragmentReader.Read(whole);
            for (int i = 0; i < scan.Fragments.Count; i++)
            {
                uint track = scan.Fragments[i].TrackId;
                if (scan.Timescales[track] != MediaTime.ClockRate)
                {
                    continue;
                }

                DurationCount common = scan.SampleStats[i].DurationCounts.MaxBy(count => count.Count);
                double seconds = common.Duration / (double)MediaTime.ClockRate;
                Assert.InRange(seconds, 0.04 * 0.95, 0.04 * 1.05);

                // Not just the usual one: the fragment as a whole lasts 40 ms a sample, and no sample is stretched.
                double perSample = scan.Fragments[i].Duration / (double)MediaTime.ClockRate / scan.Fragments[i].SampleCount;
                Assert.InRange(perSample, 0.04 * 0.95, 0.04 * 1.05);
                Assert.True(scan.SampleStats[i].LongestDuration < MediaTime.ClockRate / 2, $"a sample of {scan.SampleStats[i].LongestDuration} ticks in {file}");
                checkedFragments++;
            }
        }

        Assert.True(checkedFragments >= 3, $"{checkedFragments} fragments checked\n{run.Log}");
        Assert.Contains("timestamps are corrected", run.Log, StringComparison.Ordinal);
        results.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: rate {pipeline.ClockCorrection.MediaRate:0.000}, {checkedFragments} fragments checked"));
    }

    [SimulatorFact]
    public async Task A_camera_with_the_right_clock_is_never_corrected()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.Cam2Main], TimeSpan.FromSeconds(10));
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");

        await Task.Delay(FirstWindow);

        Assert.False(Assert.Single(run.Core.Streams).ClockCorrection.IsActive, run.Log);
        Assert.DoesNotContain("timestamps are corrected", run.Log, StringComparison.Ordinal);
        Assert.True(await run.Core.StopAsync(), run.Log);
    }
}
