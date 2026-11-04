namespace Bullseye.Tools.PlateFixtures;

/// <summary>
/// Renders synthetic plates in made-up formats onto synthetic vehicle pictures. Everything comes from one seed: the same
/// seed and index give the same picture, byte for byte, on the same runtime (System.Random with a seed and plain arithmetic;
/// other platforms are expected to agree but that is not tested).
/// </summary>
public static class PlateRenderer
{
    /// <summary>
    /// Made-up formats, not modelled on any jurisdiction: L is a letter, D a digit, a space is a gap on the plate (and
    /// not part of the text).
    /// </summary>
    public static readonly string[] Formats = ["LDL DLDL", "DDLLL DD", "LLD DDDL"];

    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string Digits = "0123456789";

    /// <summary>A plate text of one of <see cref="Formats"/>, with its gaps.</summary>
    public static string PlateText(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        string format = Formats[random.Next(Formats.Length)];
        return string.Concat(format.Select(c => c switch
        {
            'L' => Letters[random.Next(Letters.Length)],
            'D' => Digits[random.Next(Digits.Length)],
            _ => ' ',
        }));
    }

    /// <summary>The plate on its own, <paramref name="height"/> pixels high, in one of a few colour styles.</summary>
    public static RgbImage RenderPlate(string spaced, int height, Random random)
    {
        ArgumentNullException.ThrowIfNull(spaced);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 8);

        (Rgb background, Rgb ink) = random.Next(3) switch
        {
            0 => (new Rgb(240, 240, 232), new Rgb(20, 20, 24)),
            1 => (new Rgb(236, 200, 40), new Rgb(16, 16, 16)),
            _ => (new Rgb(225, 232, 240), new Rgb(24, 32, 90)),
        };
        bool band = random.Next(2) == 0;

        double glyphHeight = height * 0.66;
        double scale = glyphHeight / StrokeFont.CellHeight;
        double advance = (StrokeFont.CellWidth + 1.6) * scale;
        double gap = advance * 0.55;
        double textWidth = spaced.Sum(c => c == ' ' ? gap : advance) - (1.6 * scale);
        double bandWidth = band ? height * 0.42 : 0;
        double margin = height * 0.22;
        int width = (int)Math.Ceiling(textWidth + bandWidth + (2 * margin));

        var plate = new RgbImage(width, height);
        plate.Fill(background);
        double border = Math.Max(1, height * 0.05);
        Rgb rim = new(40, 40, 40);
        plate.FillRect(0, 0, width, border, rim, 1);
        plate.FillRect(0, height - border, width, height, rim, 1);
        plate.FillRect(0, 0, border, height, rim, 1);
        plate.FillRect(width - border, 0, width, height, rim, 1);
        if (band)
        {
            plate.FillRect(border, border, border + bandWidth, height - border, new Rgb(30, 60, 160), 1);
        }

        double thickness = Math.Max(1, glyphHeight * 0.12);
        var coverage = new double[width * height];
        double x = margin + bandWidth;
        double y = (height - glyphHeight) / 2;
        foreach (char c in spaced)
        {
            if (c == ' ')
            {
                x += gap;
                continue;
            }

            foreach (double[] stroke in StrokeFont.Strokes(c))
            {
                for (int i = 0; i + 3 < stroke.Length; i += 2)
                {
                    Segment(coverage, width, height, x + (stroke[i] * scale), y + (stroke[i + 1] * scale),
                        x + (stroke[i + 2] * scale), y + (stroke[i + 3] * scale), thickness / 2);
                }
            }

            x += advance;
        }

        for (int py = 0; py < height; py++)
        {
            for (int px = 0; px < width; px++)
            {
                plate.Blend(px, py, ink, coverage[(py * width) + px]);
            }
        }

