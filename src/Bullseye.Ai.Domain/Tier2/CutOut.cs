using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Tier2;

/// <summary>A rectangle in whole pixels of a frame: its top left corner and its size.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>
/// Where a model looks in a main-stream frame: <see cref="Source"/> is a square of the frame's own pixels (the whole
/// frame for a scene job), and <see cref="Scale"/> what it is scaled by to the model's input, never above 1. The rest of the
/// input is letterboxed.
/// </summary>
public readonly record struct CutOutArea(PixelRect Source, float Scale);

/// <summary>
/// The  mapping from a sub-stream box to a cut-out of the full-resolution main frame. Pure.
/// </summary>
public static class CutOut
{
    /// <summary>Aspect ratios closer than this are the same picture.</summary>
    internal const float SameAspect = 0.02f;

    /// <summary>
    /// A sub-stream box (fractions of the sub picture) as a search area on the main picture (fractions). Where the two aspects agree the
    /// fractions carry over. Where they differ the sub stream may show the whole field squeezed (most cameras) or a centred crop of it;
    /// the probe does not say which, so the area covers both readings. A size of 0 (not probed) reads as the same aspect.
    /// </summary>
    public static Box Map(Box sub, float subWidth, float subHeight, int mainWidth, int mainHeight)
    {
        if (subWidth <= 0 || subHeight <= 0 || mainWidth <= 0 || mainHeight <= 0)
        {
            return Clamp(sub);
        }

        float subAspect = subWidth / subHeight;
        float mainAspect = (float)mainWidth / mainHeight;
        if (MathF.Abs(subAspect - mainAspect) / mainAspect < SameAspect)
        {
            return Clamp(sub);
        }

        // A centred crop: the sub shows the middle (subAspect / mainAspect) of the main's width, or the middle of its height.
        Box crop = subAspect < mainAspect
            ? new Box(Centre(sub.X1, subAspect / mainAspect), sub.Y1, Centre(sub.X2, subAspect / mainAspect), sub.Y2)
            : new Box(sub.X1, Centre(sub.Y1, mainAspect / subAspect), sub.X2, Centre(sub.Y2, mainAspect / subAspect));
        return Clamp(new Box(MathF.Min(sub.X1, crop.X1), MathF.Min(sub.Y1, crop.Y1), MathF.Max(sub.X2, crop.X2), MathF.Max(sub.Y2, crop.Y2)));
    }

    /// <summary>
    /// The cut-out around a box on a frame: a square of side <c>max(model input, 2 × the box's longer side)</c>, centred on the box,
    /// moved inside the frame and no larger than its shorter side; scaled down to the model's input, never up.
    /// </summary>
    /// <param name="box">The search area in fractions of the frame.</param>
    /// <param name="modelInput">The model's square input, in pixels.</param>
    /// <param name="maxSide">
    /// The largest square the model is handed, 0 for none. Above it the square is this size and sits on the box's lower part (where a
    /// plate is): the plate model comparison measured the detector's recall falling from 0.92 to 0.74 when handed 1280 px instead of about 800.
    /// </param>
    public static CutOutArea Around(Box box, int frameWidth, int frameHeight, int modelInput, int maxSide = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modelInput);
        ArgumentOutOfRangeException.ThrowIfNegative(maxSide);
        Box area = Clamp(box);
        float left = area.X1 * frameWidth, right = area.X2 * frameWidth, top = area.Y1 * frameHeight, bottom = area.Y2 * frameHeight;
        float longer = MathF.Max(right - left, bottom - top);
        float side = MathF.Max(modelInput, 2f * longer);
        bool capped = maxSide > 0 && side > Math.Max(maxSide, modelInput);
        if (capped)
        {
            side = Math.Max(maxSide, modelInput);
        }

        int size = Math.Max(1, Math.Min((int)MathF.Ceiling(side), Math.Min(frameWidth, frameHeight)));
        float centreX = (left + right) / 2f;

        // Capped, the square's bottom is a quarter of a side below the box's, so the object's lower part and some ground show.
        float centreY = capped ? bottom + (size / 4f) - (size / 2f) : (top + bottom) / 2f;
        int x = Math.Clamp((int)MathF.Round(centreX - (size / 2f)), 0, frameWidth - size);
        int y = Math.Clamp((int)MathF.Round(centreY - (size / 2f)), 0, frameHeight - size);
        return new CutOutArea(new PixelRect(x, y, size, size), MathF.Min(1f, (float)modelInput / size));
    }

    /// <summary>The box of a path at a moment: the nearest record's, or null for an empty path.</summary>
    /// <param name="path">The records, milliseconds from <paramref name="pathStart"/>, in order.</param>
    public static Box? At(IReadOnlyList<(int Ms, Box Box)> path, DateTimeOffset pathStart, DateTimeOffset moment)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            return null;
        }

        double ms = (moment - pathStart).TotalMilliseconds;
        (int Ms, Box Box) best = path[0];
        foreach ((int Ms, Box Box) record in path)
        {
            if (Math.Abs(record.Ms - ms) < Math.Abs(best.Ms - ms))
            {
                best = record;
            }
        }

        return best.Box;
    }

    /// <summary>
    /// Where a path's box may be at a moment known only within <paramref name="slack"/>: the union of every record within
    /// <c>[moment - slack, moment + slack]</c>, the last record at or before its start and the first at or after its end, and the
    /// nearest record (<see cref="At"/>). A path keeps at most one record per 200 ms (a halved long track fewer) and nothing
    /// interpolates between them, so the bracketing records stand for where the box went between two of them. A still track's reach is
    /// its box. Null for an empty path.
    /// </summary>
    /// <param name="path">The records, milliseconds from <paramref name="pathStart"/>, in order.</param>
    public static Box? Reach(IReadOnlyList<(int Ms, Box Box)> path, DateTimeOffset pathStart, DateTimeOffset moment, TimeSpan slack)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (At(path, pathStart, moment) is not { } nearest)
        {
            return null;
        }

        double ms = (moment - pathStart).TotalMilliseconds, within = Math.Abs(slack.TotalMilliseconds);
        double from = ms - within, to = ms + within;
        int first = 0, last = path.Count - 1;
        for (int i = 0; i < path.Count; i++)
        {
            if (path[i].Ms <= from)
            {
                first = i;
            }
        }

        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (path[i].Ms >= to)
            {
                last = i;
            }
        }

        Box reach = nearest;
        for (int i = first; i <= last; i++)
        {
            Box record = path[i].Box;
            reach = new Box(MathF.Min(reach.X1, record.X1), MathF.Min(reach.Y1, record.Y1), MathF.Max(reach.X2, record.X2), MathF.Max(reach.Y2, record.Y2));
        }

        return reach;
    }

    private static float Centre(float fraction, float share) => 0.5f + ((fraction - 0.5f) * share);

    private static Box Clamp(Box box) => new(Math.Clamp(box.X1, 0f, 1f), Math.Clamp(box.Y1, 0f, 1f), Math.Clamp(box.X2, 0f, 1f), Math.Clamp(box.Y2, 0f, 1f));
}
