using System.Numerics;

namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// How far the picture moved between two samples, in pixels of the sample (right and down positive: the content of <c>before</c> shows that far to the right
/// and down in <c>after</c>), and how sure the match is (<see cref="PhaseCorrelation.Confidence"/>).
/// </summary>
public readonly record struct PictureOffset(double X, double Y, double Confidence)
{
    /// <summary>The length of the move, in pixels of the sample.</summary>
    public double Length => Math.Sqrt((X * X) + (Y * Y));

    /// <summary>The match is good enough to measure by (<see cref="PhaseCorrelation.Confident"/>).</summary>
    public bool Sure => Confidence >= PhaseCorrelation.Confident;
}

/// <summary>
/// The shift of the whole picture between two small grey samples, by phase correlation (for the zoom curve of the response measurement): each sample, cropped
/// to a power of two each way about its middle and windowed (a turn is not a wrap-around shift), goes through a small FFT; the normalised cross-power spectrum,
/// its finest detail weighed down (<see cref="Cutoff"/>), turned back gives a peak where the shift is, refined to a fraction of a pixel by a parabola through its neighbours. The confidence is how far the peak
/// stands above the rest (its peak-to-sidelobe ratio): a textured scene that moved as a whole gives one sharp peak; a blank or busy scene gives none.
/// </summary>
public static class PhaseCorrelation
{
    /// <summary>
    /// A peak this many standard deviations above the mean of the rest of the surface is a match (the peak-to-sidelobe ratio). On textured test scenes,
    /// pictures of unrelated places reach about 9; the same place shifted by up to a fifth of the picture about 17 and more, and 12 with noise of 12 grey
    /// levels either way on every pixel.
    /// </summary>
    public const double Confident = 10;

    /// <summary>The confidence of two samples that match exactly, with nothing else on the surface to measure the peak against.</summary>
    public const double Certain = 1000;

    /// <summary>
    /// The spectrum is weighed down above about this many cycles a pixel (a Gaussian): the finest detail of a small grey copy is mostly noise, and the plain
    /// normalised spectrum gives it as much say as the scene.
    /// </summary>
    public const double Cutoff = 0.25;

    /// <summary>The largest crop each way: a sample bigger than this is cropped about its middle (the AI host's is 64 wide).</summary>
    public const int MostSize = 128;

    /// <summary>The smallest crop each way that has anything to match.</summary>
    public const int LeastSize = 8;

