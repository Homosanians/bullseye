using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// How much of a track's box lies under a camera's privacy masks (1g D17, Task 11), measured as the AI host measures it before it runs a
/// job (its <c>MaskFrame.Covered</c>): a grid of 16 by 16 points across the box, each inside a mask or not. A box and a mask are both in
/// fractions of the picture. Pure.
/// </summary>
public static class MaskCover
{
    /// <summary>D17: a track at least this share under the masks is masked (a plan constant, the AI host's <c>MaskFrame.SkipShare</c>).</summary>
    public const double SkipShare = 0.5;

    /// <summary>The samples per side of a box.</summary>
    private const int Samples = 16;

    /// <summary>The share of the box under the masks; 0 for an empty box or no masks. A mask of fewer than three points is none.</summary>
    public static double Share((float X1, float Y1, float X2, float Y2) box, IReadOnlyList<IReadOnlyList<ZonePoint>> masks)
    {
        ArgumentNullException.ThrowIfNull(masks);
        (float X, float Y)[][] polygons = [.. masks.Where(mask => mask.Count >= 3).Select(mask => mask.Select(point => ((float)point.X, (float)point.Y)).ToArray())];
        float width = box.X2 - box.X1, height = box.Y2 - box.Y1;
        if (polygons.Length == 0 || !(width > 0) || !(height > 0))
        {
            return 0;
        }

        int inside = 0;
        for (int row = 0; row < Samples; row++)
        {
            float y = box.Y1 + ((row + 0.5f) * height / Samples);
            for (int column = 0; column < Samples; column++)
            {
                float x = box.X1 + ((column + 0.5f) * width / Samples);
                if (polygons.Any(polygon => Inside(polygon, x, y)))
                {
                    inside++;
                }
            }
        }

        return (double)inside / (Samples * Samples);
    }

    /// <summary>
    /// Whether a track lies under the masks: its box at its best frame (the path's record nearest it) at least <see cref="SkipShare"/>
    /// under them; for a track without a best frame, every box of its path, as the AI host skips a job. False without a path or masks.
    /// </summary>
    /// <param name="boxPath">The track's box path as stored (1d D8's encoding).</param>
    /// <param name="start">The track's start, which the path's milliseconds count from.</param>
    public static bool Masked(byte[]? boxPath, DateTimeOffset start, DateTimeOffset? bestFrameAt, IReadOnlyList<IReadOnlyList<ZonePoint>> masks)
    {
        ArgumentNullException.ThrowIfNull(masks);
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(boxPath);
        if (boxes.Count == 0 || masks.Count == 0)
        {
            return false;
        }

        if (bestFrameAt is { } best)
        {
            double ms = (best - start).TotalMilliseconds;
            var nearest = boxes.MinBy(box => Math.Abs(box.Ms - ms));
            return Share((nearest.X1, nearest.Y1, nearest.X2, nearest.Y2), masks) >= SkipShare;
        }

        return boxes.All(box => Share((box.X1, box.Y1, box.X2, box.Y2), masks) >= SkipShare);
    }

    private static bool Inside((float X, float Y)[] polygon, float x, float y)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            (float X, float Y) a = polygon[i], b = polygon[j];
            if ((a.Y > y) != (b.Y > y) && x < a.X + ((y - a.Y) / (b.Y - a.Y) * (b.X - a.X)))
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
