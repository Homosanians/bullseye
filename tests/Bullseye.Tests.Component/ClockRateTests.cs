using System.Diagnostics;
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
    private static readonly TimeSpan FirstWindow = TimeSpan.FromSeconds(200);
    private static readonly TimeSpan Measured = TimeSpan.FromSeconds(75);

    /// <summary>How long a busy machine may take to find the rate; an idle one takes about 140 s.</summary>
    private static readonly TimeSpan DetectionLimit = TimeSpan.FromSeconds(420);

    /// <summary>After the switch: the rate in use settles, and segments that straddle the switch are not measured.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    private static SimulatedStream Stream(string name) => new(name, StreamRole.Main, $"{name}/main", "hevc", 1280, 720, Silence: TimeSpan.FromSeconds(20));

    [SimulatorTheory]
    [InlineData("slow")]
    [InlineData("fast")]
    public async Task A_camera_with_a_clock_at_the_wrong_rate_records_real_time_with_real_sample_durations_after_the_first_window(string name)
    {
        SimulatedStream stream = Stream(name);
        await using RecordingRun run = RecordingRun.Start([stream], TimeSpan.FromSeconds(10));
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);

        // The rate is found after the first two or three minutes, longer on a busy machine (the receiver's lateness is noise
        // to the fit): wait for it, and keep what the fit said on the way for the failure message.
        var trace = new List<string>();
        var waited = Stopwatch.StartNew();
        while (pipeline.ClockCorrection.Mode != ClockCorrectionMode.RateCorrected && waited.Elapsed < DetectionLimit)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            trace.Add(string.Create(CultureInfo.InvariantCulture, $"{waited.Elapsed.TotalSeconds:F0} s: {pipeline.ClockCorrection.Mode}, fit {pipeline.ClockFit}"));
        }

        string what = string.Join("\n", trace) + "\n" + run.Log;
        Assert.True(pipeline.ClockCorrection.Mode == ClockCorrectionMode.RateCorrected, $"Not detected in {DetectionLimit.TotalSeconds} s.\n{what}");
        DateTimeOffset switchedAt = run.Now;
        results.WriteLine($"{name}: detected after {waited.Elapsed.TotalSeconds:F0} s");
        double expected = name == "slow" ? 0.5 : 2.0;
        Assert.InRange(pipeline.ClockCorrection.MediaRate, expected * 0.9, expected * 1.1);

        // Settle (the rate in use follows the fit slowly) and then measure.
        await run.UntilMoreFramesAsync((int)((Settle + Measured).TotalSeconds * 25), "the settling and the measured stretch of video");
        DateTimeOffset through = run.ReceivedThrough;
        Assert.True(await run.Core.StopAsync(), run.Log);

        // The files hold at most the one documented switch. A slow clock leaves one gap (the first window was stamped at
        // half speed, so it covers half its real time), near the start. A fast clock leaves no gap and no overlap, ever:
        // the time goes on from where it stood, ahead of the clock, and is brought back to it slowly. After the switch the
        // footage is continuous.
        GapReport report = GapScanner.Scan(run.Root, Tolerance);
        results.WriteLine(RecordingRun.Describe(report));
        Assert.Empty(report.TruncatedFiles);
        Assert.Empty(report.UnreadableFiles);
        Assert.Empty(report.Overlaps);
        Coverage covered = Assert.Single(report.Coverage);
        if (name == "slow")
        {
            Assert.True(report.Gaps.Count <= 1, RecordingRun.Describe(report));
            Assert.All(report.Gaps, gap => Assert.True(gap.From - covered.From < DetectionLimit + FirstWindow, RecordingRun.Describe(report)));
            Assert.InRange((covered.To - through).TotalSeconds, -3, 3);
        }
        else
        {
            Assert.Empty(report.Gaps);

            // Ahead of the clock by what the first stretch was stamped ahead, less what the catch-up has taken back.
            Assert.InRange((covered.To - through).TotalSeconds, -3, 600);
        }

        // The rate in use is measured to within a few percent on an idle machine (the unit tests hold it to 3 %) and to about 10 %
        // on a busy one, where the receiver holds frames back for seconds; the fast clock's footage is also catching up with
        // the clock at 10 %, which makes its frames last that much shorter (it plays 10 % fast until it has caught up).
        double tolerance = 1.10;
        double low = name == "fast" ? 0.78 : 0.90;

        // The sample durations in the files: the real spacing of 25 frames a second (40 ms), within the tolerance above, in the segments
        // written after the correction began (the last ones; every file but the one still open).
        List<string> files = RecordingRun.SegmentFiles(run.Root, stream);
        Assert.True(files.Count >= 6, $"{files.Count} segments\n{run.Log}");
        int checkedFragments = 0;
        // Judged by when a file was finished, not by its name: a fast clock stamped its first stretch ahead of the clock, so
        // files from before the switch carry start times in the future.
        foreach (string file in files.SkipLast(1).Where(file => File.GetLastWriteTimeUtc(file) >= switchedAt.UtcDateTime + Settle))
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
                Assert.True(seconds >= 0.04 * low && seconds <= 0.04 * tolerance, $"common sample {seconds} s in fragment {i} of {file}\n{what}");

                // Not just the usual one: the fragment as a whole lasts 40 ms a sample, and no sample is stretched.
                double perSample = scan.Fragments[i].Duration / (double)MediaTime.ClockRate / scan.Fragments[i].SampleCount;
                Assert.True(perSample >= 0.04 * low && perSample <= 0.04 * tolerance, $"mean sample {perSample} s in fragment {i} of {file} (switched at {switchedAt:O})\n{what}");
                Assert.True(scan.SampleStats[i].LongestDuration < MediaTime.ClockRate / 2, $"a sample of {scan.SampleStats[i].LongestDuration} ticks in {file}");
                checkedFragments++;
            }
        }

        Assert.True(checkedFragments >= 3, $"{checkedFragments} fragments checked\n{what}");
        Assert.Contains("timestamps are corrected", run.Log, StringComparison.Ordinal);
        results.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: rate {pipeline.ClockCorrection.MediaRate:0.000}, {checkedFragments} fragments checked"));
    }

    [SimulatorFact]
    public async Task A_camera_with_the_right_clock_is_never_corrected()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.Cam2Main], TimeSpan.FromSeconds(10));
        await run.UntilAsync(r => r.Core.Streams.All(RecordingRun.HasFrames), TimeSpan.FromSeconds(30), "the first frame");

        await run.UntilMoreFramesAsync((int)(FirstWindow.TotalSeconds * 25), "the first window of video, in which the rate would be found");

        Assert.False(Assert.Single(run.Core.Streams).ClockCorrection.IsActive, run.Log);
        Assert.DoesNotContain("timestamps are corrected", run.Log, StringComparison.Ordinal);
        Assert.True(await run.Core.StopAsync(), run.Log);
    }
}
