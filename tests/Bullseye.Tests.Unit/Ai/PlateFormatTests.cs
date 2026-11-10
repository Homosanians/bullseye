using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Ai.Domain.Plates;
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
    public void Only_the_russian_car_format_ships_and_it_is_on_by_default()
    {
        PlateFormat russian = Assert.Single(PlateFormats.Builtin);

        Assert.Equal(("ru-car", "RU", "car", true), (russian.Id, russian.Country, russian.Kind, russian.EnabledByDefault));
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
    [InlineData("""{"version": 2, "formats": []}""", "version 1")]
    [InlineData("""{"version": 1}""", "no formats")]
    [InlineData("""{"version": 1.5, "formats": []}""", "version 1")]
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

    /// <summary>A formats file of the given formats.</summary>
    internal static string Formats(params string[] formats) => $$"""{"version": 1, "formats": [{{string.Join(", ", formats)}}]}""";

    /// <summary>
    /// An invented format of country ZZ: W is the letters Q, W, Z (none of them a Russian plate letter), N the digits 1 to 5, and ж folds
    /// onto Q. The pattern defaults to W N N W.
    /// </summary>
    internal static string Format(string id, bool enabled = false, string pattern = """["W", "N", "N", "W"]""", string country = "ZZ") => $$"""
        {
          "id": "{{id}}", "country": "{{country}}", "kind": "car", "enabledByDefault": {{(enabled ? "true" : "false")}},
          "layout": { "lines": 1, "aspect": 4, "regionBox": "none" },
          "sets": [ { "name": "W", "characters": "QWZ" }, { "name": "N", "characters": "12345" } ],
          "fold": [ { "from": "ж", "to": "Q" } ],
          "fields": [ { "name": "main", "pattern": {{pattern}} } ]
        }
        """;
}
