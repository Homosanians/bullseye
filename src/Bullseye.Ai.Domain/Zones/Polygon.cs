namespace Bullseye.Ai.Domain.Zones;

/// <summary>A zone's shape: 3 to 32 points as fractions (0..1) of the picture, tested even-odd.</summary>
public sealed class Polygon
{
    public const int MinPoints = 3, MaxPoints = 32;

    private const float Epsilon = 1e-6f;

    private readonly (float X, float Y)[] _points;

    public Polygon(IReadOnlyList<(float X, float Y)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (points.Count < MinPoints || points.Count > MaxPoints)
        {
            throw new ArgumentOutOfRangeException(nameof(points), points.Count, $"A polygon has {MinPoints} to {MaxPoints} points.");
        }

        foreach ((float x, float y) in points)
        {
            if (!(x is >= 0f and <= 1f) || !(y is >= 0f and <= 1f))
            {
                throw new ArgumentOutOfRangeException(nameof(points), "A point lies outside 0..1.");
            }
        }

        _points = [.. points];
    }

    /// <summary>Even-odd test; a point on an edge or a corner counts as inside.</summary>
    public bool Contains(float x, float y)
    {
        bool inside = false;
        for (int i = 0, j = _points.Length - 1; i < _points.Length; j = i++)
        {
            (float xi, float yi) = _points[i];
            (float xj, float yj) = _points[j];

            if (OnSegment(x, y, xi, yi, xj, yj))
            {
                return true;
            }

            if ((yi > y) != (yj > y) && x < ((xj - xi) * (y - yi) / (yj - yi)) + xi)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static bool OnSegment(float px, float py, float ax, float ay, float bx, float by)
    {
        float cross = ((px - ax) * (by - ay)) - ((py - ay) * (bx - ax));
        float length = MathF.Max(MathF.Abs(bx - ax), MathF.Abs(by - ay));
        if (MathF.Abs(cross) > Epsilon * MathF.Max(1f, length))
        {
            return false;
        }

        return px >= MathF.Min(ax, bx) - Epsilon && px <= MathF.Max(ax, bx) + Epsilon
            && py >= MathF.Min(ay, by) - Epsilon && py <= MathF.Max(ay, by) + Epsilon;
    }
}

/// <summary>One zone of a camera. <paramref name="Kind"/> is zone, object_mask or motion_mask (<see cref="ZoneKinds"/>, which reads the older names too); <paramref name="Labels"/> are an object mask's, none for every label; <paramref name="MinBoxHeight"/> is a fraction of the frame height, null for the camera's value.</summary>
public sealed record ZoneSpec(string Id, string Kind, Polygon Shape, IReadOnlyList<string> Labels, float? MinBoxHeight);

/// <summary>One stay of a track in a zone. <paramref name="Out"/> is null while it is still inside.</summary>
public sealed record ZoneVisit(string ZoneId, DateTimeOffset In, DateTimeOffset? Out);
