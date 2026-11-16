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

    /// <summary>The AI host's <c>CutOut.SameAspect</c>: aspects nearer than this share are the same picture.</summary>
    private const float SameAspect = 0.02f;

    /// <summary>
    /// Whether any box of the track's path overlaps any of the masks at all, however little (1g Task 11: a crop of it may hold what a
    /// mask now hides), as the AI host lays them. Its embedded area is the box's <see cref="Map"/> (the box and its centred-crop reading,
    /// where the sub stream's aspect differs from the main's), and each mask is laid as drawn and, where the aspects differ, as the
    /// sub's centred crop of the main (its <c>MaskFrame</c>); the area is widened by one pixel of the main picture, since the fill
    /// blackens every pixel an edge passes through. Without <paramref name="sizes"/> the two pictures are taken as one aspect, and the
    /// pixel as one of a 1920 by 1080 picture. False without a path or masks. A mask of fewer than three points is none.
    /// </summary>
    public static bool Touches(byte[]? boxPath, IReadOnlyList<IReadOnlyList<ZonePoint>> masks, PictureSizes? sizes = null)
    {
        ArgumentNullException.ThrowIfNull(masks);
        (float X, float Y)[][] drawn = [.. masks.Where(mask => mask.Count >= 3).Select(mask => mask.Select(point => ((float)point.X, (float)point.Y)).ToArray())];
        if (drawn.Length == 0)
        {
            return false;
        }

        List<(float X, float Y)[]> readings = [.. drawn];
        if (CropShare(sizes) is { } crop)
        {
            readings.AddRange(drawn.Select(mask => crop.AcrossWidth
                ? mask.Select(point => (Centre(point.X, crop.Share), point.Y)).ToArray()
                : mask.Select(point => (point.X, Centre(point.Y, crop.Share))).ToArray()));
        }

        float slackX = 1f / (sizes is { MainWidth: > 0 } known ? known.MainWidth : 1920);
        float slackY = 1f / (sizes is { MainHeight: > 0 } knownHeight ? knownHeight.MainHeight : 1080);
        return Tier2Moments.Boxes(boxPath).Any(box =>
        {
            (float X1, float Y1, float X2, float Y2) area = Map((box.X1, box.Y1, box.X2, box.Y2), sizes);
            area = (area.X1 - slackX, area.Y1 - slackY, area.X2 + slackX, area.Y2 + slackY);
            return readings.Any(polygon => Overlaps(area, polygon));
        });
    }

    /// <summary>
    /// The area of the main picture a sub-stream box stands for, as the AI host maps it (its <c>CutOut.Map</c>): where the aspects
    /// differ, the hull of the box as drawn and as the sub's centred crop of the main; clamped to the picture.
    /// </summary>
    public static (float X1, float Y1, float X2, float Y2) Map((float X1, float Y1, float X2, float Y2) box, PictureSizes? sizes)
    {
        if (CropShare(sizes) is not { } crop)
        {
            return Clamp(box);
        }

        (float X1, float Y1, float X2, float Y2) read = crop.AcrossWidth
            ? (Centre(box.X1, crop.Share), box.Y1, Centre(box.X2, crop.Share), box.Y2)
            : (box.X1, Centre(box.Y1, crop.Share), box.X2, Centre(box.Y2, crop.Share));
        return Clamp((MathF.Min(box.X1, read.X1), MathF.Min(box.Y1, read.Y1), MathF.Max(box.X2, read.X2), MathF.Max(box.Y2, read.Y2)));
    }

    /// <summary>Where the aspects differ, the share of the main the sub's centred crop shows, and across which side; null otherwise.</summary>
    private static (float Share, bool AcrossWidth)? CropShare(PictureSizes? sizes)
    {
        if (sizes is not { } s || s.SubWidth <= 0 || s.SubHeight <= 0 || s.MainWidth <= 0 || s.MainHeight <= 0)
        {
            return null;
        }

        float subAspect = s.SubWidth / s.SubHeight;
        float mainAspect = (float)s.MainWidth / s.MainHeight;
        if (MathF.Abs(subAspect - mainAspect) / mainAspect < SameAspect)
        {
            return null;
        }

        return subAspect < mainAspect ? (subAspect / mainAspect, true) : (mainAspect / subAspect, false);
    }

    private static float Centre(float fraction, float share) => 0.5f + ((fraction - 0.5f) * share);

    private static (float X1, float Y1, float X2, float Y2) Clamp((float X1, float Y1, float X2, float Y2) box) =>
        (Math.Clamp(box.X1, 0f, 1f), Math.Clamp(box.Y1, 0f, 1f), Math.Clamp(box.X2, 0f, 1f), Math.Clamp(box.Y2, 0f, 1f));

    /// <summary>A box and a polygon overlap when a corner of either lies in the other or an edge of one crosses an edge of the other.</summary>
    private static bool Overlaps((float X1, float Y1, float X2, float Y2) box, (float X, float Y)[] polygon)
    {
        if (!(box.X2 > box.X1) || !(box.Y2 > box.Y1))
        {
            return false;
        }

        if (polygon.Any(point => point.X >= box.X1 && point.X <= box.X2 && point.Y >= box.Y1 && point.Y <= box.Y2))
        {
            return true;
        }

        (float X, float Y)[] corners = [(box.X1, box.Y1), (box.X2, box.Y1), (box.X2, box.Y2), (box.X1, box.Y2)];
        if (corners.Any(corner => Inside(polygon, corner.X, corner.Y)))
        {
            return true;
        }

        for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
        {
            for (int k = 0; k < 4; k++)
            {
                if (Cross(polygon[j], polygon[i], corners[k], corners[(k + 1) % 4]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Cross((float X, float Y) a, (float X, float Y) b, (float X, float Y) c, (float X, float Y) d)
    {
        static double Side((float X, float Y) p, (float X, float Y) q, (float X, float Y) r) =>
            ((double)(q.X - p.X) * (r.Y - p.Y)) - ((double)(q.Y - p.Y) * (r.X - p.X));

        double d1 = Side(c, d, a), d2 = Side(c, d, b), d3 = Side(a, b, c), d4 = Side(a, b, d);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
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

/// <summary>A camera's sub stream size, which its boxes are fractions of, and its main stream size, which the AI host reads crops from.</summary>
public readonly record struct PictureSizes(float SubWidth, float SubHeight, int MainWidth, int MainHeight);
