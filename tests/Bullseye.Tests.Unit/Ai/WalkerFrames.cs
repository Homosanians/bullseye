using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Frames shaped like CameraSim's walker clip (D19), drawn in memory: 640 x 360, a dim busy background, a magenta 40 x 110
/// block walking left to right in 0-12 s and a cyan 160 x 70 block crossing right to left lower down in 15-22 s. Block
/// pixels carry a little deterministic noise, as an encoder leaves them.
/// </summary>
internal static class WalkerFrames
{
    public const int Width = 640;
    public const int Height = 360;

    /// <summary>The magenta block's box at <paramref name="seconds"/>, in pixels, or null outside 0-12 s.</summary>
    public static (int X, int Y, int W, int H)? Walker(double seconds) =>
        seconds is >= 0 and <= 12 ? ((int)(20 + (seconds * 45)), 150, 40, 110) : null;

    /// <summary>The cyan block's box at <paramref name="seconds"/>, in pixels, or null outside 15-22 s.</summary>
    public static (int X, int Y, int W, int H)? Car(double seconds) =>
        seconds is >= 15 and <= 22 ? ((int)(470 - ((seconds - 15) * 60)), 275, 160, 70) : null;

    public static DecodedFrame At(double seconds)
    {
        var bgr = new byte[Width * Height * 3];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = ((y * Width) + x) * 3;
                bgr[i] = (byte)(90 + ((x / 16) % 4 * 12));
                bgr[i + 1] = (byte)(100 + ((y / 12) % 3 * 10));
                bgr[i + 2] = (byte)(110 + (((x + y) / 20) % 5 * 8));
            }
        }

        if (Walker(seconds) is { } walker)
        {
            Paint(bgr, walker, b: 230, g: 40, r: 225);
        }

        if (Car(seconds) is { } car)
        {
            Paint(bgr, car, b: 220, g: 215, r: 45);
        }

        return new DecodedFrame(DateTimeOffset.UnixEpoch.AddSeconds(seconds), Width, Height, bgr, new GreyPlane(0, 0, ReadOnlyMemory<byte>.Empty));
    }

    public static Box Fraction((int X, int Y, int W, int H) box) =>
        new((float)box.X / Width, (float)box.Y / Height, (float)(box.X + box.W) / Width, (float)(box.Y + box.H) / Height);

    private static void Paint(byte[] bgr, (int X, int Y, int W, int H) box, byte b, byte g, byte r)
    {
        for (int y = box.Y; y < box.Y + box.H; y++)
        {
            for (int x = box.X; x < box.X + box.W; x++)
            {
                int i = ((y * Width) + x) * 3;
                int noise = ((x * 7) + (y * 13)) % 21 - 10;
                bgr[i] = (byte)(b + noise);
                bgr[i + 1] = (byte)(g + noise);
                bgr[i + 2] = (byte)(r + noise);
            }
        }
    }
}
