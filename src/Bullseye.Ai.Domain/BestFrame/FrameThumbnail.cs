using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.BestFrame;

/// <summary>
/// A frame made small (F7: a weak track's one picture): the whole picture, its long side at most the given pixels, each pixel the mean of
/// the source pixels it covers. The grey plane is kept as it is: only the picture is encoded. A frame already that small is returned as it is.
/// </summary>
public static class FrameThumbnail
{
    public static DecodedFrame Of(DecodedFrame frame, int longSide)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longSide);
        int longest = Math.Max(frame.Width, frame.Height);
        if (longest <= longSide)
        {
            return frame;
        }

        int width = Math.Max(1, (int)Math.Round(frame.Width * (double)longSide / longest));
        int height = Math.Max(1, (int)Math.Round(frame.Height * (double)longSide / longest));
        byte[] bgr = new byte[width * height * 3];
        ReadOnlySpan<byte> source = frame.Bgr.Span;
        int stride = frame.Width * 3;
        for (int y = 0; y < height; y++)
        {
            int y0 = y * frame.Height / height, y1 = Math.Max(y0 + 1, (y + 1) * frame.Height / height);
            for (int x = 0; x < width; x++)
            {
                int x0 = x * frame.Width / width, x1 = Math.Max(x0 + 1, (x + 1) * frame.Width / width);
                int b = 0, g = 0, r = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int i = (sy * stride) + (sx * 3);
                        b += source[i];
                        g += source[i + 1];
                        r += source[i + 2];
                        n++;
                    }
                }

                int o = ((y * width) + x) * 3;
                bgr[o] = (byte)(b / n);
                bgr[o + 1] = (byte)(g / n);
                bgr[o + 2] = (byte)(r / n);
            }
        }

        return new DecodedFrame(frame.At, width, height, bgr, frame.Grey);
    }
}
