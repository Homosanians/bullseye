using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

public sealed class GapScannerCoverageTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gapcheck-" + Guid.NewGuid().ToString("N"));

    public GapScannerCoverageTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Seconds(int count) =>
        Mp4Builder.Segment([.. Enumerable.Range(0, count).Select(i => ((ulong)i * 90_000, 25u))]);

    private void Write(string camera, StreamRole stream, DateTimeOffset start, byte[] content)
    {
        string path = Path.Combine(_root, SegmentPath.For(new SegmentId(camera, stream, start)));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    [Fact]
    public void Coverage_gives_each_streams_first_start_and_last_end()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(60), Seconds(30));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([new Coverage("gate", StreamRole.Main, T0, T0.AddSeconds(90))], report.Coverage);
        Assert.True(report.IsClean);
    }

    [Fact]
    public void A_recorder_that_stopped_early_fails_when_the_expected_end_is_given()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));

        GapReport withoutRange = GapScanner.Scan(_root, Tolerance);
        GapReport withRange = GapScanner.Scan(_root, Tolerance, expectedFrom: T0, expectedTo: T0.AddHours(24));

        Assert.Empty(withoutRange.Gaps);
        Assert.Equal([new Gap("gate", StreamRole.Main, T0.AddSeconds(60), T0.AddHours(24))], withRange.Gaps);
        Assert.False(withRange.IsClean);
    }

    [Fact]
    public void A_stream_that_started_late_fails_when_the_expected_start_is_given()
    {
        Write("gate", StreamRole.Main, T0.AddSeconds(30), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance, expectedFrom: T0, expectedTo: T0.AddSeconds(90));

        Assert.Equal([new Gap("gate", StreamRole.Main, T0, T0.AddSeconds(30))], report.Gaps);
    }

    [Fact]
    public void A_segment_that_starts_before_the_previous_one_ended_is_an_overlap()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(58), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([new Overlap("gate", StreamRole.Main, T0.AddSeconds(58), T0.AddSeconds(60))], report.Overlaps);
        Assert.Empty(report.Gaps);
        Assert.False(report.IsClean);
    }

    [Fact]
    public void A_short_overlapping_segment_does_not_cause_a_false_gap_after_it()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(10), Seconds(5));
        Write("gate", StreamRole.Main, T0.AddSeconds(60), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Empty(report.Gaps);
        Assert.Single(report.Overlaps);
    }

    [Fact]
    public void Decode_time_stepping_backward_inside_a_file_is_an_overlap()
    {
        Write("gate", StreamRole.Main, T0, Mp4Builder.Segment((0, 25), (90_000, 25), (45_000, 25)));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([new Overlap("gate", StreamRole.Main, T0.AddSeconds(0.5), T0.AddSeconds(2))], report.Overlaps);
    }
}
