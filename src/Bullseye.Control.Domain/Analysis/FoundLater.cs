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

    /// <summary>The least overlap (intersection over union) of two boxes at one moment for them to be in one place.</summary>
    public const double SameBox = 0.3;

    /// <summary>The share of the moments two tracks were both seen at where they must be in one place to be one object: someone crossing or following is not.</summary>
    public const double SameShare = 0.6;

    /// <summary>The least moments two tracks must share for that to say anything.</summary>
    public const int LeastShared = 2;

    /// <summary>How far from a stored box in time a moment may be and still be compared with it.</summary>
    public static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(1);

    /// <summary>Whether an event's data marks it found later.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) =>
        data is not null && data.TryGetValue(Data, out string? value) && string.Equals(value, Yes, StringComparison.Ordinal);

    /// <summary>Whether two labels name one kind of thing: a model may call one vehicle a car and then a truck.</summary>
    public static bool SameClass(string label, string other) => string.Equals(ClassOf(label), ClassOf(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether two tracks of a camera are one object: over the time both were seen, at <see cref="LeastShared"/> moments or more, their boxes are in one place at
    /// <see cref="SameShare"/> of them. One moment together proves nothing: a person crossing another, or following close behind, stays a track of their own.
    /// </summary>
    /// <param name="path">A track's box path as stored.</param>
    /// <param name="start">Its start, which the path's milliseconds count from.</param>
    /// <param name="otherPath">The other track's box path.</param>
    /// <param name="otherStart">The other track's start.</param>
    public static bool SameObject(byte[]? path, DateTimeOffset start, byte[]? otherPath, DateTimeOffset otherStart)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(path), others = Tier2Moments.Boxes(otherPath);
        long shift = (start - otherStart).Ticks / TimeSpan.TicksPerMillisecond;
        int shared = 0, same = 0, next = 0;
        foreach ((int ms, float x1, float y1, float x2, float y2) in boxes)
        {
            long at = ms + shift;
            while (next < others.Count && others[next].Ms < at)
            {
                next++;
            }

            if (BoxAt(others, next, at) is { } other)
            {
                shared++;
                same += Overlap(x1, y1, x2, y2, other.X1, other.Y1, other.X2, other.Y2) >= SameBox ? 1 : 0;
            }
        }

        return shared >= LeastShared && same >= shared * SameShare;
    }

    private static string ClassOf(string label) => label.ToLowerInvariant() switch
    {
        DetectorLabels.Vehicle or "car" or "truck" or "bus" or "van" or "motorcycle" => DetectorLabels.Vehicle,
        DetectorLabels.Animal or "dog" or "cat" or "bird" or "horse" => DetectorLabels.Animal,
        var other => other,
    };

    /// <summary>The track's box at a moment, between the records around it; none when no record is within <see cref="SameMoment"/> of it.</summary>
    /// <param name="next">The first record at or after the moment.</param>
    private static (float X1, float Y1, float X2, float Y2)? BoxAt(IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes, int next, long at)
    {
        long near = (long)SameMoment.TotalMilliseconds;
        bool hasAfter = next < boxes.Count && boxes[next].Ms - at <= near, hasBefore = next > 0 && at - boxes[next - 1].Ms <= near;
        if (hasAfter && hasBefore)
        {
            (int Ms, float X1, float Y1, float X2, float Y2) a = boxes[next - 1], b = boxes[next];
            float t = b.Ms == a.Ms ? 0 : (float)(at - a.Ms) / (b.Ms - a.Ms);
            return (a.X1 + ((b.X1 - a.X1) * t), a.Y1 + ((b.Y1 - a.Y1) * t), a.X2 + ((b.X2 - a.X2) * t), a.Y2 + ((b.Y2 - a.Y2) * t));
        }

        return hasAfter ? (boxes[next].X1, boxes[next].Y1, boxes[next].X2, boxes[next].Y2)
            : hasBefore ? (boxes[next - 1].X1, boxes[next - 1].Y1, boxes[next - 1].X2, boxes[next - 1].Y2)
            : null;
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
