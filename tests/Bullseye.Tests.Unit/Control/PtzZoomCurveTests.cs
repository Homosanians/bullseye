using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// A textured scene that is continuous (smooth noise at several sizes, as a real scene has detail at every size), so a picture of it can be taken at any
/// fractional offset and scale: a camera's live picture as the AI host keeps it, 64 by 36 grey.
/// </summary>
internal static class SyntheticScene
{
    public const int Width = 64;
    public const int Height = 36;

    /// <summary>
    /// The sizes of the noise's cells, in pixels of the widest picture, each half the one before: detail at every size, so that a picture zoomed in 30 times
    /// still has texture.
    /// </summary>
    private static readonly double[] Cells = [40, 20, 10, 5, 2.5, 1.25, 0.625, 0.3125, 0.15625, 0.078125];

    /// <summary>A cell smaller than this many pixels of the picture is averaged away by the camera's pixels, and left out.</summary>
    private const double LeastCell = 2.5;

    /// <summary>The scene's brightness at a point of the world (pixels of the widest picture) as a picture <paramref name="narrowing"/> times narrower shows it, about -2 to 2.</summary>
    public static double At(double x, double y, double narrowing = 1)
    {
        double sum = 0;
        int used = 0;
        for (int octave = 0; octave < Cells.Length && used < 5; octave++)
        {
            double cell = Cells[octave];
            if (cell * narrowing < LeastCell || cell * narrowing > 40)
            {
                continue;
            }

            sum += Noise(x / cell, y / cell, octave);
            used++;
        }

        return sum;
    }

    /// <summary>Value noise: a random value at each whole point, blended smoothly between them; -1..1.</summary>
    private static double Noise(double x, double y, int seed)
    {
        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        double fx = Smooth(x - x0);
        double fy = Smooth(y - y0);
        double top = Lerp(Lattice(x0, y0, seed), Lattice(x0 + 1, y0, seed), fx);
        double bottom = Lerp(Lattice(x0, y0 + 1, seed), Lattice(x0 + 1, y0 + 1, seed), fx);
        return Lerp(top, bottom, fy);
    }

    private static double Smooth(double t) => t * t * t * ((t * ((t * 6) - 15)) + 10);

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static double Lattice(int x, int y, int seed)
    {
        uint h = unchecked(((uint)x * 73856093u) ^ ((uint)y * 19349663u) ^ ((uint)seed * 83492791u));
        h ^= h >> 13;
        h = unchecked(h * 0x5bd1e995u);
        h ^= h >> 15;
        return ((h & 0xffff) / 32767.5) - 1;
    }

    /// <summary>
    /// The picture of the scene centred on (<paramref name="centreX"/>, <paramref name="centreY"/>) of the world, <paramref name="narrowing"/> times narrower
    /// than the widest (each pixel spans less of the world), grey levels about 128 ± 80.
    /// </summary>
    public static PictureSample Picture(double centreX, double centreY, double narrowing = 1, DateTimeOffset? at = null)
    {
        byte[] grey = new byte[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                double wx = centreX + ((x - (Width / 2.0)) / narrowing);
                double wy = centreY + ((y - (Height / 2.0)) / narrowing);
                grey[(y * Width) + x] = (byte)Math.Clamp(128 + (40 * At(wx, wy, narrowing)), 0, 255);
            }
        }

        return new PictureSample(Width, Height, grey, at ?? DateTimeOffset.UtcNow);
    }

    /// <summary>A picture with nothing in it.</summary>
    public static PictureSample Flat(byte level = 90) => new(Width, Height, Enumerable.Repeat(level, Width * Height).ToArray(), DateTimeOffset.UtcNow);
}

