using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Tests.Unit.AiDomain;

/// <summary>
/// Grey planes for the motion tests, from a fixed seed: a still textured scene with per-frame noise, on which a
/// block can be drawn, a thin strand can flicker and the light can be switched. One buffer is reused frame after
/// frame, as the decoder's pooled buffer is.
/// </summary>
internal sealed class SyntheticPlanes
{
    public const int Width = 160, Height = 90;

    private readonly byte[] _scene = new byte[Width * Height];
    private readonly byte[] _pixels = new byte[Width * Height];
    private readonly Random _random;

    public SyntheticPlanes(int seed = 1234)
    {
        _random = new Random(seed);
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                // A soft gradient with a coarse checker on it: texture, but nothing that moves.
                int checker = ((x / 8) + (y / 8)) % 2 == 0 ? 12 : -12;
                _scene[(y * Width) + x] = (byte)(70 + (x / 4) + (y / 3) + checker);
            }
        }
    }

    /// <summary>Uniform noise of ± this many grey levels on every pixel, new on every frame.</summary>
    public int Noise { get; set; } = 8;

    /// <summary>The share of pixels (0..1) that also get an isolated spike of ± <see cref="SpikeSize"/>, as sensor sparkle.</summary>
    public double SpikeShare { get; set; }

    public int SpikeSize { get; set; } = 60;

    /// <summary>Added to every pixel (clamped): a light switched on, or IR switching.</summary>
    public int Light { get; set; }

    /// <summary>Multiplies the scene before the light is added: an exposure or gain change, bright surfaces changing most.</summary>
    public double Gain { get; set; } = 1;

    /// <summary>Added to the columns left of <c>Width</c> only: a lamp, or exposure settling, over part of the picture.</summary>
    public (int Width, int Delta)? Patch { get; set; }

    /// <summary>
    /// Renders the next frame. <paramref name="block"/> is a solid rectangle (left, top, width, height, grey level);
    /// <paramref name="softBlock"/> is a pyramid (centre x, centre y, radius, peak contrast above the scene);
    /// <paramref name="strandX"/> is a one-pixel vertical line that is on in odd frames only.
    /// </summary>
    public GreyPlane Next(
        (double Left, double Top, int Width, int Height, byte Level)? block = null,
        (int X, int Y, int Radius, int Peak)? softBlock = null,
        int? strandX = null,
        bool strandOn = false)
    {
        for (int i = 0; i < _pixels.Length; i++)
        {
            int value = (int)Math.Round(_scene[i] * Gain) + Light + _random.Next(-Noise, Noise + 1);
            if (Patch is { } patch && i % Width < patch.Width)
            {
                value += patch.Delta;
            }

            if (SpikeShare > 0 && _random.NextDouble() < SpikeShare)
            {
                value += _random.Next(2) == 0 ? SpikeSize : -SpikeSize;
            }

            _pixels[i] = (byte)Math.Clamp(value, 0, 255);
        }

        if (block is { } b)
        {
            int left = (int)Math.Round(b.Left), top = (int)Math.Round(b.Top);
            for (int y = Math.Max(0, top); y < Math.Min(Height, top + b.Height); y++)
            {
                for (int x = Math.Max(0, left); x < Math.Min(Width, left + b.Width); x++)
                {
                    _pixels[(y * Width) + x] = (byte)Math.Clamp(b.Level + _random.Next(-Noise, Noise + 1), 0, 255);
                }
            }
        }

        if (softBlock is { } s)
        {
            for (int y = Math.Max(0, s.Y - s.Radius); y <= Math.Min(Height - 1, s.Y + s.Radius); y++)
            {
                for (int x = Math.Max(0, s.X - s.Radius); x <= Math.Min(Width - 1, s.X + s.Radius); x++)
                {
                    int distance = Math.Max(Math.Abs(x - s.X), Math.Abs(y - s.Y));
                    int lift = s.Peak * (s.Radius - distance) / s.Radius;
                    int i = (y * Width) + x;
                    _pixels[i] = (byte)Math.Clamp(_pixels[i] + lift, 0, 255);
                }
            }
        }

        if (strandX is { } sx && strandOn)
        {
            for (int y = 0; y < Height; y++)
            {
                _pixels[(y * Width) + sx] = 250;
            }
        }

        return new GreyPlane(Width, Height, _pixels);
    }
}
