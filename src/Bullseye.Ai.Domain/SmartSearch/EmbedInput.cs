using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>
/// An image tower's input from a part of a frame, as the model comparison's bench made it (<c>letterbox</c>): the part letterboxed
/// into the model's square, centred, scaled to fit, down by area averaging and up by bilinear sampling (OpenCV's INTER_AREA and
/// INTER_LINEAR), the padding the colour of the model's mean (so it is 0 after normalising), then RGB planes of
/// <c>(value / 255 - mean) / std</c>. Small crops are scaled up: on the comparison's set shrunk to distant people, scaling up kept SigLIP 2's
/// R@10 at EN 0.608 and RU 0.576 for 64 px tall crops, where padding them fell to 0.541 and 0.501. Pure.
/// </summary>
public static class EmbedInput
{
    /// <summary>The scale the part is drawn at: the part's longer side fills the input.</summary>
    public static double ScaleOf(PixelRect part, int size) =>
        (double)size / Math.Max(1, Math.Max(part.Width, part.Height));

    /// <summary>Fills <paramref name="input"/> (three planes of <paramref name="size"/> squared, RGB) from the part of a packed BGR24 frame.</summary>
    /// <exception cref="ArgumentException">The part is not inside the frame, or a buffer is too short.</exception>
    public static void Fill(ReadOnlySpan<byte> bgr, int frameWidth, int frameHeight, PixelRect part, int size, Span<float> input, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (part.Width <= 0 || part.Height <= 0 || part.X < 0 || part.Y < 0 || part.X + part.Width > frameWidth || part.Y + part.Height > frameHeight)
        {
            throw new ArgumentException("The part is not inside the frame.", nameof(part));
        }

        if (bgr.Length < frameWidth * frameHeight * 3 || input.Length < size * size * 3 || mean.Length < 3 || std.Length < 3)
        {
            throw new ArgumentException("A buffer is shorter than its size.", nameof(input));
        }

        double scale = ScaleOf(part, size);
        int width = Math.Clamp((int)Math.Round(part.Width * scale), 1, size);
        int height = Math.Clamp((int)Math.Round(part.Height * scale), 1, size);
        int left = (size - width) / 2, top = (size - height) / 2;
        int plane = size * size;
        int stride = frameWidth * 3;
        bool up = scale > 1.0;

        for (int p = 0; p < 3; p++)
        {
            // Plane p is red, green, blue: the frame's byte 2, 1, 0.
            float pad = MathF.Round(mean[p] * 255f);
            Span<float> target = input.Slice(p * plane, plane);
            target.Fill(Normalised(pad, mean[p], std[p]));
            int channel = 2 - p;
            for (int y = 0; y < height; y++)
            {
                Span<float> row = target.Slice(((top + y) * size) + left, width);
                for (int x = 0; x < width; x++)
                {
                    float value = up
                        ? Bilinear(bgr, stride, channel, part, x, y, (double)part.Width / width, (double)part.Height / height)
                        : Area(bgr, stride, channel, part, x, y, width, height);
                    row[x] = Normalised(value, mean[p], std[p]);
                }
            }
        }
    }

    /// <summary>The mean of the source pixels under output pixel (x, y).</summary>
    private static float Area(ReadOnlySpan<byte> bgr, int stride, int channel, PixelRect part, int x, int y, int width, int height)
    {
        int y0 = part.Y + (int)((long)y * part.Height / height);
        int y1 = Math.Max(y0 + 1, part.Y + (int)((long)(y + 1) * part.Height / height));
        int x0 = part.X + (int)((long)x * part.Width / width);
        int x1 = Math.Max(x0 + 1, part.X + (int)((long)(x + 1) * part.Width / width));
        int sum = 0;
        for (int sy = y0; sy < y1; sy++)
        {
            int at = (sy * stride) + channel;
            for (int sx = x0; sx < x1; sx++)
            {
                sum += bgr[at + (sx * 3)];
            }
        }

        return (float)sum / ((y1 - y0) * (x1 - x0));
    }

    /// <summary>Output pixel (x, y) sampled between its four nearest source pixels, centres aligned as OpenCV's INTER_LINEAR.</summary>
    private static float Bilinear(ReadOnlySpan<byte> bgr, int stride, int channel, PixelRect part, int x, int y, double stepX, double stepY)
    {
        double sx = Math.Clamp(((x + 0.5) * stepX) - 0.5, 0, part.Width - 1);
        double sy = Math.Clamp(((y + 0.5) * stepY) - 0.5, 0, part.Height - 1);
        int x0 = (int)sx, y0 = (int)sy;
        int x1 = Math.Min(x0 + 1, part.Width - 1), y1 = Math.Min(y0 + 1, part.Height - 1);
        double tx = sx - x0, ty = sy - y0;
        int row0 = ((part.Y + y0) * stride) + (part.X * 3) + channel, row1 = ((part.Y + y1) * stride) + (part.X * 3) + channel;
        double top = (bgr[row0 + (x0 * 3)] * (1 - tx)) + (bgr[row0 + (x1 * 3)] * tx);
        double bottom = (bgr[row1 + (x0 * 3)] * (1 - tx)) + (bgr[row1 + (x1 * 3)] * tx);
        return (float)((top * (1 - ty)) + (bottom * ty));
    }

    private static float Normalised(float value, float mean, float std) => ((value / 255f) - mean) / std;
}
