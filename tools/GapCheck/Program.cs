using System.Globalization;
using Bullseye.Tools.GapCheck;

// Exit codes: 0 = no gaps, 1 = gaps or unreadable files found, 2 = bad arguments.
if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("usage: gapcheck <recordings-root> [tolerance-ms]");
    return 2;
}

string root = args[0];
if (!Directory.Exists(root))
{
    Console.Error.WriteLine($"not a directory: {root}");
    return 2;
}

double toleranceMs = 5;
if (args.Length == 2
    && (!double.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out toleranceMs) || toleranceMs < 0))
{
    Console.Error.WriteLine($"not a tolerance in milliseconds: {args[1]}");
    return 2;
}

GapReport report = GapScanner.Scan(root, TimeSpan.FromMilliseconds(toleranceMs));
CultureInfo inv = CultureInfo.InvariantCulture;

foreach (Gap gap in report.Gaps)
{
    string stream = gap.Stream.ToString().ToLowerInvariant();
    Console.WriteLine(string.Create(
        inv,
        $"GAP {gap.CameraId}/{stream} {gap.From:yyyy-MM-ddTHH:mm:ss.fffZ} -> {gap.To:yyyy-MM-ddTHH:mm:ss.fffZ} ({gap.Length.TotalSeconds:F3} s)"));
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
    $"{report.Segments} segments, {report.Gaps.Count} gaps, {report.TruncatedFiles.Count} truncated, {report.UnreadableFiles.Count} unreadable"));

return report.Gaps.Count == 0 && report.UnreadableFiles.Count == 0 ? 0 : 1;
