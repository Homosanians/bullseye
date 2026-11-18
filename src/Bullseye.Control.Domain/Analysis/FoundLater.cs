using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// Detections found later (<c>detection.recheck_skipped</c>): a second look at frames the detector had no time for found an object no track
/// of the camera accounts for. It is a detection like any other, with its true times, and its event says so in its data. It was never live: it tells no one, fires no
/// rule, starts no autotrack, and protects no footage. Pure.
/// </summary>
public static class FoundLater
{
    /// <summary>The event data fact that marks it, with the value <see cref="Yes"/>.</summary>
    public const string Data = "foundLater";

    public const string Yes = "true";

    /// <summary>The least overlap (intersection over union) of two boxes at about one moment for them to be one object.</summary>
    public const double SameBox = 0.3;

    /// <summary>How far apart two boxes may be in time and still be compared: the second look samples, and the track it is held against was sampled too.</summary>
    public static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(1.5);

    /// <summary>Whether an event's data marks it found later.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) =>
        data is not null && data.TryGetValue(Data, out string? value) && string.Equals(value, Yes, StringComparison.Ordinal);

    /// <summary>
    /// Whether two tracks of a camera are one object: at some moment both were seen, their boxes overlap by at least <see cref="SameBox"/>. Two tracks in the
    /// same place at different times, or at the same time in different places, are not.
    /// </summary>
    /// <param name="path">A track's box path as stored.</param>
    /// <param name="start">Its start, which the path's milliseconds count from.</param>
    /// <param name="otherPath">The other track's box path.</param>
    /// <param name="otherStart">The other track's start.</param>
    public static bool SameObject(byte[]? path, DateTimeOffset start, byte[]? otherPath, DateTimeOffset otherStart)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(path), others = Tier2Moments.Boxes(otherPath);
        long shift = (otherStart - start).Ticks / TimeSpan.TicksPerMillisecond, near = (long)SameMoment.TotalMilliseconds;
        foreach ((int ms, float x1, float y1, float x2, float y2) in boxes)
        {
            foreach ((int otherMs, float ox1, float oy1, float ox2, float oy2) in others)
            {
                if (Math.Abs(otherMs + shift - ms) <= near && Overlap(x1, y1, x2, y2, ox1, oy1, ox2, oy2) >= SameBox)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The share of [<paramref name="from"/>, <paramref name="to"/>] the spans cover together; a moment (no length) is covered wholly or not at all.</summary>
    public static double Covered(DateTimeOffset from, DateTimeOffset to, IEnumerable<(DateTimeOffset From, DateTimeOffset To)> spans)
    {
        ArgumentNullException.ThrowIfNull(spans);
        double whole = (to - from).TotalMilliseconds, covered = 0;
        DateTimeOffset reached = from;
        foreach ((DateTimeOffset start, DateTimeOffset end) in spans.OrderBy(span => span.From))
        {
            if (whole <= 0 && start <= from && end >= to)
            {
                return 1;
            }

            DateTimeOffset begin = start > reached ? start : reached, stop = end < to ? end : to;
            if (stop > begin)
            {
                covered += (stop - begin).TotalMilliseconds;
                reached = stop;
            }
        }

        return whole <= 0 ? 0 : covered / whole;
    }

    private static double Overlap(float x1, float y1, float x2, float y2, float ox1, float oy1, float ox2, float oy2)
    {
        double width = Math.Min(x2, ox2) - Math.Max(x1, ox1), height = Math.Min(y2, oy2) - Math.Max(y1, oy1);
        if (width <= 0 || height <= 0)
        {
            return 0;
        }

        double both = width * height;
        return both / (((x2 - x1) * (y2 - y1)) + ((ox2 - ox1) * (oy2 - oy1)) - both);
    }
}
