using System.Runtime.InteropServices;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Tier2;

/// <summary>
/// A camera's privacy masks on a tier-2 frame (1g D17): every pixel a mask touches is made black on the decoded frame, its BGR and its
/// grey plane both, before any family sees it, so nothing under a mask reaches a model, a picture or a vector. The fill is the control
/// host's (<c>PrivacyMaskPicture</c>): pixels whose centre is inside, and every pixel an edge passes through.
/// <para>
/// A mask is a polygon in fractions of the whole picture. Where the sub stream's aspect differs from the frame's, the sub may show the
/// whole field squeezed or a centred crop of it (<see cref="CutOut.Map"/>), so the mask is laid both ways: more black, never less.
/// </para>
/// </summary>
public static class MaskFrame
{
    /// <summary>D17: a track at least this share under the masks at every moment is skipped.</summary>
    public const double SkipShare = 0.5;

    /// <summary>The samples per side of a box when its share under the masks is measured.</summary>
    private const int Samples = 16;

    /// <summary>
    /// The masks as polygons: x0, y0, x1, y1, ... in fractions; one of fewer than three points is none, and a last odd value is left out.
    /// </summary>
    public static IReadOnlyList<(float X, float Y)[]> Polygons(IEnumerable<IReadOnlyList<float>> masks)
    {
        ArgumentNullException.ThrowIfNull(masks);
        var polygons = new List<(float X, float Y)[]>();
        foreach (IReadOnlyList<float> xy in masks)
        {
            int count = xy.Count / 2;
            if (count < 3)
            {
                continue;
            }

            var points = new (float X, float Y)[count];
            bool finite = true;
            for (int i = 0; i < count; i++)
            {
                points[i] = (xy[2 * i], xy[(2 * i) + 1]);
                finite &= float.IsFinite(points[i].X) && float.IsFinite(points[i].Y);
            }

            if (finite)
            {
                polygons.Add(points);
            }
        }

        return polygons;
    }

    /// <summary>Makes every pixel of the frame the masks touch black, in place. The frame's buffers are the decoder's, valid until its next frame.</summary>
    /// <param name="subWidth">The sub stream's width the masks were drawn against; 0 when not known (the same aspect).</param>
    public static void Apply(DecodedFrame frame, IReadOnlyList<(float X, float Y)[]> masks, float subWidth, float subHeight)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(masks);
        if (masks.Count == 0)
        {
            return;
        }

