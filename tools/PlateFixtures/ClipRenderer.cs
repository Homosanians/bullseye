namespace Bullseye.Tools.PlateFixtures;

/// <summary>
/// Raw frames of a short synthetic clip: a vehicle with a plate drives towards the camera across a still scene, with
/// sensor-like noise so an encoder spends a camera's bitrate on it. Seeded and deterministic; the frames go to an
/// encoder (rgb24), the plate's bounds per frame to the labels.
/// </summary>
public sealed class ClipRenderer
{
    private const int NoiseLength = 1 << 16;

    private readonly int _width;
    private readonly int _height;
    private readonly int _frames;
    private readonly byte[] _background;
    private readonly PlateSample _vehicle;
    private readonly sbyte[] _noise;

    public ClipRenderer(int seed, int width, int height, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        _width = width;
        _height = height;
        _frames = frames;

        var random = new Random(PlateRenderer.HashCode(seed, -1));
        var scene = new RgbImage(width, height);
        for (int y = 0; y < height; y++)
        {
            byte v = RgbImage.ToByte(150 - (60.0 * y / height));
            scene.FillRect(0, y, width, y + 1, new Rgb(v, (byte)Math.Min(255, v + 10), v), 1);
        }

        for (int i = 0; i < 40; i++)
        {
            double x = random.NextDouble() * width, y = random.NextDouble() * height * 0.5;
            double w = width * (0.02 + (random.NextDouble() * 0.1)), h = height * (0.05 + (random.NextDouble() * 0.2));
            scene.FillRect(x, y, x + w, y + h, new Rgb((byte)random.Next(40, 200), (byte)random.Next(40, 200), (byte)random.Next(40, 200)), 0.8);
        }

        PlateRenderer.Finish(scene, 1, 1, 6, random);
        _background = scene.Pixels;
        _vehicle = PlateRenderer.RenderVehicle(seed, 0, 960, 720, 72);
        _noise = new sbyte[NoiseLength];
        for (int i = 0; i < NoiseLength; i++)
        {
            _noise[i] = (sbyte)random.Next(-4, 5);
        }
    }

    public string Text => _vehicle.Text;

    /// <summary>Frame <paramref name="index"/> into <paramref name="frame"/> (width x height x 3). Returns the plate's bounds on it.</summary>
    public Box Render(int index, byte[] frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Array.Copy(_background, frame, _background.Length);

        // The vehicle grows from a quarter to most of the frame height and drifts from left of centre to the centre.
        double t = _frames == 1 ? 1 : index / (double)(_frames - 1);
        double scale = (_height * (0.25 + (0.55 * t))) / _vehicle.Image.Height;
        double w = _vehicle.Image.Width * scale, h = _vehicle.Image.Height * scale;
        double left = (_width * (0.15 + (0.2 * t))) - (w * 0.1 * (1 - t));
        double top = (_height * 0.95) - h;
        RgbImage car = _vehicle.Image;
        int x0 = Math.Max(0, (int)left), x1 = Math.Min(_width, (int)(left + w));
        int y0 = Math.Max(0, (int)top), y1 = Math.Min(_height, (int)(top + h));
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                if (car.Sample((x + 0.5 - left) / scale, (y + 0.5 - top) / scale) is { } s)
                {
                    int i = ((y * _width) + x) * 3;
                    frame[i] = RgbImage.ToByte(s.R);
                    frame[i + 1] = RgbImage.ToByte(s.G);
                    frame[i + 2] = RgbImage.ToByte(s.B);
                }
            }
        }

        int offset = (int)((uint)(index * 40503) % NoiseLength);
        for (int i = 0; i < frame.Length; i++)
        {
            frame[i] = (byte)Math.Clamp(frame[i] + _noise[(i + offset) & (NoiseLength - 1)], 0, 255);
        }

        return _vehicle.Plate.Scale(scale, left, top);
    }
}
