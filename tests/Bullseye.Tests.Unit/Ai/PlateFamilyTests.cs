using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1f Task 11: the plate module's family, its least height, its vote and the reader's slot decoding. Synthetic texts only.</summary>
public sealed class PlateFamilyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_plate_below_min_height_is_not_read()
    {
        var family = new FakePlateFamily { PlateHeight = 20 };
        using ITier2Models models = family.Load(default);

        IReadOnlyList<Tier2Finding> low = models.Run(Frame(minHeight: "24"), default);
        IReadOnlyList<Tier2Finding> high = models.Run(Frame(minHeight: "20"), default);

        Assert.Empty(low);
        Assert.Single(high);
        Assert.Equal(1, family.ReadCount);
    }

    [Fact]
    public void The_least_height_is_the_catalogue_s_setting()
    {
        Assert.Equal(SettingPaths.PlateMinHeight, PlateModule.MinHeightSetting);
        Assert.Equal(0, PlateTier2Family.MinHeight(new Dictionary<string, string>()));
        Assert.Equal(24, PlateTier2Family.MinHeight(new Dictionary<string, string> { [SettingPaths.PlateMinHeight] = "24" }));
    }

    [Fact]
    public void A_job_s_reads_are_voted_into_one_with_the_picture_of_the_surest_read_that_agrees()
    {
        var family = new FakePlateFamily { Reads = [("AB12CD3", 0.9), ("A812CD3", 0.7), ("AB12CD3", 0.95)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24"), default));
        }

        Tier2Conclusion conclusion = Assert.Single(models.Conclude(found));

        Assert.Equal("""{"text":"AB12CD3"}""", conclusion.ValueJson);
        Assert.Equal(2, conclusion.Finding);
        // The second slot: 'B' (0.9 and 0.95) against '8' (0.7): their squares over the slot's whole weight.
        Assert.Equal(((0.9 * 0.9) + (0.95 * 0.95)) / 2.55, conclusion.Confidence, 6);
    }

    [Fact]
    public void The_track_s_plate_is_read_before_a_neighbour_s_that_scores_higher_outside_its_box()
    {
        var own = new PixelRect(700, 700, 120, 30);
        var neighbour = new PixelRect(1100, 300, 120, 30);
        var stages = new PlateStages(new TwoPlates([new PlateBox(neighbour, 0.95), new PlateBox(own, 0.6)]), new ReadsWhere());
        using ITier2Models models = new PlateTier2Family(_ => stages).Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24") with { Target = new PixelRect(600, 450, 400, 330) }, default));
        Tier2Finding anywhere = Assert.Single(models.Run(Frame(minHeight: "24"), default));

        Assert.Equal(own, read.Crop);
        Assert.Equal(neighbour, anywhere.Crop);
    }

    [Fact]
    public void Outside_the_box_the_plate_overlapping_it_most_wins()
    {
        var box = new PixelRect(0, 0, 100, 100);
        var half = new PlateBox(new PixelRect(80, 50, 40, 10), 0.5);
        var far = new PlateBox(new PixelRect(300, 300, 40, 10), 0.99);

        Assert.Equal(half, PlateTier2Family.Pick([far, half], box));
        Assert.Equal(far, PlateTier2Family.Pick([far, half], null));
        Assert.Null(PlateTier2Family.Pick([], box));
    }

    [Fact]
    public void A_plate_off_the_track_s_box_is_never_the_track_s()
    {
        // Gravel or paint the detector takes for a plate, beside the car: with a box, it is no one's plate.
        var box = new PixelRect(100, 100, 400, 200);
        var gravel = new PlateBox(new PixelRect(700, 450, 60, 20), 0.9);
        var justOutside = new PlateBox(new PixelRect(520, 250, 60, 20), 0.4);

        Assert.Null(PlateTier2Family.Pick([gravel], box));

        // The box is widened by a quarter of its size on each side (100 px here): a plate just past its edge still counts.
        Assert.Equal(justOutside, PlateTier2Family.Pick([gravel, justOutside], box));
        Assert.Equal(0.25, PlateTier2Family.TargetMargin);

        // Without a box, as before: the highest score.
        Assert.Equal(gravel, PlateTier2Family.Pick([gravel, justOutside], null));
    }

    [Theory]
    [InlineData("ZZ42QQB", true)]
    [InlineData("QX7K", true)]
    [InlineData("ZZ9", false)]
    [InlineData("000000", false)]
    [InlineData("088888", false)]
    // Two thirds one character passes: a prized plate of nine may hold one digit six times. Noise like this one is left to the formats.
    [InlineData("O30000", true)]
    [InlineData("1Q1Z11K11", true)]
    [InlineData("Q1111111", false)]
    [InlineData("", false)]
    public void A_read_must_look_like_a_plate(string text, bool plausible)
    {
        Assert.Equal(plausible, PlateTier2Family.Plausible(text));
    }

    [Fact]
    public void A_read_that_cannot_be_a_plate_is_dropped_before_the_vote()
    {
        var family = new FakePlateFamily { Reads = [("000000", 0.9), ("ZZ9", 0.95), ("ZZ42QQB", 0.8)] };
        using ITier2Models models = family.Load(default);

        Assert.Empty(models.Run(Frame(minHeight: "24"), default));
        Assert.Empty(models.Run(Frame(minHeight: "24"), default));
        Tier2Finding kept = Assert.Single(models.Run(Frame(minHeight: "24"), default));

        Assert.Equal("""{"text":"ZZ42QQB"}""", kept.ValueJson);
    }

    [Fact]
    public void A_job_that_read_nothing_concludes_nothing()
    {
        using ITier2Models models = new FakePlateFamily().Load(default);

        Assert.Empty(models.Conclude([]));
    }

    [Fact]
    public void The_models_name_both_files_and_unload_both()
    {
        var family = new FakePlateFamily();
        ITier2Models models = family.Load(default);

        Assert.Equal("fake-plate-detect+fake-plate-ocr", models.Model);
        Assert.Equal("plates", family.ModuleId);
        Assert.Equal(800, family.MaxCutOutSide);
        models.Dispose();
        Assert.Equal(1, family.Unloads);
    }

    [Fact]
    public void Each_slot_reads_as_its_likeliest_character_with_its_probability()
    {
        const string Alphabet = "AB1_";
        float[] output =
        [
            0.10f, 0.80f, 0.05f, 0.05f, // B
            0.20f, 0.10f, 0.60f, 0.10f, // 1
            0.01f, 0.01f, 0.01f, 0.97f, // pad
        ];

        PlateRead read = PlateOcrFamily.Decode(output, Alphabet, 3, '_');

        Assert.Equal("B1", read.Text);
        Assert.Equal(0.6, read.Confidence, 5);
        Assert.Throws<ArgumentException>(() => PlateOcrFamily.Decode(output.AsSpan(1), Alphabet, 3, '_'));
    }

    [Fact]
    public void The_reader_gets_the_box_four_percent_wider_on_each_side_inside_the_frame()
    {
        Assert.Equal(new PixelRect(96, 48, 108, 34), PlateOcrFamily.Widen(new PixelRect(100, 50, 100, 30), 1920, 1080));
        Assert.Equal(new PixelRect(0, 0, 104, 32), PlateOcrFamily.Widen(new PixelRect(0, 0, 100, 30), 1920, 1080));
    }

    [Fact]
    public void Detector_rows_come_back_in_the_frame_s_pixels_best_first_above_the_floor()
    {
        // A 768 x 768 cut-out at (100, 200) letterboxed to 384: half scale, no padding.
        Bullseye.Ai.Domain.Detection.Letterbox letterbox = Bullseye.Ai.Domain.Detection.Letterbox.For(768, 768, 384, 384, "letterbox");
        float[] rows =
        [
            0, 10, 20, 60, 35, 0, 0.5f,
            0, 100, 100, 150, 120, 0, 0.9f,
            0, 1, 1, 2, 2, 0, 0.1f,
        ];

        IReadOnlyList<PlateBox> boxes = PlateDetectorFamily.Decode(rows, letterbox, new PixelRect(100, 200, 768, 768));

        Assert.Equal(2, boxes.Count);
        Assert.Equal(new PixelRect(300, 400, 100, 40), boxes[0].Rect);
        Assert.Equal(new PixelRect(120, 240, 100, 30), boxes[1].Rect);
    }

    private static Tier2Frame Frame(string minHeight)
    {
        const int Width = 1920, Height = 1080;
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 90, new byte[160 * 90]));
        return new Tier2Frame(frame, new CutOutArea(new PixelRect(500, 200, 800, 800), 0.48f), T0)
        {
            Settings = new Dictionary<string, string> { [SettingPaths.PlateMinHeight] = minHeight },
        };
    }

    /// <summary>Finds the plates it was made with.</summary>
    private sealed class TwoPlates(IReadOnlyList<PlateBox> plates) : IPlateFinder
    {
        public string Model => "two";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation) => plates;

        public void Dispose()
        {
        }
    }

    /// <summary>Reads any plate as one synthetic text.</summary>
    private sealed class ReadsWhere : IPlateReader
    {
        public string Model => "where";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateRead Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => PlateVoteTests.Read("XY12", 0.9);

        public void Dispose()
        {
        }
    }
}