        Span<byte> bgr = MemoryMarshal.AsMemory(frame.Bgr).Span;
        Span<byte> grey = frame.Grey.Width > 0 && frame.Grey.Height > 0 && frame.Grey.Pixels.Length >= frame.Grey.Width * frame.Grey.Height
            ? MemoryMarshal.AsMemory(frame.Grey.Pixels).Span
            : [];
        foreach ((float X, float Y)[] mask in Readings(masks, subWidth, subHeight, frame.Width, frame.Height))
        {
            Fill(bgr, frame.Width, frame.Height, 3, mask);
            if (!grey.IsEmpty)
            {
                Fill(grey, frame.Grey.Width, frame.Grey.Height, 1, mask);
            }
        }
    }

    /// <summary>The share of a box (fractions of the sub picture) under the masks, from a grid of points across it; 0 for an empty box.</summary>
    public static double Covered(Box box, IReadOnlyList<(float X, float Y)[]> masks)
    {
        ArgumentNullException.ThrowIfNull(masks);
        float width = box.X2 - box.X1, height = box.Y2 - box.Y1;
        if (masks.Count == 0 || !(width > 0) || !(height > 0))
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
                if (masks.Any(mask => Inside(mask, x, y)))
                {
                    inside++;
                }
            }
        }

        return (double)inside / (Samples * Samples);
    }

    /// <summary>The masks as laid on the frame: as drawn, and where the aspects differ also as the sub's centred crop of the main.</summary>
    private static IEnumerable<(float X, float Y)[]> Readings(IReadOnlyList<(float X, float Y)[]> masks, float subWidth, float subHeight, int width, int height)
    {
        foreach ((float X, float Y)[] mask in masks)
        {
            yield return mask;
        }

        if (subWidth <= 0 || subHeight <= 0)
        {
            yield break;
        }

        float subAspect = subWidth / subHeight;
        float mainAspect = (float)width / height;
        if (MathF.Abs(subAspect - mainAspect) / mainAspect < CutOut.SameAspect)
        {
            yield break;
        }

        foreach ((float X, float Y)[] mask in masks)
        {
            yield return subAspect < mainAspect
                ? [.. mask.Select(point => (Centre(point.X, subAspect / mainAspect), point.Y))]
                : [.. mask.Select(point => (point.X, Centre(point.Y, mainAspect / subAspect)))];
        }
    }

    private static float Centre(float fraction, float share) => 0.5f + ((fraction - 0.5f) * share);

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

    /// <summary>One mask on one plane of <paramref name="bytesPerPixel"/> bytes a pixel, row by row.</summary>
    private static void Fill(Span<byte> plane, int width, int height, int bytesPerPixel, (float X, float Y)[] mask)
    {
        var points = new (double X, double Y)[mask.Length];
        for (int i = 0; i < mask.Length; i++)
        {
            points[i] = ((double)mask[i].X * width, (double)mask[i].Y * height);
        }

        var crossings = new List<double>();
        for (int y = 0; y < height; y++)
        {
            double centre = y + 0.5;
            crossings.Clear();
            for (int i = 0; i < points.Length; i++)
            {
                (double X, double Y) a = points[i];
                (double X, double Y) b = points[(i + 1) % points.Length];
                if ((a.Y <= centre) != (b.Y <= centre))
                {
                    crossings.Add(a.X + ((centre - a.Y) / (b.Y - a.Y) * (b.X - a.X)));
                }
            }

            crossings.Sort();
            for (int k = 0; k + 1 < crossings.Count; k += 2)
            {
                int from = Math.Max(0, (int)Math.Ceiling(crossings[k] - 0.5));
                int to = Math.Min(width - 1, (int)Math.Floor(crossings[k + 1] - 0.5));
                if (to >= from)
                {
                    plane.Slice(((y * width) + from) * bytesPerPixel, (to - from + 1) * bytesPerPixel).Clear();
                }
            }
        }

        for (int i = 0; i < points.Length; i++)
        {
            Edge(plane, width, height, bytesPerPixel, points[i], points[(i + 1) % points.Length]);
        }
    }

    /// <summary>Every pixel the edge passes through, however little of it (a supercover walk in quarter-pixel steps).</summary>
    private static void Edge(Span<byte> plane, int width, int height, int bytesPerPixel, (double X, double Y) a, (double X, double Y) b)
    {
        double length = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        int steps = Math.Max(1, (int)Math.Ceiling(length * 4));
        for (int s = 0; s <= steps; s++)
        {
            double t = (double)s / steps;
            double x = a.X + ((b.X - a.X) * t);
            double y = a.Y + ((b.Y - a.Y) * t);
            Mark(plane, width, height, bytesPerPixel, x, y);

            // On a pixel's edge or corner, the pixels on each side are touched too.
            if (x == Math.Floor(x))
            {
                Mark(plane, width, height, bytesPerPixel, x - 1, y);
            }

            if (y == Math.Floor(y))
            {
                Mark(plane, width, height, bytesPerPixel, x, y - 1);
            }
        }
    }

    private static void Mark(Span<byte> plane, int width, int height, int bytesPerPixel, double x, double y)
    {
        int column = (int)Math.Floor(x);
        int row = (int)Math.Floor(y);
        if (column >= 0 && column < width && row >= 0 && row < height)
        {
            plane.Slice(((row * width) + column) * bytesPerPixel, bytesPerPixel).Clear();
        }
    }
}
