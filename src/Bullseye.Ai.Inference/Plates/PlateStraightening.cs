using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// A tilted plate rotated back to level for its second read: a camera above an entrance sees a car turning in at an angle, so its plate's
/// rows slope across the detector's box, and the reader, stretched over that box, sees the characters slanted and the plate's ends cut.
/// The slope is the angle along which the plate's horizontal edges (its top and bottom, and the characters' tops and bottoms) line up
/// best; the level picture is sampled along it from the frame. Pure.
/// </summary>
public static class PlateStraightening
{
    /// <summary>
    /// The least slope, in degrees, that has a plate read a second time (<see cref="Straightens"/>). Measured on plate crops, the levelled
    /// read gained nothing below 5 degrees, and reading every plate twice gave the same reads as reading only those from 5 degrees up.
    /// </summary>
    public const double MinSlope = 5;

    /// <summary>The steepest slope measured, in degrees either way.</summary>
    public const double MaxSlope = 30;

    /// <summary>The step, in degrees, between the slopes tried.</summary>
    private const double Step = 0.5;

    /// <summary>How much of the box is added on each side to measure the slope: the plate's edges must lie inside.</summary>
    private const double SlopeMargin = 0.10;

    /// <summary>
    /// The least length-to-height ratio of the levelled picture: a box's own height, less what the slope takes, can leave a band too thin
    /// to hold the characters when the slope is misjudged a little. A Russian plate is about 4.6 long to 1 high; 4 keeps a little of the
    /// plate's surround above and below, as the detector's box does on a level plate.
    /// </summary>
    private const double MinAspect = 4.0;

    /// <summary>Whether a plate of this slope is read a second time, levelled (at least <see cref="MinSlope"/> either way).</summary>
    public static bool Straightens(double slope) => Math.Abs(slope) >= MinSlope;

    /// <summary>
    /// The slope of the plate's rows in <paramref name="plate"/> (a box in a packed BGR frame), in degrees, image y down, so a positive
    /// slope falls to the right: of the slopes from -<see cref="MaxSlope"/> to <see cref="MaxSlope"/>, the one along which the vertical
    /// change of brightness, summed row by row, is the most concentrated. 0 for a box too small to tell.
    /// </summary>
    public static double Slope(ReadOnlySpan<byte> bgr, int frameWidth, int frameHeight, PixelRect plate)
    {
        PixelRect r = Grow(plate, SlopeMargin, frameWidth, frameHeight);
        int w = r.Width, h = r.Height;
        if (w < 8 || h < 6)
        {
            return 0;
        }

        float[] grey = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (((r.Y + y) * frameWidth) + r.X + x) * 3;
                grey[(y * w) + x] = (0.114f * bgr[i]) + (0.587f * bgr[i + 1]) + (0.299f * bgr[i + 2]);
            }
        }

        float[] edge = new float[w * h];
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 0; x < w; x++)
            {
                edge[(y * w) + x] = Math.Abs(grey[((y + 1) * w) + x] - grey[((y - 1) * w) + x]);
            }
        }

        double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0;
        int bins = (int)Math.Ceiling(Math.Sqrt((w * w) + (h * h))) + 2;
        double[] sums = new double[bins];
        double best = double.MinValue, slope = 0;
        int steps = (int)Math.Round(MaxSlope / Step);
        for (int k = -steps; k <= steps; k++)
        {
            double degrees = k * Step;
            Array.Clear(sums);
            double s = Math.Sin(degrees * Math.PI / 180), c = Math.Cos(degrees * Math.PI / 180);
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // Shared between the two nearest rows by distance: rounded to one, level rows line up with the pixels and win on a
                    // small plate whatever its slope.
                    float e = edge[(y * w) + x];
                    double at = ((y - cy) * c) - ((x - cx) * s) + (bins / 2.0) - 0.5;
                    int bin = (int)Math.Floor(at);
                    double share = at - bin;
                    if (e > 0 && bin >= 0 && bin + 1 < bins)
                    {
                        sums[bin] += e * (1 - share);
                        sums[bin + 1] += e * share;
                    }
                }
            }

            double score = 0;
            foreach (double sum in sums)
            {
                score += sum * sum;
            }

            // Ties go to the level end: a plate with no clear rows is read as it is.
            if (score > best || (score == best && Math.Abs(degrees) < Math.Abs(slope)))
            {
                best = score;
                slope = degrees;
            }
        }

        return slope;
    }

    /// <summary>
    /// Samples the plate rotated back by <paramref name="slope"/> (degrees, as <see cref="Slope"/> gives it) about its box's centre into
    /// <paramref name="width"/> × <paramref name="height"/> packed RGB bytes, bilinear, with <see cref="PlateOcrFamily.CropMargin"/> on each
    /// side as the plain read has: the plate's length is the box's width along the slope, its height the box's less what the slope takes,
    /// no thinner than <see cref="MinAspect"/> allows. Points outside the frame take its edge.
    /// </summary>
    public static void Stretch(ReadOnlySpan<byte> bgr, int frameWidth, int frameHeight, PixelRect plate, double slope, Span<byte> rgb, int width, int height)
    {
        double a = slope * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        double boxWidth = plate.Width, boxHeight = plate.Height;
        double length = boxWidth / c;
        double rows = Math.Min(Math.Max((boxHeight * c) - (boxWidth * Math.Abs(s)), length / MinAspect), boxHeight / c);
        length *= 1 + (2 * PlateOcrFamily.CropMargin);
        rows *= 1 + (2 * PlateOcrFamily.CropMargin);
        double cx = plate.X + (boxWidth / 2.0), cy = plate.Y + (boxHeight / 2.0);
        int stride = frameWidth * 3;
        for (int j = 0; j < height; j++)
        {
            double v = (((j + 0.5) / height) - 0.5) * rows;
            for (int i = 0; i < width; i++)
            {
                double u = (((i + 0.5) / width) - 0.5) * length;
                double x = Math.Clamp(cx + (u * c) - (v * s) - 0.5, 0, frameWidth - 1);
                double y = Math.Clamp(cy + (u * s) + (v * c) - 0.5, 0, frameHeight - 1);
                int x0 = (int)x, y0 = (int)y;
                int x1 = Math.Min(x0 + 1, frameWidth - 1), y1 = Math.Min(y0 + 1, frameHeight - 1);
                double tx = x - x0, ty = y - y0;
                for (int channel = 0; channel < 3; channel++)
                {
                    double upper = bgr[(y0 * stride) + (x0 * 3) + channel] + ((bgr[(y0 * stride) + (x1 * 3) + channel] - bgr[(y0 * stride) + (x0 * 3) + channel]) * tx);
                    double lower = bgr[(y1 * stride) + (x0 * 3) + channel] + ((bgr[(y1 * stride) + (x1 * 3) + channel] - bgr[(y1 * stride) + (x0 * 3) + channel]) * tx);
                    rgb[(((j * width) + i) * 3) + (2 - channel)] = (byte)Math.Clamp((int)Math.Round(upper + ((lower - upper) * ty)), 0, 255);
                }
            }
        }
    }

    private static PixelRect Grow(PixelRect plate, double margin, int frameWidth, int frameHeight)
    {
        double mx = plate.Width * margin, my = plate.Height * margin;
        int x1 = Math.Max(0, (int)Math.Floor(plate.X - mx)), y1 = Math.Max(0, (int)Math.Floor(plate.Y - my));
        int x2 = Math.Min(frameWidth, (int)Math.Ceiling(plate.Right + mx)), y2 = Math.Min(frameHeight, (int)Math.Ceiling(plate.Bottom + my));
        return new PixelRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }
}
