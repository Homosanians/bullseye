using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// A read that fits no format because the reader was sure of a digit where the format puts its look-alike letter (0 for O), or the
/// other way round: decoded again with the two counted alike by the format's position, and stored unsure so it never alerts. Generated
/// from the Russian format's own sets, not real plates.
/// </summary>
public sealed class PlateLookAlikeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly PlateFormat Russian = PlateFormats.Builtin[0];

    [Fact]
    public void A_letter_read_surely_as_its_look_alike_digit_fits_when_the_two_count_alike()
    {
        // O read as 0 at 0.88, O itself at 0.035: too sure a digit for the format's gate, so the plain decode fits nothing.
        PlateOutput output = PlateDecoderTests.Output(10, ("0", 0.88, "O", 0.035), "0", "0", "0", "X", "X", "0", "0");

        Assert.Null(PlateDecoder.Decode(output, [Russian]).Format);
        PlateDecoded alike = PlateDecoder.DecodeLookAlike(output, [Russian]);

        Assert.Same(Russian, alike.Format);
        Assert.Equal("O000XX00", alike.Read.Text);
    }

    [Fact]
    public void A_digit_read_surely_as_its_look_alike_letter_fits_as_the_digit()
    {
        PlateOutput output = PlateDecoderTests.Output(10, "X", ("O", 0.9, "0", 0.02), "0", "0", "X", "X", "0", "0");

        PlateDecoded alike = PlateDecoder.DecodeLookAlike(output, [Russian]);

        Assert.Same(Russian, alike.Format);
        Assert.Equal("X000XX00", alike.Read.Text);
    }

    [Fact]
    public void Only_0_and_O_count_alike()
    {
        // Q is no Russian letter and looks like no digit the format allows there: the read stays unknown format.
        PlateOutput output = PlateDecoderTests.Output(10, "Q", "0", "0", "0", "Q", "Q", "0", "0");

        Assert.Null(PlateDecoder.DecodeLookAlike(output, [Russian]).Format);
    }

    [Fact]
    public void A_read_only_its_look_alikes_fitted_is_stored_unsure()
    {
        using ITier2Models models = Family(PlateDecoderTests.Output(10, ("0", 0.88, "O", 0.035), "0", "0", "0", "X", "X", "0", "0")).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Contains("\"text\":\"O000XX00\"", value, StringComparison.Ordinal);
        Assert.Contains("\"format\":\"ru-car\"", value, StringComparison.Ordinal);
        Assert.Contains($"\"{PlateModule.UnsureKey}\":true", value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_plain_fit_is_not_marked_unsure()
    {
        using ITier2Models models = Family(PlateDecoderTests.Output(10, "O", "0", "0", "0", "X", "X", "0", "0")).Load(default);

        string value = Assert.Single(models.Run(Frame(), default)).ValueJson;

        Assert.Contains("\"text\":\"O000XX00\"", value, StringComparison.Ordinal);
        Assert.DoesNotContain(PlateModule.UnsureKey, value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_consensus_of_frames_only_their_look_alikes_fitted_is_unsure()
    {
        using ITier2Models models = Family(PlateDecoderTests.Output(10, ("0", 0.88, "O", 0.035), "0", "0", "0", "X", "X", "0", "0")).Load(default);
        List<Tier2Finding> found = [.. models.Run(Frame(), default), .. models.Run(Frame(), default)];

        IReadOnlyList<Tier2Conclusion> concluded = models.Conclude(found);

        Assert.NotEmpty(concluded);
        Assert.All(concluded, conclusion =>
        {
            Assert.Contains("\"text\":\"O000XX00\"", conclusion.ValueJson, StringComparison.Ordinal);
            Assert.Contains($"\"{PlateModule.UnsureKey}\":true", conclusion.ValueJson, StringComparison.Ordinal);
        });
    }

    private static PlateTier2Family Family(PlateOutput read) => new(_ => new PlateStages(new OnePlate(), new FixedRead(read)));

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

    private sealed class FixedRead(PlateOutput read) : IPlateReader
    {
        public string Model => "fixed";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => read;

        public void Dispose()
        {
        }
    }
}