        return plate;
    }

    /// <summary>
    /// One vehicle picture (the kind of cut-out tier 2 reads: a vehicle filling most of it) with its plate.
    /// <paramref name="plateHeight"/> is the plate's height in pixels before the small rotation.
    /// </summary>
    public static PlateSample RenderVehicle(int seed, int index, int width, int height, int plateHeight)
    {
        var random = new Random(HashCode(seed, index));
        string spaced = PlateText(random);

        var image = new RgbImage(width, height);
        int ground = random.Next(70, 150);
        for (int y = 0; y < height; y++)
        {
            byte v = RgbImage.ToByte(ground + (40.0 * y / height));
            image.FillRect(0, y, width, y + 1, new Rgb(v, v, (byte)Math.Min(255, v + 6)), 1);
        }

        // The car: a body, a darker glass area, lamps, a bumper. Proportions vary a little.
        Rgb body = new((byte)random.Next(20, 230), (byte)random.Next(20, 230), (byte)random.Next(20, 230));
        double bx0 = width * (0.06 + (random.NextDouble() * 0.06));
        double bx1 = width * (0.94 - (random.NextDouble() * 0.06));
        double by0 = height * (0.10 + (random.NextDouble() * 0.08));
        double by1 = height * (0.86 + (random.NextDouble() * 0.06));
        image.FillRect(bx0, by0 + ((by1 - by0) * 0.35), bx1, by1, body, 1);
        image.FillRect(bx0 + ((bx1 - bx0) * 0.12), by0, bx1 - ((bx1 - bx0) * 0.12), by0 + ((by1 - by0) * 0.38), body, 1);
        image.FillRect(bx0 + ((bx1 - bx0) * 0.17), by0 + ((by1 - by0) * 0.05), bx1 - ((bx1 - bx0) * 0.17), by0 + ((by1 - by0) * 0.33), new Rgb(30, 40, 50), 0.9);
        double lampY = by0 + ((by1 - by0) * 0.45);
        image.FillRect(bx0 + 4, lampY, bx0 + ((bx1 - bx0) * 0.18), lampY + ((by1 - by0) * 0.08), new Rgb(235, 235, 210), 1);
        image.FillRect(bx1 - ((bx1 - bx0) * 0.18), lampY, bx1 - 4, lampY + ((by1 - by0) * 0.08), new Rgb(235, 235, 210), 1);
        image.FillRect(bx0, by1 - ((by1 - by0) * 0.12), bx1, by1, new Rgb(25, 25, 25), 1);

        RgbImage plate = RenderPlate(spaced, plateHeight, random);
        double angle = (random.NextDouble() - 0.5) * 12 * Math.PI / 180;
        double shear = (random.NextDouble() - 0.5) * 0.2;
        double cx = ((bx0 + bx1) / 2) + ((random.NextDouble() - 0.5) * (bx1 - bx0) * 0.2);
        double cy = by0 + ((by1 - by0) * (0.68 + (random.NextDouble() * 0.08)));
        Box box = Place(image, plate, cx, cy, angle, shear);

        double gain = 0.6 + (random.NextDouble() * 0.6);
        int blur = random.Next(3);
        double noise = random.NextDouble() * 8;
        Finish(image, gain, blur, noise, random);

        return new PlateSample(image, spaced.Replace(" ", string.Empty, StringComparison.Ordinal), spaced, box, plateHeight);
    }

    /// <summary>Draws <paramref name="plate"/> centred at (cx, cy), rotated and sheared. Returns the plate's bounds on the picture.</summary>
    public static Box Place(RgbImage image, RgbImage plate, double cx, double cy, double angle, double shear)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(plate);

        // Forward: plate point p (centred) -> R * S * p + c. Inverse for sampling.
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double a = cos, b = (cos * shear) - sin, c = sin, d = (sin * shear) + cos;
        double det = (a * d) - (b * c);
        double ia = d / det, ib = -b / det, ic = -c / det, id = a / det;

        double hw = plate.Width / 2.0, hh = plate.Height / 2.0;
        double[] xs = [-hw, hw, hw, -hw];
        double[] ys = [-hh, -hh, hh, hh];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < 4; i++)
        {
            double x = cx + (a * xs[i]) + (b * ys[i]);
            double y = cy + (c * xs[i]) + (d * ys[i]);
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        for (int y = Math.Max(0, (int)minY - 1); y < Math.Min(image.Height, (int)maxY + 2); y++)
        {
            for (int x = Math.Max(0, (int)minX - 1); x < Math.Min(image.Width, (int)maxX + 2); x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double px = (ia * dx) + (ib * dy) + hw;
                double py = (ic * dx) + (id * dy) + hh;
                if (plate.Sample(px, py) is { } s)
                {
                    double edge = Math.Clamp(Math.Min(Math.Min(px, plate.Width - px), Math.Min(py, plate.Height - py)) + 0.5, 0, 1);
                    image.Blend(x, y, new Rgb(RgbImage.ToByte(s.R), RgbImage.ToByte(s.G), RgbImage.ToByte(s.B)), edge);
                }
            }
        }

        return new Box(Math.Max(0, minX), Math.Max(0, minY), Math.Min(image.Width, maxX), Math.Min(image.Height, maxY));
    }

    /// <summary>Light, box blur passes and noise: the camera's part.</summary>
    public static void Finish(RgbImage image, double gain, int blurPasses, double noiseSigma, Random random)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(random);
        for (int pass = 0; pass < blurPasses; pass++)
        {
            BoxBlur(image);
        }

        byte[] p = image.Pixels;
        for (int i = 0; i < p.Length; i++)
        {
            double n = noiseSigma == 0 ? 0 : Gaussian(random) * noiseSigma;
            p[i] = RgbImage.ToByte((p[i] * gain) + n);
        }
    }

    private static void BoxBlur(RgbImage image)
    {
        byte[] src = (byte[])image.Pixels.Clone();
        int w = image.Width, h = image.Height;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                for (int ch = 0; ch < 3; ch++)
                {
                    int sum = 0, n = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy;
                        if ((uint)yy >= (uint)h)
                        {
                            continue;
                        }

                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx;
                            if ((uint)xx < (uint)w)
                            {
                                sum += src[(((yy * w) + xx) * 3) + ch];
                                n++;
                            }
                        }
                    }

                    image.Pixels[(((y * w) + x) * 3) + ch] = (byte)((sum + (n / 2)) / n);
                }
            }
        }
    }

    private static double Gaussian(Random random)
    {
        double u1 = 1.0 - random.NextDouble();
        double u2 = random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static void Segment(double[] coverage, int width, int height, double x0, double y0, double x1, double y1, double half)
    {
        int left = Math.Max(0, (int)Math.Floor(Math.Min(x0, x1) - half - 1));
        int right = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(x0, x1) + half + 1));
        int top = Math.Max(0, (int)Math.Floor(Math.Min(y0, y1) - half - 1));
        int bottom = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(y0, y1) + half + 1));
        double vx = x1 - x0, vy = y1 - y0;
        double length2 = (vx * vx) + (vy * vy);
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                double px = x + 0.5 - x0, py = y + 0.5 - y0;
                double t = length2 == 0 ? 0 : Math.Clamp(((px * vx) + (py * vy)) / length2, 0, 1);
                double ex = px - (t * vx), ey = py - (t * vy);
                double cover = Math.Clamp(half + 0.5 - Math.Sqrt((ex * ex) + (ey * ey)), 0, 1);
                int i = (y * width) + x;
                if (cover > coverage[i])
                {
                    coverage[i] = cover;
                }
            }
        }
    }

    /// <summary>A stable mix of the seed and the index (string.GetHashCode and HashCode are randomised per process).</summary>
    public static int HashCode(int seed, int index) => unchecked((seed * 1_000_003) ^ (index * 7919) ^ 0x5bd1e995);
}

/// <summary>A rectangle in pixels, x0 and y0 inclusive.</summary>
public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public double Height => Y1 - Y0;

    public Box Scale(double s, double dx, double dy) => new((X0 * s) + dx, (Y0 * s) + dy, (X1 * s) + dx, (Y1 * s) + dy);
}

/// <summary>A rendered vehicle picture, its plate text (no gaps) and spaced text, the plate's bounds and its nominal height.</summary>
public sealed record PlateSample(RgbImage Image, string Text, string Spaced, Box Plate, int PlateHeight);