/// <summary>
/// The camera's zoom curve: the phase correlation that measures how far a small turn shifts the picture, and the curve of narrowings it gives (decision: the
/// ), read between and beyond its points, with the 1 + 7 × level guess where none was measured.
/// </summary>
public class PtzZoomCurveTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(-7.5, 0)]
    [InlineData(10.25, 1.5)]
    [InlineData(12.7, -2.3)]
    [InlineData(-15.4, 0.6)]
    [InlineData(-13.9, 0.2)]
    public void Phase_correlation_finds_a_known_shift_within_half_a_pixel(double dx, double dy)
    {
        PictureSample before = SyntheticScene.Picture(200, 100);

        // The camera turned left by dx: the scene's content shows dx further right.
        PictureSample after = SyntheticScene.Picture(200 - dx, 100 - dy);

        PictureOffset offset = PhaseCorrelation.Shift(before, after)!.Value;

        Assert.True(offset.Sure, $"confidence {offset.Confidence}");
        Assert.InRange(offset.X, dx - 0.5, dx + 0.5);
        Assert.InRange(offset.Y, dy - 0.5, dy + 0.5);
    }

    [Fact]
    public void A_noisy_picture_still_gives_its_shift()
    {
        var random = new Random(3);
        PictureSample Noisy(PictureSample clean) =>
            clean with { Grey = [.. clean.Grey.Select(level => (byte)Math.Clamp(level + random.Next(-12, 13), 0, 255))] };

        PictureOffset offset = PhaseCorrelation.Shift(Noisy(SyntheticScene.Picture(-40, 7)), Noisy(SyntheticScene.Picture(-40 - 9.6, 7)))!.Value;

        Assert.True(offset.Sure, $"confidence {offset.Confidence}");
        Assert.InRange(offset.X, 9.6 - 0.5, 9.6 + 0.5);
    }

    [Fact]
    public void A_flat_picture_has_no_confidence()
    {
        PictureOffset offset = PhaseCorrelation.Shift(SyntheticScene.Flat(), SyntheticScene.Flat(91))!.Value;

        Assert.Equal(0, offset.Confidence);
        Assert.False(offset.Sure);
    }

    [Fact]
    public void Two_unrelated_pictures_are_not_a_match()
    {
        PictureOffset offset = PhaseCorrelation.Shift(SyntheticScene.Picture(0, 0), SyntheticScene.Picture(5000, -3000, 3.3))!.Value;

        Assert.False(offset.Sure, $"confidence {offset.Confidence}");
    }

    [Fact]
    public void Pictures_of_different_sizes_are_not_compared()
    {
        var small = new PictureSample(32, 18, new byte[32 * 18], DateTimeOffset.UtcNow);

        Assert.Null(PhaseCorrelation.Shift(SyntheticScene.Picture(0, 0), small));
    }

    [Fact]
    public void The_guess_is_one_plus_seven_times_the_level()
    {
        NarrowingCurve guess = NarrowingCurve.Guess;

        Assert.False(guess.Measured);
        Assert.Equal(1, guess.At(null));
        Assert.Equal(1, guess.At(0));
        Assert.Equal(4.5, guess.At(0.5), 9);
        Assert.Equal(8, guess.At(1));
        Assert.Equal(8, guess.Most);
        Assert.Equal(0.5, guess.LevelFor(4.5), 9);
        Assert.Equal(PtzGeometry.Narrowing(0.3), guess.At(0.3), 9);
    }

    [Fact]
    public void A_measured_curve_is_linear_between_its_points_and_goes_on_at_the_guess_slope_past_the_last()
    {
        NarrowingCurve curve = NarrowingCurve.Of([new(0, 1), new(0.25, 1.4), new(0.5, 2), new(0.75, 2.6)])!;

        Assert.True(curve.Measured);
        Assert.Equal(1.2, curve.At(0.125), 9);
        Assert.Equal(1.7, curve.At(0.375), 9);
        Assert.Equal(2.6 + (7 * 0.15), curve.At(0.9), 9);
        Assert.Equal(2.6 + (7 * 0.25), curve.Most, 9);
        Assert.Equal(2.6, curve.MostMeasured, 9);
        Assert.Equal(0.375, curve.LevelFor(1.7), 9);
        Assert.Equal(0.9, curve.LevelFor(2.6 + (7 * 0.15)), 9);
        Assert.Equal(0, curve.LevelFor(0.5));
        Assert.Equal(1, curve.LevelFor(99));
    }

    [Fact]
    public void A_curve_measured_part_of_the_way_never_goes_flat()
    {
        NarrowingCurve curve = NarrowingCurve.Of([new(0, 1), new(0.25, 1.5), new(0.5, 2)])!;

        Assert.True(curve.At(0.8) > curve.At(0.5));
        Assert.True(curve.Most > curve.At(0.8));
        Assert.True(curve.LevelFor(curve.At(0.8) * 1.2) > 0.8);
    }

    [Fact]
    public void A_point_below_the_one_before_is_left_out_not_raised()
    {
        NarrowingCurve curve = NarrowingCurve.Of([new(0, 1), new(0.25, 2), new(0.5, 1.8), new(0.75, 3), new(1, 4)])!;

        Assert.Equal([0, 0.25, 0.75, 1], curve.Points.Select(point => point.Level));
        Assert.DoesNotContain(curve.Points, point => point.Times == 2 && point.Level == 0.5);
    }

    [Fact]
    public void An_inflated_point_is_left_out_and_does_not_lift_the_levels_above_it()
    {
        // A car passing at 0.25 read as 4.5 where the camera narrows 1.5 there: the levels above it read true.
        NarrowingCurve curve = NarrowingCurve.Of([new(0, 1), new(0.25, 4.5), new(0.5, 2), new(0.75, 2.5), new(1, 3)])!;

        Assert.Equal([0, 0.5, 0.75, 1], curve.Points.Select(point => point.Level));
        Assert.Equal(2, curve.At(0.5), 9);
        Assert.Equal(3, curve.Most, 9);
    }

    [Fact]
    public void Too_few_points_are_no_curve_and_the_guess_stands()
    {
        Assert.Null(NarrowingCurve.Of([]));
        Assert.Null(NarrowingCurve.Of([new(0, 1)]));
        Assert.Null(NarrowingCurve.Of([new(0, 1), new(0.5, double.NaN)]));
        Assert.Same(NarrowingCurve.Guess, NarrowingCurve.For(null));
        Assert.Same(NarrowingCurve.Guess, NarrowingCurve.For(new PtzResponse()));
        Assert.True(NarrowingCurve.For(new PtzResponse { ZoomNarrowing = [new(0, 1), new(1, 30)] }).Measured);
    }

    [Fact]
    public void Click_to_move_narrows_by_the_measured_curve()
    {
        var spaces = new PtzRelativeSpaces { Pan = new PtzSpan(-1, 1), Tilt = new PtzSpan(-1, 1) };
        NarrowingCurve threeTimes = NarrowingCurve.Of([new(0, 1), new(1, 3)])!;

        PtzCenterPlan guessed = PtzGeometry.Center(1, 0.5, null, spaces, 1)!;
        PtzCenterPlan measured = PtzGeometry.Center(1, 0.5, null, spaces, 1, threeTimes)!;

        Assert.Equal(0.5 * PtzGeometry.WidePanShare * 2 / 8, guessed.Pan, 9);
        Assert.Equal(0.5 * PtzGeometry.WidePanShare * 2 / 3, measured.Pan, 9);
    }
}
