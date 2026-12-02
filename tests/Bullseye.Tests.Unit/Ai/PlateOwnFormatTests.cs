using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// An admin's own plate formats (any format an admin types): the mask's syntax, the letters written in the plate's own
/// script, and the formats joining the ranked list. Every format and text here is invented.
/// </summary>
public sealed class PlateOwnFormatTests
{
    private static readonly Dictionary<char, string> Sets = new() { ['W'] = "QWZ", ['N'] = "12345" };

    [Theory]
    [InlineData("W 999 WW", "W999WW", 0)]
    [InlineData("W-9.9/9", "W999", 0)]
    [InlineData("WW? 99 9?", "WW999", 2)]
    [InlineData("N9", "N9", 0)]
    public void A_mask_is_its_positions_its_separators_never_read(string mask, string shape, int optional)
    {
        IReadOnlyList<PlatePosition> positions = PlateMask.Positions(mask, Sets)!;

        Assert.Equal(shape.Length, positions.Count);
        Assert.Equal(optional, positions.Count(position => position.Optional));
        Assert.All(positions.Zip(shape), pair => Assert.Equal(pair.Second == '9' ? "0123456789" : Sets[pair.Second], pair.First.Characters));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("?W")]
    [InlineData("W??")]
    [InlineData("W ?")]
    [InlineData("V99")]
    [InlineData("w99")]
    [InlineData("W_99")]
    [InlineData("W?9?")]
    public void A_mask_outside_the_syntax_is_not_a_mask(string mask)
    {
        Assert.Null(PlateMask.Positions(mask, Sets));
    }

    [Fact]
    public void Letters_typed_in_the_plate_s_script_are_written_as_the_reader_writes_them()
    {
        // Cyrillic typed small: those with a Latin twin become it, Ж (none) stays; Greek likewise.
        Assert.Equal("ABEЖ", PlateMask.Letters("а в е ж а", PlateFormats.Scripts["cyrillic"]));
        Assert.Equal("ABHΛ", PlateMask.Letters("ΑΒΗλ", PlateFormats.Scripts["greek"]));
        Assert.Equal("QWZ", PlateMask.Letters("q-w-z", PlateFormats.Scripts["latin"]));
    }

    [Fact]
    public void An_own_format_compiles_into_a_format_like_the_file_s()
    {
        const string Setting = """
            [{"id": "own-depot", "name": "Depot passes", "script": "cyrillic", "mask": "L 99 LL", "region": "9 9?",
              "sets": [{"name": "L", "characters": "АВЕ"}]}]
            """;

        PlateFormat format = Assert.Single(PlateFormats.Own(Setting));

        Assert.Equal(("own-depot", "Depot passes", string.Empty, PlateFormat.OwnKind, "cyrillic"), (format.Id, format.Name, format.Country, format.Kind, format.Script));
        Assert.Equal(["main", "region"], format.Fields.Select(field => field.Name));
        Assert.Equal([6, 7], format.Templates.Select(template => template.Count));
        Assert.True(format.Fits("A12BE3"));
        Assert.True(format.Fits("E00AA90"));
        Assert.False(format.Fits("K12BE3"));

        // Its fold is its script's twins of its letters: a reader of Cyrillic would be read, and a read shown, in it.
        Assert.Equal(new Dictionary<char, char> { ['А'] = 'A', ['В'] = 'B', ['Е'] = 'E' }.OrderBy(pair => pair.Key), format.Fold.OrderBy(pair => pair.Key));
        Assert.Empty(format.Unreadable(FakePlateFamily.Alphabet));
    }

    [Fact]
    public void An_own_format_with_a_letter_the_reader_cannot_give_is_kept_but_never_decoded()
    {
        PlateFormat format = Assert.Single(PlateFormats.Own("""
            [{"id": "own-z", "name": "Zed", "country": "ZZ", "script": "cyrillic", "mask": "L99", "sets": [{"name": "L", "characters": "АЖ"}]}]
            """));

        Assert.Equal("Ж", format.Unreadable(FakePlateFamily.Alphabet));
        PlateDecoded decoded = PlateDecoder.Decode(FakePlateFamily.Output("A12", 0.97, 10), [format]);
        Assert.Null(decoded.Format);
    }

