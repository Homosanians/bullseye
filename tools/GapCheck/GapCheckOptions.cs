using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Bullseye.Tools.GapCheck;

/// <summary>The parsed command line of gapcheck.</summary>
public sealed record GapCheckOptions(
    string Root,
    TimeSpan Tolerance,
    DateTimeOffset? From,
    DateTimeOffset? To,
    double StallFactor,
    TimeSpan StallFloor,
    bool FailOnStalls,
    int MaxStallBuckets = GapCheckOptions.DefaultMaxStallBuckets,
    int MaxStallEvents = GapCheckOptions.DefaultMaxStallEvents)
{
    /// <summary>The cameras <c>--skip-camera</c> leaves out of the scan, by id.</summary>
    public IReadOnlyList<string> SkippedCameras { get; init; } = [];

    public const int DefaultMaxStallBuckets = 4096;
    public const int DefaultMaxStallEvents = 100_000;

    public const double DefaultStallFactor = 4;

    public static readonly TimeSpan DefaultStallFloor = TimeSpan.FromMilliseconds(250);

    private const double MaxMilliseconds = 86_400_000;
    private const double MaxStallFactor = 10_000;

    public static bool TryParse(string[] args, [NotNullWhen(true)] out GapCheckOptions? options, out string error)
    {
        ArgumentNullException.ThrowIfNull(args);

        CultureInfo inv = CultureInfo.InvariantCulture;
        string? root = null;
        double toleranceMs = 5;
        double stallFactor = DefaultStallFactor;
        double stallFloorMs = DefaultStallFloor.TotalMilliseconds;
        bool failOnStalls = false;
        int maxBuckets = DefaultMaxStallBuckets;
        int maxEvents = DefaultMaxStallEvents;
        DateTimeOffset? from = null;
        DateTimeOffset? to = null;
        var skipped = new List<string>();
        options = null;
        error = "";

        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            string? value = i + 1 < args.Length ? args[i + 1] : null;
            switch (argument)
            {
                case "--tolerance-ms":
                    if (!TryMilliseconds(value, out toleranceMs))
                    {
                        error = $"not a tolerance in milliseconds: {value}";
                        return false;
                    }

                    i++;
                    break;
                case "--stall-floor-ms":
                    if (!TryMilliseconds(value, out stallFloorMs))
                    {
                        error = $"--stall-floor-ms: not a number of milliseconds from 0 to 86400000: {value}";
                        return false;
                    }

                    i++;
                    break;
                case "--stall-factor":
                    if (!double.TryParse(value, NumberStyles.Float, inv, out stallFactor)
                        || !double.IsFinite(stallFactor)
                        || stallFactor is < 1 or > MaxStallFactor)
                    {
                        error = $"--stall-factor: not a number from 1 to 10000: {value}";
                        return false;
                    }

                    i++;
                    break;
                case "--max-stall-buckets" or "--max-stall-events":
                    // A testing aid: the bounds on what stall detection remembers per stream.
                    if (!int.TryParse(value, NumberStyles.None, inv, out int bound) || bound < 1)
                    {
                        error = $"{argument}: not a positive whole number: {value}";
                        return false;
                    }

                    if (argument == "--max-stall-buckets")
                    {
                        maxBuckets = bound;
                    }
                    else
                    {
                        maxEvents = bound;
                    }

                    i++;
                    break;
                case "--skip-camera":
                    if (string.IsNullOrEmpty(value) || value.StartsWith("--", StringComparison.Ordinal))
                    {
                        error = "--skip-camera: no camera id given";
                        return false;
                    }

                    skipped.Add(value);
                    i++;
                    break;
                case "--fail-on-stalls":
                    failOnStalls = true;
                    break;
                case "--from" or "--to":
                    if (!DateTimeOffset.TryParse(value, inv, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset time))
                    {
                        error = $"not a time: {value}";
                        return false;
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
                        error = $"unexpected argument: {argument}";
                        return false;
                    }

                    root = argument;
                    break;
            }
        }

        if (root is null)
        {
            error = "no recordings root given";
            return false;
        }

        options = new GapCheckOptions(
            root,
            TimeSpan.FromMilliseconds(toleranceMs),
            from,
            to,
            stallFactor,
            TimeSpan.FromMilliseconds(stallFloorMs),
            failOnStalls,
            maxBuckets,
            maxEvents)
        {
            SkippedCameras = skipped,
        };
        return true;

        static bool TryMilliseconds(string? text, out double milliseconds) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out milliseconds)
            && double.IsFinite(milliseconds)
            && milliseconds is >= 0 and <= MaxMilliseconds;
    }
}
