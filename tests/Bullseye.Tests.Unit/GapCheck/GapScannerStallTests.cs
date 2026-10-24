using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Delivery;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

// One test here reads how much memory the whole process holds, which other tests running beside it would change.
[Collection(MeasuredAlone.Name)]
public sealed class GapScannerStallTests : IDisposable
{
    private const uint Fps25 = 3_600;
    private const uint Fps6 = 15_000;
    private const uint Fps2 = 45_000;
    private const uint Frame16Seconds = 1_440_000;

    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gapcheck-" + Guid.NewGuid().ToString("N"));

    public GapScannerStallTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static uint[] Repeat(uint duration, int count) => [.. Enumerable.Repeat(duration, count)];

    /// <summary>A segment with one fragment per entry, each starting where the previous one ended.</summary>
    private static byte[] Segment(params uint[][] fragments)
    {
        var parts = new List<byte[]> { Mp4Builder.Moov(1, 90_000) };
        ulong time = 0;
        foreach (uint[] durations in fragments)
        {
            parts.Add(Mp4Builder.FragmentWithDurations(time, durations));
            time += (ulong)durations.Sum(duration => (long)duration);
        }

        return Mp4Builder.Concat([.. parts]);
    }

    private void Write(DateTimeOffset start, byte[] content, string camera = "gate")
    {
        string path = Path.Combine(_root, SegmentPath.For(new SegmentId(camera, StreamRole.Main, start)));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    [Fact]
    public void A_single_long_frame_inside_a_25_fps_stream_is_a_stall()
    {
        // 10 s of one-second fragments; in the 4th the 11th frame lasts 0.4 s.
        uint[][] fragments = [.. Enumerable.Range(0, 10).Select(i => i == 3
            ? [.. Repeat(Fps25, 10), 36_000u, .. Repeat(Fps25, 13)]
            : Repeat(Fps25, 25))];
        Write(T0, Segment(fragments));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Stall stall = Assert.Single(report.Stalls);
        Assert.Equal("gate", stall.CameraId);
        Assert.Equal(StreamRole.Main, stall.Stream);
        Assert.Equal(T0.AddSeconds(3).AddSeconds(10 * 0.04), stall.Start);
        Assert.Equal(0.4, stall.Length.TotalSeconds, precision: 6);
        Assert.Equal(0.04, stall.TypicalInterval.TotalSeconds, precision: 6);
        Assert.True(report.IsClean);
    }

    [Fact]
    public void A_steady_six_fps_stream_has_no_stalls()
    {
        Write(T0, Segment([.. Enumerable.Range(0, 20).Select(_ => Repeat(Fps6, 6))]));

        Assert.Empty(GapScanner.Scan(_root, Tolerance).Stalls);
    }

    [Fact]
    public void A_steady_stream_of_one_frame_every_16_seconds_has_no_stalls()
    {
        Write(T0, Segment([.. Enumerable.Range(0, 10).Select(_ => Repeat(Frame16Seconds, 1))]));

        Assert.Empty(GapScanner.Scan(_root, Tolerance).Stalls);
    }

    [Fact]
    public void A_rate_that_changes_for_good_reports_only_the_first_slow_frames()
    {
        // 60 s at 25 fps, then 2 fps for good: four frames (two seconds) per fragment.
        uint[][] fast = [.. Enumerable.Range(0, 60).Select(_ => Repeat(Fps25, 25))];
        uint[][] slow = [.. Enumerable.Range(0, 40).Select(_ => Repeat(Fps2, 4))];
        Write(T0, Segment([.. fast, .. slow]));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal(
            [T0.AddSeconds(60), T0.AddSeconds(62)],
            report.Stalls.Select(stall => stall.Start));
        Assert.All(report.Stalls, stall => Assert.Equal(0.5, stall.Length.TotalSeconds, precision: 6));
    }

    [Fact]
    public void A_long_frame_after_the_new_pace_has_settled_is_a_stall_against_that_pace()
    {
        uint[][] fast = [.. Enumerable.Range(0, 60).Select(_ => Repeat(Fps25, 25))];
        uint[][] slow = [.. Enumerable.Range(0, 20).Select(_ => Repeat(Fps2, 4))];
        uint[] freeze = [Fps2, Fps2, 450_000, Fps2];
        Write(T0, Segment([.. fast, .. slow, freeze, .. slow]));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Stall last = report.Stalls[^1];
        Assert.Equal(3, report.Stalls.Count);
        Assert.Equal(5, last.Length.TotalSeconds, precision: 6);
        Assert.Equal(0.5, last.TypicalInterval.TotalSeconds, precision: 6);
    }

    [Fact]
    public void A_fragment_that_relies_on_its_default_duration_is_judged_by_that_duration()
    {
        byte[] content = Mp4Builder.Concat(
            [
                Mp4Builder.Moov(1, 90_000),
                .. Enumerable.Range(0, 10).Select(i => Mp4Builder.Fragment((ulong)i * 90_000, 25)),
                Mp4Builder.Fragment(900_000, 1, 45_000),
                Mp4Builder.Fragment(945_000, 25),
            ]);
        Write(T0, content);

        Stall stall = Assert.Single(GapScanner.Scan(_root, Tolerance).Stalls);

        Assert.Equal(T0.AddSeconds(10), stall.Start);
        Assert.Equal(0.5, stall.Length.TotalSeconds, precision: 6);
    }

    [Fact]
    public void A_frame_below_the_floor_is_not_a_stall_however_slow_the_stream_normally_runs()
    {
        // 0.2 s is five times the typical 0.04 s but under the default 250 ms floor.
        uint[][] fragments = [.. Enumerable.Range(0, 10).Select(i => i == 5
            ? [.. Repeat(Fps25, 24), 18_000u]
            : Repeat(Fps25, 25))];
        Write(T0, Segment(fragments));

        Assert.Empty(GapScanner.Scan(_root, Tolerance).Stalls);
        Stall stall = Assert.Single(GapScanner.Scan(_root, Tolerance, stallFloor: TimeSpan.FromMilliseconds(100)).Stalls);
        Assert.Equal(0.2, stall.Length.TotalSeconds, precision: 6);
    }

    [Fact]
    public void The_factor_decides_how_much_longer_than_typical_counts()
    {
        uint[][] fragments = [.. Enumerable.Range(0, 10).Select(i => i == 5
            ? [.. Repeat(Fps25, 24), 36_000u]
            : Repeat(Fps25, 25))];
        Write(T0, Segment(fragments));

        // 0.4 s is ten times typical.
        Assert.Single(GapScanner.Scan(_root, Tolerance, stallFactor: 9).Stalls);
        Assert.Empty(GapScanner.Scan(_root, Tolerance, stallFactor: 11).Stalls);
    }

    [Fact]
    public void The_typical_interval_comes_from_the_whole_stream_across_segments()
    {
        Write(T0, Segment([.. Enumerable.Range(0, 10).Select(_ => Repeat(Fps25, 25))]));
        Write(T0.AddSeconds(10), Segment([.. Enumerable.Range(0, 10).Select(i => i == 2
            ? [.. Repeat(Fps25, 24), 36_000u]
            : Repeat(Fps25, 25))]));

        Stall stall = Assert.Single(GapScanner.Scan(_root, Tolerance).Stalls);

        Assert.Equal(T0.AddSeconds(12).AddSeconds(24 * 0.04), stall.Start);
    }

    [Fact]
    public void Streams_are_judged_separately()
    {
        Write(T0, Segment([.. Enumerable.Range(0, 10).Select(_ => Repeat(Fps6, 6))]), camera: "yard");
        Write(T0, Segment([.. Enumerable.Range(0, 10).Select(i => i == 4
            ? [.. Repeat(Fps25, 24), 36_000u]
            : Repeat(Fps25, 25))]));

        Stall stall = Assert.Single(GapScanner.Scan(_root, Tolerance).Stalls);

        Assert.Equal("gate", stall.CameraId);
    }

    [Fact]
    public void A_freeze_that_repeats_in_every_fragment_is_reported_every_time()
    {
        uint[] freeze = [.. Repeat(Fps25, 10), 36_000u, .. Repeat(Fps25, 13)];
        Write(T0, Segment([.. Enumerable.Range(0, 30).Select(i => i is 5 or 6 or 7 ? freeze : Repeat(Fps25, 25))]));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal(3, report.Stalls.Count);
        Assert.All(report.Stalls, stall => Assert.Equal(0.04, stall.TypicalInterval.TotalSeconds, precision: 6));
    }

    [Fact]
    public void Growing_freezes_are_all_reported()
    {
        uint[] Freeze(uint length) => [.. Repeat(Fps25, 10), length, .. Repeat(Fps25, 13)];
        uint[][] fragments = [.. Enumerable.Range(0, 30).Select(i => i switch
        {
            5 => Freeze(90_000),
            6 => Freeze(162_000),
            7 => Freeze(288_000),
            _ => Repeat(Fps25, 25),
        })];
        Write(T0, Segment(fragments));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([1.0, 1.8, 3.2], report.Stalls.Select(stall => Math.Round(stall.Length.TotalSeconds, 3)));
    }

    [Fact]
    public void The_typical_pace_comes_back_down_when_the_camera_returns_to_its_old_rate()
    {
        // 25 fps, 2 fps for a while (adopted as the pace), then 25 fps again with one 0.4 s freeze at the end.
        uint[][] fast = [.. Enumerable.Range(0, 60).Select(_ => Repeat(Fps25, 25))];
        uint[][] slow = [.. Enumerable.Range(0, 20).Select(_ => Repeat(Fps2, 4))];
        uint[][] back = [.. Enumerable.Range(0, 60).Select(i => i == 40
            ? [.. Repeat(Fps25, 10), 36_000u, .. Repeat(Fps25, 13)]
            : Repeat(Fps25, 25))];
        Write(T0, Segment([.. fast, .. slow, .. back]));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal(3, report.Stalls.Count);
        Stall last = report.Stalls[^1];
        Assert.Equal(0.4, last.Length.TotalSeconds, precision: 6);
        Assert.Equal(0.04, last.TypicalInterval.TotalSeconds, precision: 6);
    }

    [Fact]
    public void A_month_of_one_second_fragments_is_scanned_in_a_small_state()
    {
        // 30 days of fragments in one file would be 2.6 million; 20 000 stand in, with a freeze every thousandth.
        uint[] freeze = [.. Repeat(Fps25, 10), 36_000u, .. Repeat(Fps25, 13)];
        Write(T0, Segment([.. Enumerable.Range(0, 20_000).Select(i => i % 1000 == 500 ? freeze : Repeat(Fps25, 25))]));

        // What this thread allocates during the scan, which runs on it from start to end: other tests that run
        // beside this one allocate on their own threads and do not show in the figure.
        long before = GC.GetAllocatedBytesForCurrentThread();
        GapReport report = GapScanner.Scan(_root, Tolerance);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        const long Budget = 32L * 1024 * 1024; // measured: 18.6 MB, the same every run
        Assert.Equal(20, report.Stalls.Count);
        Assert.True(allocated < Budget, $"{allocated} bytes allocated");
    }

    [Fact]
    public void The_summary_line_keeps_its_old_text_and_ends_with_the_stalls()
    {
        var report = new GapReport(3, [], [], [], [], [])
        {
            Stalls = [new Stall("gate", StreamRole.Main, T0, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(40))],
        };

        Assert.Equal("3 segments, 0 gaps, 0 overlaps, 0 truncated, 0 unreadable, 1 stalls", report.Summary());
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_invalid_factor_is_refused(double factor)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GapScanner.Scan(_root, Tolerance, stallFactor: factor));
    }

    [Fact]
    public void A_negative_floor_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => GapScanner.Scan(_root, Tolerance, stallFloor: TimeSpan.FromMilliseconds(-1)));
    }
}
