using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>
/// An image tower's input from a part of a frame (1g Task 4): the part letterboxed into the model's square, centred, scaled down by area
/// averaging when it is larger and **never scaled up** (a small crop is padded, not enlarged), the padding the colour of the model's mean
/// (so it is 0 after normalising), then RGB planes of <c>(value / 255 - mean) / std</c>. Pure.
/// </summary>
public static class EmbedInput
{
    /// <summary>The scale the part is drawn at: at most 1.</summary>
    public static double ScaleOf(PixelRect part, int size) =>
        Math.Min(1.0, (double)size / Math.Max(1, Math.Max(part.Width, part.Height)));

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

        for (int p = 0; p < 3; p++)
        {
            // Plane p is red, green, blue: the frame's byte 2, 1, 0.
            float pad = MathF.Round(mean[p] * 255f);
            Span<float> target = input.Slice(p * plane, plane);
            target.Fill(Normalised(pad, mean[p], std[p]));
            int channel = 2 - p;
            for (int y = 0; y < height; y++)
            {
                int y0 = part.Y + (int)((long)y * part.Height / height);
                int y1 = Math.Max(y0 + 1, part.Y + (int)((long)(y + 1) * part.Height / height));
                Span<float> row = target.Slice(((top + y) * size) + left, width);
                for (int x = 0; x < width; x++)
                {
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

                    row[x] = Normalised((float)sum / ((y1 - y0) * (x1 - x0)), mean[p], std[p]);
                }
            }
        }
    }

    private static float Normalised(float value, float mean, float std) => ((value / 255f) - mean) / std;
}