    [Theory]
    [InlineData("""[{"id": "zz-car", "name": "N", "script": "latin", "mask": "W9", "sets": [{"name": "W", "characters": "Q"}]}]""")]
    [InlineData("""[{"id": "own-a", "name": "N", "script": "runic", "mask": "W9", "sets": [{"name": "W", "characters": "Q"}]}]""")]
    [InlineData("""[{"id": "own-a", "name": "N", "script": "latin", "mask": "V9", "sets": [{"name": "W", "characters": "Q"}]}]""")]
    [InlineData("""[{"id": "own-a", "name": "N", "script": "latin", "mask": "99999999999", "sets": []}]""")]
    [InlineData("""[{"id": "own-a", "name": "N", "script": "latin", "mask": "9?9?9?9?9?9", "sets": []}]""")]
    [InlineData("""[{"id": "own-a", "name": "N", "country": "zz", "script": "latin", "mask": "9", "sets": []}]""")]
    [InlineData("not json")]
    [InlineData("""{"id": "own-a"}""")]
    public void An_own_format_that_does_not_compile_is_passed_over(string setting)
    {
        Assert.Empty(PlateFormats.Own(setting));
    }

    [Fact]
    public void Own_formats_join_the_ranked_list_in_the_admin_s_order()
    {
        IReadOnlyList<PlateFormat> catalogue = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car", enabled: true)));
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlateModule.OwnFormatsSetting] = """[{"id": "own-a", "name": "A", "script": "latin", "mask": "W99", "sets": [{"name": "W", "characters": "Q"}]}]""",
            [PlateModule.FormatsSetting] = """["own-a", "zz-car", "own-gone"]""",
        };

        Assert.Equal(["own-a", "zz-car"], PlateTier2Family.Enabled(catalogue, settings).Select(format => format.Id));

        // An own format the list does not name is not tried; nor one listed but no longer defined.
        settings[PlateModule.FormatsSetting] = """["zz-car"]""";
        Assert.Equal(["zz-car"], PlateTier2Family.Enabled(catalogue, settings).Select(format => format.Id));
    }

    [Fact]
    public void A_digits_only_read_is_kept_when_an_enabled_format_allows_digits_only()
    {
        // An own format of six digits beside Russia's car format: a read of five digits fits neither, yet a plate of digits only is one
        // the admin expects, so it is kept as unknown format rather than dropped as a clock.
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PlateModule.OwnFormatsSetting] = """[{"id": "own-digits", "name": "Digits", "script": "latin", "mask": "999999", "sets": []}]""",
            [PlateModule.FormatsSetting] = """["ru-car", "own-digits"]""",
        };
        IReadOnlyList<PlateFormat> enabled = PlateTier2Family.Enabled(PlateFormats.Builtin, settings);
        Assert.True(enabled.Single(format => format.Id == "own-digits").AllowsDigitsOnly);
        Assert.True(PlateTier2Family.Plausible("20261", enabled));

        var family = new FakePlateFamily { Reads = [("20261", 0.9)] };
        using ITier2Models models = family.Load(default);
        const int Width = 1920, Height = 1080;
        var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 90, new byte[160 * 90]));

        Tier2Finding kept = Assert.Single(models.Run(new Tier2Frame(frame, new CutOutArea(new PixelRect(500, 200, 800, 800), 0.48f), DateTimeOffset.UnixEpoch) { Settings = settings }, default));

        Assert.Equal("""{"text":"20261","format":"unknown","unfitted":true}""", kept.ValueJson);
    }

    [Fact]
    public void A_read_s_value_says_its_script_and_its_country_when_it_has_them()
    {
        PlateFormat own = Assert.Single(PlateFormats.Own("""[{"id": "own-a", "name": "A", "script": "greek", "mask": "W99", "sets": [{"name": "W", "characters": "Α"}]}]"""));

        Assert.Equal("""{"text":"A12","format":"own-a","script":"greek"}""", PlateTier2Family.ValueJson("A12", own));
        Assert.Equal("""{"text":"A12","format":"unknown","unfitted":true}""", PlateTier2Family.ValueJson("A12", null));
    }
}
