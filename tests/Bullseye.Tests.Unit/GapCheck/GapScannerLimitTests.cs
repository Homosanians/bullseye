using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

public sealed class GapScannerLimitTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "gapcheck-" + Guid.NewGuid().ToString("N"));

    public GapScannerLimitTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Segment(IEnumerable<uint[]> fragments)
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

    private void Write(string camera, byte[] content)
    {
        string path = Path.Combine(_root, SegmentPath.For(new SegmentId(camera, StreamRole.Main, T0)));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    [Fact]
    public void A_stream_that_reaches_the_event_limit_is_named_in_the_report()
    {
        // Every other fragment has a 0.5 s frame among 25 fps ones: an event each.
        uint[] freeze = [.. Enumerable.Repeat(3_600u, 10), 45_000u, .. Enumerable.Repeat(3_600u, 13)];
        uint[] steady = [.. Enumerable.Repeat(3_600u, 25)];
        Write("gate", Segment(Enumerable.Range(0, 40).Select(i => i % 2 == 1 ? freeze : steady)));
        Write("yard", Segment(Enumerable.Range(0, 40).Select(_ => steady)));

        GapReport report = GapScanner.Scan(_root, Tolerance, maxStallEvents: 5);

        StallLimit limit = Assert.Single(report.StallLimits);
        Assert.Equal(new StallLimit("gate", StreamRole.Main), limit);
        Assert.Equal(4, report.Stalls.Count);
    }

    [Fact]
    public void A_stream_that_reaches_the_histogram_limit_is_named_in_the_report()
    {
        uint[] varied = [.. Enumerable.Range(0, 50).Select(i => 3_000u + (uint)i * 100)];
        Write("gate", Segment([varied, varied]));

        GapReport report = GapScanner.Scan(_root, Tolerance, maxStallBuckets: 10);

        Assert.Equal(new StallLimit("gate", StreamRole.Main), Assert.Single(report.StallLimits));
    }

    [Fact]
    public void A_stream_within_its_limits_is_not_named()
    {
        uint[] steady = [.. Enumerable.Repeat(3_600u, 25)];
        Write("gate", Segment(Enumerable.Range(0, 40).Select(_ => steady)));

        Assert.Empty(GapScanner.Scan(_root, Tolerance).StallLimits);
    }

    [Fact]
    public void The_exit_code_is_1_for_growing_freezes_only_with_fail_on_stalls()
    {
        uint[] Freeze(uint length) => [.. Enumerable.Repeat(3_600u, 10), length, .. Enumerable.Repeat(3_600u, 13)];
        uint[] steady = [.. Enumerable.Repeat(3_600u, 25)];
        Write("gate", Segment(Enumerable.Range(0, 30).Select(i => i switch
        {
            5 => Freeze(90_000),
            6 => Freeze(162_000),
            7 => Freeze(288_000),
            _ => steady,
        })));

        (int plain, string plainOutput) = RunGapCheck(_root);
        (int strict, string strictOutput) = RunGapCheck(_root, "--fail-on-stalls");

        Assert.Equal(0, plain);
        Assert.Equal(1, strict);
        Assert.Contains("STALL gate/main", strictOutput, StringComparison.Ordinal);
        Assert.EndsWith("3 stalls", strictOutput.TrimEnd(), StringComparison.Ordinal);
        Assert.Equal(plainOutput, strictOutput);
    }

    [Fact]
    public void The_program_prints_one_note_line_per_stream_that_reached_a_limit()
    {
        uint[] freeze = [.. Enumerable.Repeat(3_600u, 10), 45_000u, .. Enumerable.Repeat(3_600u, 13)];
        uint[] steady = [.. Enumerable.Repeat(3_600u, 25)];
        Write("gate", Segment(Enumerable.Range(0, 40).Select(i => i % 2 == 1 ? freeze : steady)));

        (_, string output) = RunGapCheck(_root, "--max-stall-events", "5");

        Assert.Contains("NOTE stall detection reached its limit for gate/main", output, StringComparison.Ordinal);
        Assert.Equal(1, output.Split('\n').Count(line => line.StartsWith("NOTE ", StringComparison.Ordinal)));
        Assert.Contains("0 unreadable, 4 stalls", output, StringComparison.Ordinal);
    }

    /// <summary>Runs the built gapcheck program, because its exit code and output are what operators see.</summary>
    private static (int ExitCode, string Output) RunGapCheck(params string[] arguments)
    {
        string dll = Path.Combine(AppContext.BaseDirectory, "gapcheck.dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(dll);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
