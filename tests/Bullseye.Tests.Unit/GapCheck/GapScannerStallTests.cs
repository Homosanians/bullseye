using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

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