    /// <summary>
    /// The shift from <paramref name="before"/> to <paramref name="after"/>; null when they cannot be compared (sizes differ, too small, short of pixels). A
    /// flat sample (<see cref="PictureShift.Flat"/>: night, glare, a blank wall) has nothing to match: confidence 0.
    /// </summary>
    public static PictureOffset? Shift(PictureSample before, PictureSample after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (before.Width != after.Width || before.Height != after.Height || before.Grey.Length < before.Width * before.Height || after.Grey.Length < after.Width * after.Height)
        {
            return null;
        }

        int width = Crop(before.Width);
        int height = Crop(before.Height);
        if (width < LeastSize || height < LeastSize)
        {
            return null;
        }

        int left = (before.Width - width) / 2;
        int top = (before.Height - height) / 2;
        Complex[] first = Windowed(before, left, top, width, height, out double spreadBefore);
        Complex[] second = Windowed(after, left, top, width, height, out double spreadAfter);
        if (spreadBefore < PictureShift.Flat || spreadAfter < PictureShift.Flat)
        {
            return new PictureOffset(0, 0, 0);
        }

        Transform2D(first, width, height, inverse: false);
        Transform2D(second, width, height, inverse: false);
        var cross = new Complex[width * height];
        for (int v = 0; v < height; v++)
        {
            double fy = (double)Signed(v, height) / height;
            for (int u = 0; u < width; u++)
            {
                int i = (v * width) + u;
                double fx = (double)Signed(u, width) / width;
                Complex product = second[i] * Complex.Conjugate(first[i]);
                double magnitude = product.Magnitude;
                double weight = Math.Exp(-((fx * fx) + (fy * fy)) / (Cutoff * Cutoff));
                cross[i] = magnitude > 1e-9 ? product / magnitude * weight : Complex.Zero;
            }
        }

        Transform2D(cross, width, height, inverse: true);
        int peak = 0;
        for (int i = 1; i < cross.Length; i++)
        {
            if (cross[i].Real > cross[peak].Real)
            {
                peak = i;
            }
        }

        int px = peak % width;
        int py = peak / width;
        double top1 = cross[peak].Real;

        // The rest of the surface: everything but a 5 × 5 neighbourhood of the peak (wrapping round), which holds the peak's own spread.
        double sum = 0;
        double squares = 0;
        int count = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (Wrapped(x - px, width) <= 2 && Wrapped(y - py, height) <= 2)
                {
                    continue;
                }

                double value = cross[(y * width) + x].Real;
                sum += value;
                squares += value * value;
                count++;
            }
        }

        double mean = sum / count;
        double spread = Math.Sqrt(Math.Max(0, (squares / count) - (mean * mean)));
        double confidence = spread > 1e-12 ? Math.Max(0, (top1 - mean) / spread) : top1 > 0 ? Certain : 0;
        double dx = Signed(px, width) + Refine(cross[(py * width) + ((px + width - 1) % width)].Real, top1, cross[(py * width) + ((px + 1) % width)].Real);
        double dy = Signed(py, height) + Refine(cross[(((py + height - 1) % height) * width) + px].Real, top1, cross[(((py + 1) % height) * width) + px].Real);
        return new PictureOffset(dx, dy, confidence);
    }

    /// <summary>The largest power of two no bigger than <paramref name="size"/> nor <see cref="MostSize"/>.</summary>
    private static int Crop(int size)
    {
        int crop = 1;
        while (crop * 2 <= Math.Min(size, MostSize))
        {
            crop *= 2;
        }

        return crop;
    }

    /// <summary>The crop, less its mean, times a Hann window each way; and the crop's standard deviation.</summary>
    private static Complex[] Windowed(PictureSample sample, int left, int top, int width, int height, out double spread)
    {
        double sum = 0;
        double squares = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double value = sample.Grey[((top + y) * sample.Width) + left + x];
                sum += value;
                squares += value * value;
            }
        }

        int count = width * height;
        double mean = sum / count;
        spread = Math.Sqrt(Math.Max(0, (squares / count) - (mean * mean)));
        var data = new Complex[count];
        for (int y = 0; y < height; y++)
        {
            double wy = 0.5 - (0.5 * Math.Cos(2 * Math.PI * (y + 0.5) / height));
            for (int x = 0; x < width; x++)
            {
                double wx = 0.5 - (0.5 * Math.Cos(2 * Math.PI * (x + 0.5) / width));
                data[(y * width) + x] = new Complex((sample.Grey[((top + y) * sample.Width) + left + x] - mean) * wx * wy, 0);
            }
        }

        return data;
    }

    /// <summary>The distance from 0 of an index on a ring of <paramref name="size"/>.</summary>
    private static int Wrapped(int offset, int size)
    {
        int at = ((offset % size) + size) % size;
        return Math.Min(at, size - at);
    }

    /// <summary>An index on a ring of <paramref name="size"/> as a signed shift: past the half, it is a shift the other way.</summary>
    private static int Signed(int index, int size) => index > size / 2 ? index - size : index;

    /// <summary>Where the top of a parabola through three values one pixel apart lies, from the middle one: within half a pixel.</summary>
    private static double Refine(double low, double middle, double high)
    {
        double curve = low - (2 * middle) + high;
        return curve < 0 ? Math.Clamp(0.5 * (low - high) / curve, -0.5, 0.5) : 0;
    }

    private static void Transform2D(Complex[] data, int width, int height, bool inverse)
    {
        var row = new Complex[width];
        for (int y = 0; y < height; y++)
        {
            Array.Copy(data, y * width, row, 0, width);
            Transform(row, inverse);
            Array.Copy(row, 0, data, y * width, width);
        }

        var column = new Complex[height];
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                column[y] = data[(y * width) + x];
            }

            Transform(column, inverse);
            for (int y = 0; y < height; y++)
            {
                data[(y * width) + x] = column[y];
            }
        }
    }

    /// <summary>An in-place radix-2 FFT of a power-of-two length; the inverse is scaled by the length.</summary>
    private static void Transform(Complex[] data, bool inverse)
    {
        int n = data.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (data[i], data[j]) = (data[j], data[i]);
            }
        }

        for (int length = 2; length <= n; length <<= 1)
        {
            double angle = 2 * Math.PI / length * (inverse ? 1 : -1);
            var step = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (int i = 0; i < n; i += length)
            {
                Complex w = Complex.One;
                for (int k = 0; k < length / 2; k++)
                {
                    Complex even = data[i + k];
                    Complex odd = data[i + k + (length / 2)] * w;
                    data[i + k] = even + odd;
                    data[i + k + (length / 2)] = even - odd;
                    w *= step;
                }
            }
        }

        if (inverse)
        {
            for (int i = 0; i < n; i++)
            {
                data[i] /= n;
            }
        }
    }
}
