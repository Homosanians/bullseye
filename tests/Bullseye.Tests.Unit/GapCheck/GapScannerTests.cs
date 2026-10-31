using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

public sealed class GapScannerTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gapcheck-" + Guid.NewGuid().ToString("N"));

    public GapScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>A segment of whole seconds: one fragment of 25 frames per second.</summary>
    private static byte[] Seconds(int count) =>
        Mp4Builder.Segment([.. Enumerable.Range(0, count).Select(i => ((ulong)i * 90_000, 25u))]);

    private string Write(string camera, StreamRole stream, DateTimeOffset start, byte[] content)
    {
        string relative = SegmentPath.For(new SegmentId(camera, stream, start));
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return relative;
    }

    [Fact]
    public void Back_to_back_segments_have_no_gaps()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(60), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal(2, report.Segments);
        Assert.Empty(report.Gaps);
        Assert.Empty(report.TruncatedFiles);
        Assert.Empty(report.UnreadableFiles);
    }

    [Fact]
    public void A_camera_left_out_of_the_scan_brings_neither_its_segments_nor_its_gaps()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("door", StreamRole.Main, T0, Seconds(10));
        Write("door", StreamRole.Main, T0.AddSeconds(30), Seconds(10));

        GapReport all = GapScanner.Scan(_root, Tolerance, expectedTo: T0.AddSeconds(60));
        GapReport gate = GapScanner.Scan(_root, Tolerance, expectedTo: T0.AddSeconds(60), includeCamera: camera => camera == "gate");

        Assert.Equal((3, 2), (all.Segments, all.Gaps.Count));
        Assert.Equal((1, true), (gate.Segments, gate.IsClean));
        Assert.Equal("gate", Assert.Single(gate.Coverage).CameraId);
    }

    [Fact]
    public void A_segment_that_starts_late_is_a_gap_with_exact_bounds()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(65), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Gap gap = Assert.Single(report.Gaps);
        Assert.Equal(new Gap("gate", StreamRole.Main, T0.AddSeconds(60), T0.AddSeconds(65)), gap);
        Assert.Equal(TimeSpan.FromSeconds(5), gap.Length);
    }

    [Fact]
    public void A_jump_in_decode_time_inside_a_file_is_a_gap()
    {
        Write("gate", StreamRole.Main, T0, Mp4Builder.Segment((0, 25), (90_000, 25), (270_000, 25)));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([new Gap("gate", StreamRole.Main, T0.AddSeconds(2), T0.AddSeconds(3))], report.Gaps);
    }

    [Fact]
    public void A_difference_within_the_tolerance_is_not_a_gap()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(60).AddMilliseconds(3), Seconds(60));

        Assert.Empty(GapScanner.Scan(_root, Tolerance).Gaps);
    }

    [Fact]
    public void A_file_cut_off_by_a_kill_is_reported_but_is_not_a_gap()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        byte[] cut = Seconds(60)[..^5];
        string name = Write("gate", StreamRole.Main, T0.AddSeconds(60), cut);

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([name], report.TruncatedFiles);
        Assert.Empty(report.Gaps);
        Assert.Equal(2, report.Segments);
    }

    [Fact]
    public void A_file_killed_before_its_first_fragment_is_truncated_not_unreadable()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        byte[] headerOnly = Mp4Builder.Concat(Mp4Builder.Moov(1, 90_000), Mp4Builder.Fragment(0, 25)[..10]);
        string name = Write("gate", StreamRole.Main, T0.AddSeconds(60), headerOnly);

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([name], report.TruncatedFiles);
        Assert.Empty(report.UnreadableFiles);
        Assert.Empty(report.Gaps);
        Assert.Equal(1, report.Segments);
    }

    [Fact]
    public void A_file_that_is_not_a_recording_is_unreadable_and_leaves_a_gap()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        string broken = Write("gate", StreamRole.Main, T0.AddSeconds(60), [1, 2, 3]);
        Write("gate", StreamRole.Main, T0.AddSeconds(120), Seconds(60));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([broken], report.UnreadableFiles);
        Assert.Equal([new Gap("gate", StreamRole.Main, T0.AddSeconds(60), T0.AddSeconds(120))], report.Gaps);
    }

    [Fact]
    public void A_file_outside_the_layout_is_unreadable()
    {
        File.WriteAllBytes(Path.Combine(_root, "stray.mp4"), Seconds(1));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal(["stray.mp4"], report.UnreadableFiles);
        Assert.Equal(0, report.Segments);
    }

    [Fact]
    public void A_partial_file_the_store_left_before_a_header_was_on_disk_is_not_looked_at()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        string partial = Path.Combine(_root, SegmentPath.For(new SegmentId("gate", StreamRole.Main, T0.AddSeconds(60)))) + ".part";
        File.WriteAllBytes(partial, [0, 0, 0]);

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.True(report.IsClean);
        Assert.Equal(1, report.Segments);
        Assert.Empty(report.TruncatedFiles);
    }

    [Fact]
    public void The_file_a_recorder_holds_open_for_writing_is_read_like_any_other()
    {
        string relative = Write("gate", StreamRole.Main, T0, Seconds(60));
        using var writer = new FileStream(Path.Combine(_root, relative), FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete);

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Empty(report.UnreadableFiles);
        Assert.Equal(1, report.Segments);
    }

    [Fact]
    public void Each_camera_and_stream_is_checked_on_its_own()
    {
        Write("gate", StreamRole.Main, T0, Seconds(60));
        Write("gate", StreamRole.Main, T0.AddSeconds(60), Seconds(60));
        Write("gate", StreamRole.Sub, T0, Seconds(60));
        Write("yard", StreamRole.Sub, T0.AddSeconds(30), Seconds(10));
        Write("yard", StreamRole.Sub, T0.AddSeconds(50), Seconds(10));

        GapReport report = GapScanner.Scan(_root, Tolerance);

        Assert.Equal([new Gap("yard", StreamRole.Sub, T0.AddSeconds(40), T0.AddSeconds(50))], report.Gaps);
        Assert.Equal(5, report.Segments);
    }
}
