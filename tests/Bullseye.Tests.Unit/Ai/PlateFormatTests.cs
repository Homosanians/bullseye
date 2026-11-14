using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The plate formats as data: the shipped file, its schema, and what loading it refuses. Formats other than the
/// shipped Russian one are invented (country ZZ, no real layout).
/// </summary>
public sealed class PlateFormatTests
{
    private const string FormatsPath = "src/Bullseye.Ai.Domain/Plates/plate-formats.json";

    [Fact]
    public void The_shipped_file_passes_its_schema_and_loads()
    {
        var schema = new ManifestSchema(File.ReadAllText(SolutionFiles.File("src/Bullseye.Ai.Domain/Plates/plate-formats.schema.json")));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(SolutionFiles.File(FormatsPath)));

        Assert.Empty(schema.Check(document.RootElement));
        Assert.Equal(PlateFormats.Parse(File.ReadAllText(SolutionFiles.File(FormatsPath))).Select(format => format.Id), PlateFormats.Builtin.Select(format => format.Id));
    }

    [Fact]
    public void Many_countries_ship_and_only_the_russian_car_format_is_on_by_default()
    {
        Assert.True(PlateFormats.Builtin.Count >= 20, $"{PlateFormats.Builtin.Count} formats ship.");
        Assert.Equal(["ru-car"], PlateFormats.Builtin.Where(format => format.EnabledByDefault).Select(format => format.Id));

        // Europe, the CIS, North America and others; Latin, Cyrillic, Greek and kana.
        string[] countries = [.. PlateFormats.Builtin.Select(format => format.Country)];
        Assert.Subset(countries.ToHashSet(), new HashSet<string> { "RU", "UA", "BY", "DE", "FR", "GB", "GR", "US", "CA", "BR", "JP", "MN" });
        Assert.Equal(PlateFormats.ScriptIds.Order(), PlateFormats.Builtin.Select(format => format.Script).Append("other").Distinct().Order());

        // A country with more than one format names the part each is for, so no two read the same in a list.
        Assert.Equal(PlateFormats.Builtin.Count, PlateFormats.Builtin.Select(format => (format.Country, format.Subdivision, format.Kind)).Distinct().Count());
        Assert.All(PlateFormats.Builtin, format => Assert.False(string.IsNullOrWhiteSpace(format.Source), $"{format.Id} has no source."));
    }

    [Fact]
    public void Every_format_s_fold_is_its_script_s_twins_of_its_letters_and_the_search_fold_s()
    {
        // The file's scripts are the control host's search fold, letter for letter.
        Assert.Equal(EnrichmentText.LookAlikes.Keys, PlateFormats.Scripts.Keys);
        foreach ((string script, IReadOnlyDictionary<char, char> twins) in PlateFormats.Scripts)
        {
            Assert.Equal(EnrichmentText.LookAlikes[script].OrderBy(pair => pair.Key), twins.OrderBy(pair => pair.Key));
        }

        foreach (PlateFormat format in PlateFormats.Builtin)
        {
            IReadOnlyDictionary<char, char> twins = PlateFormats.Scripts[format.Script];
            string letters = string.Concat(format.Fields.SelectMany(field => field.Positions).SelectMany(position => position.Characters).Distinct());

            // The fold is exactly its script's twins of its letters: a read is shown back in its script by it.
            Assert.Equal(twins.Where(pair => letters.Contains(pair.Value, StringComparison.Ordinal)).OrderBy(pair => pair.Key), format.Fold.OrderBy(pair => pair.Key));

            // A letter with a twin is written as the twin, never as itself.
            Assert.DoesNotContain(letters, letter => twins.ContainsKey(letter));
        }
    }

    [Fact]
    public void The_reader_the_formats_are_written_for_is_the_catalogue_s_plate_reader()
    {
        using JsonDocument models = JsonDocument.Parse(File.ReadAllText(SolutionFiles.File("src/Bullseye.Ai.Inference/models.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        using JsonDocument formats = JsonDocument.Parse(File.ReadAllText(SolutionFiles.File(FormatsPath)));
        JsonElement reader = formats.RootElement.GetProperty("reader");
        JsonElement entry = FindModel(models.RootElement, reader.GetProperty("model").GetString()!);

        string pad = entry.GetProperty("pad").GetString()!;
        Assert.Equal(entry.GetProperty("alphabet").GetString()!.Replace(pad, string.Empty, StringComparison.Ordinal), reader.GetProperty("alphabet").GetString());
    }

    [Fact]
    public void A_format_with_letters_the_reader_cannot_give_is_listed_but_says_which()
    {
        string alphabet = FakePlateFamily.Alphabet;

        // Mongolian and Japanese plates need a reader of their script; every other format is read by this one.
        Assert.Equal(["mn-car", "jp-car"], PlateFormats.Builtin.Where(format => format.Unreadable(alphabet).Length > 0).Select(format => format.Id));
        Assert.Equal("БГДЭӨҮЗ", PlateFormats.Builtin.Single(format => format.Id == "mn-car").Unreadable(alphabet));

        // Letters a country prints but this reader cannot give are left out of the sets, and said.
        Assert.Equal("ÄÖÜ", PlateFormats.Builtin.Single(format => format.Id == "de-car").LettersLeftOut);
    }

    [Fact]
    public void Every_format_fits_the_reader_s_slots_and_the_lists_can_hold_every_format()
    {
        // A longer template could never be read: a country's longest forms are left out, and said (India's three-letter series).
        Assert.All(PlateFormats.Builtin, format => Assert.True(format.Fields.Sum(field => field.Positions.Count) <= PlateMask.MaxPositions, format.Id));
        Assert.Equal(["in-car"], PlateFormats.Builtin.Where(format => format.FormsLeftOut).Select(format => format.Id));

        // The control host's limits are the module's: plates.formats can list every format the file may hold and every own one.
        Assert.Equal(SettingLimits.MaxBuiltinPlateFormats, PlateFormats.MaxBuiltin);
        Assert.Equal(SettingLimits.MaxOwnPlateFormats, PlateFormats.MaxOwn);
        Assert.Equal((SettingLimits.MaxOwnPlateOptional, SettingLimits.MaxOwnPlatePositions), (PlateMask.MaxOptional, PlateMask.MaxPositions));
        Assert.True(PlateFormats.Builtin.Count <= PlateFormats.MaxBuiltin);
        Assert.True(SettingLimits.MaxPlateFormats >= PlateFormats.MaxBuiltin + PlateFormats.MaxOwn);
        Assert.Contains("at most 48", Assert.Throws<PlateFormatException>(() => PlateFormats.Parse(Formats([.. Enumerable.Range(0, 49).Select(i => Format($"zz-car{i}"))]))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_russian_car_format_keeps_its_shape()
    {
        PlateFormat russian = PlateFormats.Builtin[0];

        Assert.Equal(("ru-car", "RU", "car", true, "cyrillic"), (russian.Id, russian.Country, russian.Kind, russian.EnabledByDefault, russian.Script));
        Assert.Equal(new PlateLayout(1, 4.6, PlateRegionBox.Right), russian.Layout);

        // A letter, three digits, two letters, then a region of two or three digits.
        Assert.Equal([8, 9], russian.Templates.Select(template => template.Count));
        Assert.Equal(["ABEKMHOPCTYX", "0123456789", "0123456789", "0123456789", "ABEKMHOPCTYX", "ABEKMHOPCTYX", "0123456789", "0123456789"], russian.Templates[0]);

        // The twelve Cyrillic letters that look Latin fold onto their Latin twins.
        Assert.Equal(12, russian.Fold.Count);
        Assert.Equal('A', russian.Folded('А'));
        Assert.Equal('X', russian.Folded('Х'));
        Assert.Equal('Q', russian.Folded('Q'));
    }

    [Fact]
    public void The_web_app_s_copy_is_the_same_file()
    {
        string copy = SolutionFiles.File("web/src/modules/plates/plate-formats.json");

        Assert.True(File.Exists(copy), "web/src/modules/plates/plate-formats.json is missing: copy the formats file there.");
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(SolutionFiles.File(FormatsPath))), JsonNode.Parse(File.ReadAllText(copy))),
            "web/src/modules/plates/plate-formats.json differs from the formats file: copy it over.");
    }

    [Fact]
    public void A_format_fits_only_texts_of_its_templates()
    {
        PlateFormat russian = PlateFormats.Builtin[0];

        // Generated from the format's own sets, not real plates.
        Assert.True(russian.Fits("A000AA00"));
        Assert.True(russian.Fits("X999YY999"));

        // Q is no Russian plate letter; a digit cannot stand for the first letter; too short.
        Assert.False(russian.Fits("Q000AA00"));
        Assert.False(russian.Fits("0000AA00"));
        Assert.False(russian.Fits("A000AA0"));
    }

    [Fact]
    public void An_optional_position_anywhere_gives_a_template_with_and_without_it()
    {
        PlateFormat format = Assert.Single(PlateFormats.Parse(Formats(Format("zz-car", pattern: """["W", "W?", "N", "N?"]"""))));

        Assert.Equal([2, 3, 3, 4], format.Templates.Select(template => template.Count));
        Assert.True(format.Fits("Q1"));
        Assert.True(format.Fits("QQ1"));
        Assert.True(format.Fits("Q12"));
        Assert.True(format.Fits("QQ12"));
        Assert.False(format.Fits("1Q"));
    }

    [Fact]
    public void The_setting_picks_the_formats_tried_in_its_order()
    {
        IReadOnlyList<PlateFormat> catalogue = PlateFormats.Parse(Formats(Format("zz-car", enabled: true), Format("zz-trailer"), Format("zy-car", enabled: true)));

        // Absent or unreadable: the formats on by default, in the file's order.
        Assert.Equal(["zz-car", "zy-car"], PlateFormats.Enabled(catalogue, null).Select(format => format.Id));
        Assert.Equal(["zz-car", "zy-car"], PlateFormats.Enabled(catalogue, "not json").Select(format => format.Id));

        // The admin's order; an id this build does not know, or listed twice, is passed over.
        Assert.Equal(["zz-trailer", "zz-car"], PlateFormats.Enabled(catalogue, """["zz-trailer", "xx-newer", "zz-car", "zz-trailer"]""").Select(format => format.Id));

        // An empty list tries none: every read is of unknown format.
        Assert.Empty(PlateFormats.Enabled(catalogue, "[]"));
    }

    [Theory]
    [InlineData("""{"version": 1, "formats": []}""", "version 2")]
    [InlineData("""{"version": 2}""", "no formats")]
    [InlineData("""{"version": 2.5, "formats": []}""", "version 2")]
    [InlineData("not json", "not JSON")]
    public void A_file_of_the_wrong_shape_is_refused(string json, string reason)
    {
        Assert.Contains(reason, Assert.Throws<PlateFormatException>(() => PlateFormats.Parse(json)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"id": "ZZ-car"}""", "country in lower case")]
    [InlineData("""{"id": "unknown"}""", "country in lower case")]
    [InlineData("""{"country": "zzz"}""", "ISO 3166-1")]
    [InlineData("""{"kind": "boat"}""", "car, motorcycle or trailer")]
    [InlineData("""{"kind": "own"}""", "car, motorcycle or trailer")]
    [InlineData("""{"script": "runic"}""", "the script runic")]
    [InlineData("""{"source": " "}""", "where the format is stated")]
    [InlineData("""{"subdivision": "ZY-1"}""", "ISO 3166-2 of its country")]
    [InlineData("""{"lettersLeftOut": "Q"}""", "none of them is in a set")]
    [InlineData("""{"fields": [{"name": "main", "pattern": ["W", "N", "N", "N", "N", "N", "N", "N", "N", "N", "N?"]}]}""", "the reader reads at most 10")]
    [InlineData("""{"layout": {"lines": 3, "aspect": 4, "regionBox": "none"}}""", "1 or 2")]
    [InlineData("""{"layout": {"lines": 1, "aspect": 40, "regionBox": "none"}}""", "0.5 to 10")]
    [InlineData("""{"layout": {"lines": 1, "aspect": 4, "regionBox": "left"}}""", "none or right")]
    [InlineData("""{"sets": [{"name": "W", "characters": "QQ"}]}""", "none twice")]
    // A fold of one of its own characters would make it unreachable (a 0 folded onto O).
    [InlineData("""{"fold": [{"from": "1", "to": "Q"}]}""", "one of the format's own characters")]
    [InlineData("""{"sets": [{"name": "w", "characters": "Q"}]}""", "one capital letter")]
    [InlineData("""{"fields": [{"name": "main", "pattern": ["V"]}]}""", "names the set V")]
    [InlineData("""{"fields": [{"name": "main", "pattern": ["W?"]}]}""", "only optional")]
    [InlineData("""{"fields": []}""", "at least one field")]
    [InlineData("""{"fold": [{"from": "ж", "to": "J"}]}""", "no set of the format holds")]
    [InlineData("""{"fold": [{"from": "ж", "to": "Q"}, {"from": "ж", "to": "Z"}]}""", "folded twice")]
    // Shown back in its script, Q would be two letters.
    [InlineData("""{"fold": [{"from": "ж", "to": "Q"}, {"from": "љ", "to": "Q"}]}""", "two letters fold onto Q")]
    public void A_format_that_cannot_be_decoded_is_refused_with_why(string change, string reason)
    {
        JsonObject format = JsonNode.Parse(Format("zz-car"))!.AsObject();
        foreach ((string key, JsonNode? value) in JsonNode.Parse(change)!.AsObject())
        {
            format[key] = value?.DeepClone();
        }

        Assert.Contains(reason, Assert.Throws<PlateFormatException>(() => PlateFormats.Parse(Formats(format.ToJsonString()))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_id_listed_twice_is_refused()
    {
        Assert.Contains("listed twice", Assert.Throws<PlateFormatException>(() => PlateFormats.Parse(Formats(Format("zz-car"), Format("zz-car")))).Message, StringComparison.Ordinal);
    }

    /// <summary>The model entry of <paramref name="name"/> anywhere in the catalogue; undefined when there is none.</summary>
    private static JsonElement FindModel(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("name", out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() == name && element.TryGetProperty("alphabet", out _))
        {
            return element;
        }

        IEnumerable<JsonElement> children = element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Select(property => property.Value),
            JsonValueKind.Array => element.EnumerateArray(),
            _ => [],
        };
        return children.Select(child => FindModel(child, name)).FirstOrDefault(found => found.ValueKind != JsonValueKind.Undefined);
    }

    /// <summary>A formats file of the given formats.</summary>
    internal static string Formats(params string[] formats) => $$"""{"version": 2, "formats": [{{string.Join(", ", formats)}}]}""";

    /// <summary>
    /// An invented format of country ZZ: W is the letters Q, W, Z (none of them a Russian plate letter), N the digits 1 to 5, and ж folds
    /// onto Q (an invented reader's letter, in no script's look-alikes). The pattern defaults to W N N W.
    /// </summary>
    internal static string Format(string id, bool enabled = false, string pattern = """["W", "N", "N", "W"]""", string country = "ZZ") => $$"""
        {
          "id": "{{id}}", "country": "{{country}}", "kind": "car", "script": "latin", "enabledByDefault": {{(enabled ? "true" : "false")}},
          "source": "invented for a test",
          "layout": { "lines": 1, "aspect": 4, "regionBox": "none" },
          "sets": [ { "name": "W", "characters": "QWZ" }, { "name": "N", "characters": "12345" } ],
          "fold": [ { "from": "ж", "to": "Q" } ],
          "fields": [ { "name": "main", "pattern": {{pattern}} } ]
        }
        """;
}
