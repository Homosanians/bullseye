using System.Globalization;
using Bullseye.Tools.GapCheck;

// Exit codes: 0 = clean, 1 = gaps, overlaps or unreadable files found, 2 = bad arguments.
const string Usage = """
    usage: gapcheck <recordings-root> [--tolerance-ms N] [--from UTC] [--to UTC]
      --tolerance-ms N   differences up to N milliseconds are ignored (default 5)
      --from UTC         every stream must start by this time, e.g. 2026-10-12T08:00:00Z
      --to UTC           every stream must reach this time
    Without --from and --to, a recorder that stopped early still reports no gaps.
    The segment being written right now always shows as TRUNCATED; that is not an error.
    """;

string? root = null;
double toleranceMs = 5;
DateTimeOffset? from = null;
DateTimeOffset? to = null;
CultureInfo inv = CultureInfo.InvariantCulture;

for (int i = 0; i < args.Length; i++)
{
    string argument = args[i];
    string? value = i + 1 < args.Length ? args[i + 1] : null;
    switch (argument)
    {
        case "--tolerance-ms":
            if (!double.TryParse(value, NumberStyles.Float, inv, out toleranceMs) || !double.IsFinite(toleranceMs) || toleranceMs is < 0 or > 86_400_000)
            {
                return Fail($"not a tolerance in milliseconds: {value}");
            }

            i++;
            break;
        case "--from" or "--to":
            if (!DateTimeOffset.TryParse(value, inv, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset time))
            {
                return Fail($"not a time: {value}");
            }

            if (argument == "--from")
            {
                from = time;
            }
            else
            {
                to = time;
            }

            i++;
            break;
        default:
            if (root is not null || argument.StartsWith("--", StringComparison.Ordinal))
            {
                return Fail($"unexpected argument: {argument}");
            }

            root = argument;
            break;
    }
}

if (root is null)
{
    return Fail("no recordings root given");
}

if (!Directory.Exists(root))
{
    return Fail($"not a directory: {root}");
}

GapReport report = GapScanner.Scan(root, TimeSpan.FromMilliseconds(toleranceMs), from, to);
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

foreach (string file in report.TruncatedFiles)
{
    Console.WriteLine($"TRUNCATED {file}");
}

foreach (string file in report.UnreadableFiles)
{
    Console.WriteLine($"UNREADABLE {file}");
}

Console.WriteLine(string.Create(
    inv,
    $"{report.Segments} segments, {report.Gaps.Count} gaps, {report.Overlaps.Count} overlaps, {report.TruncatedFiles.Count} truncated, {report.UnreadableFiles.Count} unreadable"));

return report.IsClean ? 0 : 1;

static string Name(Bullseye.Media.Domain.StreamRole stream) => stream == Bullseye.Media.Domain.StreamRole.Main ? "main" : "sub";

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine(Usage);
    return 2;
}
