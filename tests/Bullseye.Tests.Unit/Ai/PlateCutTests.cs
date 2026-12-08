using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// A plate whose box cut its end off, a Russian region's third digit say, reads as a shorter plate that still fits. The reader still
/// sees part of the cut character, so the slot after the read is not surely the pad: such a read, and one that fits nothing, is read
/// again from a crop wider to its sides. Generated from the Russian format's own sets, not real plates.
/// </summary>
public sealed class PlateCutTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly PlateFormat Russian = PlateFormats.Builtin[0];

    /// <summary>A two-digit region, the reader seeing a third digit after it at 0.4.</summary>
    private static readonly PlateOutput CutShort = PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", ("_", 0.6, "7", 0.4));

    private static readonly PlateOutput Whole = PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", "7");

    [Fact]
    public void A_fitted_read_is_incomplete_by_how_sure_the_reader_was_of_a_character_after_it()
    {
        PlateDecoded decoded = PlateDecoder.Decode(CutShort, [Russian]);

        Assert.Equal("X000XX17", decoded.Read.Text);
        Assert.Equal(0.4, PlateDecoder.Incomplete(CutShort, decoded), 3);
    }

    [Fact]
    public void A_read_of_its_format_s_longest_template_or_of_no_format_is_never_incomplete()
    {
        Assert.Equal(0, PlateDecoder.Incomplete(Whole, PlateDecoder.Decode(Whole, [Russian])));

        PlateOutput unfitted = PlateDecoderTests.Output(10, "Q", "Q", "0", "0", "X", "X", "1", "7", ("_", 0.6, "7", 0.4));
        Assert.Equal(0, PlateDecoder.Incomplete(unfitted, PlateDecoder.Decode(unfitted, [Russian])));
    }

    [Fact]
    public void A_wide_read_one_character_longer_than_the_kept_one_is_taken_sure()
    {
        Assert.Equal((true, false), PlateTier2Family.Widened(Decode(CutShort), Decode(Whole)));
    }

    [Fact]
    public void A_wide_read_one_character_longer_in_another_format_keeps_the_kept_one_unsure()
    {
        PlateFormat other = PlateFormats.Builtin.First(format => format.Id != Russian.Id);

        Assert.Equal((false, true), PlateTier2Family.Widened(Decode(CutShort), Decode(Whole) with { Format = other }));
    }

    [Fact]
    public void A_wide_read_that_reads_the_same_or_is_cut_shorter_keeps_the_kept_one()
    {
        Assert.Equal((false, false), PlateTier2Family.Widened(Decode(CutShort), Decode(CutShort)));
        Assert.Equal((false, false), PlateTier2Family.Widened(Decode(Whole), Decode(CutShort)));
    }

    [Fact]
    public void A_wide_read_that_fits_otherwise_keeps_the_kept_one_unsure()
    {
        PlateOutput other = PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "8");

        Assert.Equal((false, true), PlateTier2Family.Widened(Decode(CutShort), Decode(other)));
    }

    [Fact]
    public void A_read_only_the_wide_crop_fitted_is_taken_unsure_and_one_it_fitted_not_is_left()
    {
        PlateOutput unfitted = PlateDecoderTests.Output(10, "Q", "Q", "0", "0", "X", "X", "1", "7");

        Assert.Equal((true, true), PlateTier2Family.Widened(Decode(unfitted), Decode(Whole)));
        Assert.Equal((false, false), PlateTier2Family.Widened(Decode(CutShort), Decode(unfitted)));
        Assert.Equal((false, false), PlateTier2Family.Widened(Decode(unfitted), Decode(unfitted)));
    }

    [Fact]
    public void A_read_cut_short_is_read_wide_and_the_longer_region_stored_sure()
    {
        var reader = new WideReader(CutShort, Whole);
        using ITier2Models models = Family(reader).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Equal(1, reader.Wide);
        Assert.Contains("\"text\":\"X000XX177\"", value, StringComparison.Ordinal);
        Assert.DoesNotContain(PlateModule.UnsureKey, value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_whose_reader_was_sure_nothing_followed_is_never_read_wide()
    {
        var reader = new WideReader(PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", ("_", 0.995, "7", 0.004)), Whole);
        using ITier2Models models = Family(reader).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Equal(0, reader.Wide);
        Assert.Contains("\"text\":\"X000XX17\"", value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_fit_the_wide_read_doubts_is_stored_unsure_and_still_a_real_plate_on_a_learned_place()
    {
        var reader = new WideReader(CutShort, PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "8"));
        using ITier2Models models = Family(reader).Load(default);
        List<string> hits = [];

        IReadOnlyList<Tier2Finding> found = models.Run(
            Frame() with { Ignored = [new Tier2Ignored("p1", new PixelRect(800, 600, 160, 40))], IgnoredHit = hits.Add }, default);

        string value = Assert.Single(found).ValueJson;
        Assert.Contains("\"text\":\"X000XX17\"", value, StringComparison.Ordinal);
        Assert.Contains($"\"{PlateModule.UnsureKey}\":true", value, StringComparison.Ordinal);
        Assert.Empty(hits);
    }

    [Fact]
    public void A_read_that_fits_nothing_is_read_wide_and_a_wide_fit_stored_unsure()
    {
        var reader = new WideReader(PlateDecoderTests.Output(10, "Q", "Q", "0", "0", "X", "X", "1", "7"), Whole);
        using ITier2Models models = Family(reader).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Equal(1, reader.Wide);
        Assert.Contains("\"text\":\"X000XX177\"", value, StringComparison.Ordinal);
        Assert.Contains($"\"{PlateModule.UnsureKey}\":true", value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wide_read_whose_extra_character_is_less_sure_than_an_alert_needs_is_taken_unsure()
    {
        PlateOutput doubtful = PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", ("7", 0.55, "1", 0.3));

        Assert.Equal((true, true), PlateTier2Family.Widened(Decode(CutShort), Decode(doubtful), extraLeast: 0.6));
        Assert.Equal((true, false), PlateTier2Family.Widened(Decode(CutShort), Decode(doubtful), extraLeast: 0.5));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("0.6", true)]
    [InlineData("0.5", false)]
    public void A_wide_read_s_extra_character_is_held_to_the_plates_minimum_confidence(string? least, bool unsure)
    {
        var reader = new WideReader(CutShort, PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", ("7", 0.55, "1", 0.3)));
        using ITier2Models models = Family(reader).Load(default);
        Tier2Frame frame = Frame();
        var settings = new Dictionary<string, string>(frame.Settings);
        if (least is not null)
        {
            settings[PlateModule.MinConfidenceSetting] = least;
        }

        string value = Assert.Single(models.Run(frame with { Settings = settings }, default)).ValueJson;

        Assert.Contains("\"text\":\"X000XX177\"", value, StringComparison.Ordinal);
        Assert.Equal(unsure, value.Contains(PlateModule.UnsureKey, StringComparison.Ordinal));
    }

    [Fact]
    public void A_doubtful_extra_character_of_a_wide_read_keeps_the_read_below_the_confidence_an_alert_needs()
    {
        // The read's confidence is its least sure character's, the extra one too, so plates.min_confidence (60 % by default) holds
        // a longer read whose extra character is doubtful low: it is stored, never alerts.
        var reader = new WideReader(CutShort, PlateDecoderTests.Output(10, "X", "0", "0", "0", "X", "X", "1", "7", ("7", 0.55, "1", 0.3)));
        using ITier2Models models = Family(reader).Load(default);

        Tier2Finding found = Assert.Single(models.Run(Frame(), default));

        Assert.Contains("\"text\":\"X000XX177\"", found.ValueJson, StringComparison.Ordinal);
        Assert.Equal(0.55, found.Confidence, 2);
    }

    [Fact]
    public void A_plate_only_its_levelled_read_fitted_is_not_read_wide()
    {
        var reader = new WideReader(PlateDecoderTests.Output(10, "Q", "Q", "0", "0", "X", "X", "1", "7"), Whole, levelled: CutShort);
        using ITier2Models models = Family(reader).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Equal(0, reader.Wide);
        Assert.Contains("\"text\":\"X000XX17\"", value, StringComparison.Ordinal);
        Assert.Contains($"\"{PlateModule.UnsureKey}\":true", value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plate_only_the_wide_read_fitted_counts_as_none_on_a_learned_place()
    {
        var reader = new WideReader(PlateDecoderTests.Output(10, "Q", "Q", "0", "0", "X", "X", "1", "7"), Whole);
        using ITier2Models models = Family(reader).Load(default);
        List<string> hits = [];

        IReadOnlyList<Tier2Finding> found = models.Run(
            Frame() with { Ignored = [new Tier2Ignored("p1", new PixelRect(800, 600, 160, 40))], IgnoredHit = hits.Add }, default);

        Assert.Empty(found);
        Assert.Equal(["p1"], hits);
    }

    [Fact]
    public void The_consensus_of_a_frame_read_wide_and_a_frame_read_whole_is_the_whole_plate_sure()
    {
        var reader = new WideReader(CutShort, Whole);
        using ITier2Models models = Family(reader).Load(default);
        List<Tier2Finding> found = [.. models.Run(Frame(), default)];
        reader.Plain = Whole;
        found.AddRange(models.Run(Frame(), default));

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.Equal(1, reader.Wide);
        Assert.NotEmpty(concluded);
        Assert.All(concluded, conclusion =>
        {
            Assert.Contains("\"text\":\"X000XX177\"", conclusion.ValueJson, StringComparison.Ordinal);
            Assert.DoesNotContain(PlateModule.UnsureKey, conclusion.ValueJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_wide_crop_adds_a_tenth_of_the_box_s_width_on_each_side_and_the_usual_margin_above_and_below_inside_the_frame()
    {
        Assert.Equal(new PixelRect(90, 48, 120, 34), PlateOcrFamily.WidenToSides(new PixelRect(100, 50, 100, 30), 1920, 1080));
        Assert.Equal(new PixelRect(1840, 48, 80, 34), PlateOcrFamily.WidenToSides(new PixelRect(1850, 50, 100, 30), 1920, 1080));
    }

    private static PlateDecoded Decode(PlateOutput output) => PlateDecoder.Decode(output, [Russian]);

    private static PlateTier2Family Family(IPlateReader reader) => new(_ => new PlateStages(new OnePlate(), reader));

    private static Tier2Frame Frame()
    {
        const int Width = 1920, Height = 1080;
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 90, new byte[160 * 90]));
        var settings = new Dictionary<string, string> { [SettingPaths.PlateFormats] = """["ru-car"]""" };
        return new Tier2Frame(frame, new CutOutArea(new PixelRect(500, 200, 800, 800), 0.48f), T0) { Settings = settings };
    }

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

    /// <summary>
    /// Reads the box as <see cref="Plain"/>, wide as <paramref name="wide"/> and levelled as <paramref name="levelled"/>, counting the wide reads.
    /// </summary>
    private sealed class WideReader(PlateOutput plain, PlateOutput wide, PlateOutput? levelled = null) : IPlateReader
    {
        public int Wide { get; private set; }

        public PlateOutput Plain { get; set; } = plain;

        public string Model => "fixed";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => Plain;

        public PlateOutput? ReadLevelled(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => levelled;

        public PlateOutput? ReadWide(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            Wide++;
            return wide;
        }

        public void Dispose()
        {
        }
    }
}
