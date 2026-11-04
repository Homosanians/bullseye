namespace Bullseye.Tools.PlateFixtures;

/// <summary>An 8-bit RGB picture, rows top to bottom, no padding. The drawing is plain arithmetic, so it is the same on every platform.</summary>
public sealed class RgbImage
{
    public RgbImage(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 3];
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>R, G, B per pixel.</summary>
    public byte[] Pixels { get; }

    public void Fill(Rgb colour) => FillRect(0, 0, Width, Height, colour, 1);

    /// <summary>Blends <paramref name="colour"/> over the rectangle, clipped to the picture.</summary>
    public void FillRect(double x0, double y0, double x1, double y1, Rgb colour, double alpha)
    {
        int left = Math.Max(0, (int)Math.Floor(x0));
        int top = Math.Max(0, (int)Math.Floor(y0));
        int right = Math.Min(Width, (int)Math.Ceiling(x1));
        int bottom = Math.Min(Height, (int)Math.Ceiling(y1));
        for (int y = top; y < bottom; y++)
        {
            double cy = Math.Clamp(Math.Min(y + 1, y1) - Math.Max(y, y0), 0, 1);
            for (int x = left; x < right; x++)
            {
                double cx = Math.Clamp(Math.Min(x + 1, x1) - Math.Max(x, x0), 0, 1);
                Blend(x, y, colour, alpha * cx * cy);
            }
        }
    }

    /// <summary>Blends <paramref name="colour"/> into the pixel by <paramref name="coverage"/> (0 to 1).</summary>
    public void Blend(int x, int y, Rgb colour, double coverage)
    {
        if (coverage <= 0 || (uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return;
        }

        double a = Math.Min(coverage, 1);
        int i = ((y * Width) + x) * 3;
        Pixels[i] = Mix(Pixels[i], colour.R, a);
        Pixels[i + 1] = Mix(Pixels[i + 1], colour.G, a);
        Pixels[i + 2] = Mix(Pixels[i + 2], colour.B, a);
    }

    /// <summary>Bilinear sample at a point in pixel coordinates (pixel centres at +0.5), or null outside the picture.</summary>
    public (double R, double G, double B)? Sample(double x, double y)
    {
        double fx = x - 0.5;
        double fy = y - 0.5;
        if (fx < -0.5 || fy < -0.5 || fx > Width - 0.5 || fy > Height - 0.5)
        {
            return null;
        }

        int x0 = Math.Clamp((int)Math.Floor(fx), 0, Width - 1);
        int y0 = Math.Clamp((int)Math.Floor(fy), 0, Height - 1);
        int x1 = Math.Min(x0 + 1, Width - 1);
        int y1 = Math.Min(y0 + 1, Height - 1);
        double tx = Math.Clamp(fx - x0, 0, 1);
        double ty = Math.Clamp(fy - y0, 0, 1);
        double Channel(int c) =>
            Lerp(Lerp(At(x0, y0, c), At(x1, y0, c), tx), Lerp(At(x0, y1, c), At(x1, y1, c), tx), ty);
        return (Channel(0), Channel(1), Channel(2));
    }

    private byte At(int x, int y, int c) => Pixels[(((y * Width) + x) * 3) + c];

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static byte Mix(byte under, byte over, double a) => ToByte(under + ((over - under) * a));

    public static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}

public readonly record struct Rgb(byte R, byte G, byte B);
