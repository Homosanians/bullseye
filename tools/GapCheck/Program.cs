using System.Globalization;
using Bullseye.Tools.GapCheck;

// Exit codes: 0 = clean, 1 = gaps, overlaps or unreadable files found (or stalls, with --fail-on-stalls), 2 = bad arguments.
const string Usage = """
    usage: gapcheck <recordings-root> [--tolerance-ms N] [--from UTC] [--to UTC]
                    [--stall-factor F] [--stall-floor-ms N] [--fail-on-stalls] [--skip-camera ID]...
      --tolerance-ms N   differences up to N milliseconds are ignored (default 5)
      --from UTC         every stream must start by this time, e.g. 2026-10-12T08:00:00Z
      --to UTC           every stream must reach this time
      --stall-factor F   a sample longer than F times the stream's typical frame interval is a STALL (default 4)
      --stall-floor-ms N ...and longer than N milliseconds (default 250)
      --fail-on-stalls   exit 1 when stalls are found; by default they are only reported
      --skip-camera ID   leave this camera's footage out of the scan; may be given more than once
      --max-stall-buckets N  most distinct sample durations remembered per stream (default 4096)
      --max-stall-events N   most fragments of interest remembered per stream (default 100000)
                         Both are for tests; a stream that reaches one is named in a NOTE line.
    Without --from and --to, a recorder that stopped early still reports no gaps.
    The segment being written right now may show as TRUNCATED; that is not an error.
    """;

CultureInfo inv = CultureInfo.InvariantCulture;

if (!GapCheckOptions.TryParse(args, out GapCheckOptions? options, out string problem))
{
    return Fail(problem);
}

if (!Directory.Exists(options.Root))
{
    return Fail($"not a directory: {options.Root}");
}

HashSet<string> skipped = [.. options.SkippedCameras];
GapReport report = GapScanner.Scan(
    options.Root,
    options.Tolerance,
    options.From,
    options.To,
    options.StallFactor,
    options.StallFloor,
    options.MaxStallBuckets,
    options.MaxStallEvents,
    skipped.Count == 0 ? null : camera => !skipped.Contains(camera));
const string Stamp = "yyyy-MM-ddTHH:mm:ss.fffZ";

foreach (Coverage stream in report.Coverage)
{
    Console.WriteLine(string.Create(
        inv,
        $"COVERS {stream.CameraId}/{Name(stream.Stream)} {stream.From.ToString(Stamp, inv)} -> {stream.To.ToString(Stamp, inv)}"));
}

foreach (Gap gap in report.Gaps)
{
    Console.WriteLine(string.Create(
        inv,
        $"GAP {gap.CameraId}/{Name(gap.Stream)} {gap.From.ToString(Stamp, inv)} -> {gap.To.ToString(Stamp, inv)} ({gap.Length.TotalSeconds:F3} s)"));
}

foreach (Overlap overlap in report.Overlaps)
{
    Console.WriteLine(string.Create(
        inv,
        $"OVERLAP {overlap.CameraId}/{Name(overlap.Stream)} {overlap.From.ToString(Stamp, inv)} -> {overlap.To.ToString(Stamp, inv)} ({overlap.Length.TotalSeconds:F3} s)"));
}

foreach (Stall stall in report.Stalls)
{
    Console.WriteLine(string.Create(
        inv,
        $"STALL {stall.CameraId}/{Name(stall.Stream)} {stall.Start.ToString(Stamp, inv)} ({stall.Length.TotalSeconds:F3} s, typical interval {stall.TypicalInterval.TotalMilliseconds:F0} ms)"));
}

foreach (string file in report.TruncatedFiles)
{
    Console.WriteLine($"TRUNCATED {file}");
}

foreach (string file in report.UnreadableFiles)
{
    Console.WriteLine($"UNREADABLE {file}");
}

foreach (StallLimit limit in report.StallLimits)
{
    Console.WriteLine($"NOTE stall detection reached its limit for {limit.CameraId}/{Name(limit.Stream)}; its stalls may be incomplete");
}

Console.WriteLine(report.Summary());

return report.IsClean && !(options.FailOnStalls && report.Stalls.Count > 0) ? 0 : 1;

static string Name(Bullseye.Media.Domain.StreamRole stream) => stream == Bullseye.Media.Domain.StreamRole.Main ? "main" : "sub";

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine(Usage);
    return 2;
}
