using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;
using Bullseye.Tools.PlateFixtures;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// A tilted plate read a second time rotated back to level: its slope measured from its rows, the family keeping the read that fits a
/// format, the surer when both do. Rendered and invented plates only.
/// </summary>
public sealed class PlateStraighteningTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(15)]
    [InlineData(-15)]
    [InlineData(0)]
    public void The_slope_of_a_rendered_plate_is_measured_within_a_degree(double degrees)
    {
        (byte[] bgr, int width, int height, PixelRect box) = Rendered(degrees);

        double slope = PlateStraightening.Slope(bgr, width, height, box);

        Assert.InRange(slope, degrees - 1, degrees + 1);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4.5, false)]
    [InlineData(-4.5, false)]
    [InlineData(5, true)]
    [InlineData(-12, true)]
    public void Only_a_plate_tilted_at_least_the_least_slope_is_read_twice(double slope, bool twice)
    {
        Assert.Equal(PlateStraightening.MinSlope, 5);
        Assert.Equal(twice, PlateStraightening.Straightens(slope));
    }

    [Fact]
    public void The_levelled_picture_of_a_tilted_plate_is_the_level_plate()
    {
        // The same plate rendered level and at 15 degrees: levelled, the tilted one's reader picture is close to the level one's.
        (byte[] levelBgr, int width, int height, PixelRect levelBox) = Rendered(0);
        (byte[] tiltedBgr, _, _, PixelRect tiltedBox) = Rendered(15);
        byte[] level = new byte[128 * 64 * 3], levelled = new byte[128 * 64 * 3], plain = new byte[128 * 64 * 3];
        PlateStraightening.Stretch(levelBgr, width, height, levelBox, 0, level, 128, 64);
        PlateStraightening.Stretch(tiltedBgr, width, height, tiltedBox, PlateStraightening.Slope(tiltedBgr, width, height, tiltedBox), levelled, 128, 64);
        PlateOcrFamily.Stretch(tiltedBgr, width, PlateOcrFamily.Widen(tiltedBox, width, height), plain, 128, 64);

        // Not equal: the levelled band is a little taller than the level plate's own box.
        Assert.True(Difference(level, levelled) < Difference(level, plain) * 0.7, $"levelled {Difference(level, levelled):0.0}, plain {Difference(level, plain):0.0}");
    }

    [Fact]
    public void A_levelled_read_that_fits_a_format_is_kept_over_a_plain_read_that_fits_none()
    {
        // Tilted, the plain read loses the first letter; levelled, it reads the whole plate.
        using ITier2Models models = Family(plain: ("12W", 0.95), levelled: ("Q12W", 0.8)).Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(), default));

        // Marked unsure: half of such fits were wrong on plate crops, so it is kept, searchable and shown, but never alerts.
        Assert.Equal("""{"text":"Q12W","format":"zz-car","country":"ZZ","unsure":true}""", read.ValueJson);
        Assert.Equal(0.8, read.Confidence, 6);
    }

    [Fact]
    public void A_job_with_a_frame_only_its_levelled_read_fitted_concludes_unsure()
    {
        using ITier2Models models = Family(plain: ("12W", 0.95), levelled: ("Q12W", 0.99)).Load(default);
        List<Tier2Finding> found = [.. models.Run(Frame(), default), .. models.Run(Frame(), default)];

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Equal(2, concluded.Count);
        Assert.All(concluded, conclusion => Assert.Contains($"\"{PlateModule.UnsureKey}\":true", conclusion.ValueJson, StringComparison.Ordinal));
    }

    [Fact]
    public void A_box_on_a_learned_place_that_only_its_levelled_read_fitted_is_set_aside_as_on_screen_text()
    {
        using ITier2Models models = Family(plain: ("12W", 0.95), levelled: ("Q12W", 0.99)).Load(default);
        List<string> hits = [];

        IReadOnlyList<Tier2Finding> found = models.Run(
            Frame() with { Ignored = [new Tier2Ignored("p1", new PixelRect(800, 600, 160, 40))], IgnoredHit = hits.Add }, default);

        Assert.Empty(found);
        Assert.Equal(["p1"], hits);
    }

    [Fact]
    public void A_plain_read_that_fits_is_not_marked_unsure()
    {
        using ITier2Models models = Family(plain: ("Q12W", 0.9), levelled: ("Q13W", 0.99)).Load(default);

        Assert.DoesNotContain(PlateModule.UnsureKey, Assert.Single(models.Run(Frame(), default)).ValueJson, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_read_that_fits_is_kept_over_a_surer_levelled_one()
    {
        // A right plain fit at 0.85 never loses to a wrong levelled fit at 0.9, which could alert; the plate is not even read again.
        var reader = new TwoReads(("Q12W", 0.85), ("Q13W", 0.9));
        using ITier2Models models = new PlateTier2Family(_ => new PlateStages(new OnePlate(), reader), Invented).Load(default);

        Assert.Contains("\"text\":\"Q12W\"", Assert.Single(models.Run(Frame(), default)).ValueJson, StringComparison.Ordinal);
        Assert.Equal(0, reader.Levelled);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(24)]
    public void The_slope_of_a_small_rendered_plate_is_measured_within_two_degrees(int plateHeight)
    {
        (byte[] bgr, int width, int height, PixelRect box) = Rendered(12, plateHeight);

        Assert.InRange(PlateStraightening.Slope(bgr, width, height, box), 10, 14);
    }

    [Fact]
    public void A_levelled_read_that_fits_no_format_never_replaces_the_plain_read()
    {
        using ITier2Models models = Family(plain: ("QQ1QW", 0.6), levelled: ("QQ1QWW", 0.99)).Load(default);

        Assert.Contains("\"text\":\"QQ1QW\"", Assert.Single(models.Run(Frame(), default)).ValueJson, StringComparison.Ordinal);
    }

    [Fact]
    public void A_level_plate_is_read_once()
    {
        using ITier2Models models = Family(plain: ("Q12W", 0.9), levelled: null).Load(default);

        Assert.Contains("\"text\":\"Q12W\"", Assert.Single(models.Run(Frame(), default)).ValueJson, StringComparison.Ordinal);
    }

    [Fact]
    public void The_kept_levelled_read_is_the_one_the_frames_pool()
    {
        // Two frames, each kept levelled: the consensus pools the levelled reads, not the plain ones.
        using ITier2Models models = Family(plain: ("12W", 0.95), levelled: ("Q12W", 0.8)).Load(default);
        List<Tier2Finding> found = [.. models.Run(Frame(), default), .. models.Run(Frame(), default)];

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Equal(2, concluded.Count);
        Assert.Contains("\"text\":\"Q12W\"", concluded[1].ValueJson, StringComparison.Ordinal);
    }

    private static double Difference(byte[] a, byte[] b) => a.Zip(b, (x, y) => (double)Math.Abs(x - y)).Average();

    /// <summary>A rendered plate on a grey ground, rotated by <paramref name="degrees"/>, and its box as a detector would give it.</summary>
    private static (byte[] Bgr, int Width, int Height, PixelRect Box) Rendered(double degrees, int plateHeight = 40)
    {
        const int Width = 400, Height = 300;
        var image = new RgbImage(Width, Height);
        image.Fill(new Rgb(90, 90, 96));
        RgbImage plate = PlateRenderer.RenderPlate("Q12 WK34", plateHeight, new Random(7));
        Box box = PlateRenderer.Place(image, plate, Width / 2.0, Height / 2.0, degrees * Math.PI / 180, 0);
        byte[] bgr = new byte[image.Pixels.Length];
        for (int p = 0; p < bgr.Length; p += 3)
        {
            bgr[p] = image.Pixels[p + 2];
            bgr[p + 1] = image.Pixels[p + 1];
            bgr[p + 2] = image.Pixels[p];
        }

        var rect = new PixelRect((int)box.X0, (int)box.Y0, (int)Math.Ceiling(box.X1 - box.X0), (int)Math.Ceiling(box.Y1 - box.Y0));
        return (bgr, Width, Height, rect);
    }

    private static PlateTier2Family Family((string Text, double Confidence) plain, (string Text, double Confidence)? levelled) =>
        new(_ => new PlateStages(new OnePlate(), new TwoReads(plain, levelled)), Invented);

    private static Tier2Frame Frame()
    {
        const int Width = 1920, Height = 1080;
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 90, new byte[160 * 90]));
        var settings = new Dictionary<string, string> { [SettingPaths.PlateFormats] = """["zz-car"]""" };
        return new Tier2Frame(frame, new CutOutArea(new PixelRect(500, 200, 800, 800), 0.48f), T0) { Settings = settings };
    }

    /// <summary>An invented format: a letter, two digits, a letter (ZZ).</summary>
    private static readonly IReadOnlyList<PlateFormat> Invented = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car")));

    private sealed class OnePlate : IPlateFinder
    {
        public string Model => "one";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation) =>
            [new PlateBox(new PixelRect(800, 600, 160, 40), 0.9)];

        public void Dispose()
        {
        }
    }

    /// <summary>Reads the plate plain as one invented text and levelled as another (none: a level plate).</summary>
    private sealed class TwoReads((string Text, double Confidence) plain, (string Text, double Confidence)? levelled) : IPlateReader
    {
        public string Model => "two";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) =>
            FakePlateFamily.Output(plain.Text, plain.Confidence, 10);

        /// <summary>How many times the plate was read levelled.</summary>
        public int Levelled { get; private set; }

        public PlateOutput? ReadLevelled(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            Levelled++;
            return levelled is { } read ? FakePlateFamily.Output(read.Text, read.Confidence, 10) : null;
        }

        public void Dispose()
        {
        }
    }
}
