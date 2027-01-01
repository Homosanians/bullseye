using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Control;

/// <summary>What an added module says of itself: its own manifest, read whole or refused field by field.</summary>
public class PackageManifestTests
{
    private const string Example = """
        {
          "schema": 1,
          "id": "door_contact",
          "version": "0.1.0",
          "name": { "en": "Door contact", "de": "Türkontakt" },
          "author": "Jane Example",
          "rights": ["send_events"],
          "events": [
            { "kind": "door_open", "name": { "en": "Door opened", "de": "Tür geöffnet" }, "icon": "door" }
          ]
        }
        """;

    private static readonly HashSet<string> Builtin = new(StringComparer.Ordinal) { "faces", "plates" };

    /// <summary>Each mistake: what is wrong, the change that makes it, and the field that must be named.</summary>
    private static readonly (string What, Action<JsonObject> Change, string Field)[] Mistakes =
    [
        ("65 KB", manifest => manifest["author"] = new string('a', 65 * 1024), "$"),
        ("21 kinds", manifest => manifest["events"] = Kinds(21), "events"),
        ("a kind twice", manifest => manifest["events"] = new JsonArray(Kind("door_open"), Kind("door_shut"), Kind("door_open")), "events[2].kind"),
        ("a kind of 41 characters", manifest => manifest["events"]![0]!["kind"] = new string('a', 41), "events[0].kind"),
        ("a name of 41 characters", manifest => manifest["name"]!["en"] = new string('a', 41), "name.en"),
        ("a German name of 41 characters", manifest => manifest["name"]!["de"] = new string('a', 41), "name.de"),
        ("a kind's name of 41 characters", manifest => manifest["events"]![0]!["name"]!["en"] = new string('a', 41), "events[0].name.en"),
        ("an author of 65 characters", manifest => manifest["author"] = new string('a', 65), "author"),
        ("no English name", manifest => ((JsonObject)manifest["name"]!).Remove("en"), "name.en"),
        ("no English name of a kind", manifest => ((JsonObject)manifest["events"]![0]!["name"]!).Remove("en"), "events[0].name.en"),
        ("a language that is none", manifest => manifest["name"]!["Deutsch!"] = "Kontakt", "name.Deutsch!"),

        // Too short for the schema and no text for the reader: still one error.
        ("an empty name", manifest => manifest["name"]!["en"] = string.Empty, "name.en"),
        ("a name of spaces", manifest => manifest["name"]!["en"] = "  ", "name.en"),
        ("an id with a capital", manifest => manifest["id"] = "Door", "id"),
        ("an id of 33 characters", manifest => manifest["id"] = new string('a', 33), "id"),
        ("a built-in module's id", manifest => manifest["id"] = "faces", "id"),
        ("an id with a colon", manifest => manifest["id"] = "module:1", "id"),
        ("no id", manifest => manifest.Remove("id"), "id"),
        ("a version that is none", manifest => manifest["version"] = "1", "version"),
        ("a later schema", manifest => manifest["schema"] = 2, "schema"),
        ("an icon nobody published", manifest => manifest["events"]![0]!["icon"] = "skull", "events[0].icon"),
        ("the right admin", manifest => manifest["rights"] = new JsonArray("send_events", "admin"), "rights[1]"),
        ("seven rights, none of them one", manifest => manifest["rights"] = new JsonArray("a", "b", "c", "d", "e", "f", "images"), "rights"),
        ("21 kinds, all the same", manifest => manifest["events"] = new JsonArray([.. Enumerable.Range(0, 21).Select(_ => Kind("a"))]), "events"),
        ("a right twice", manifest => manifest["rights"] = new JsonArray("read", "read"), "rights[1]"),
        ("images without read", manifest => manifest["rights"] = new JsonArray("send_events", "images"), "rights[1]"),
        ("names without read", manifest => manifest["rights"] = new JsonArray("names"), "rights[0]"),
        ("switch_mode without see_mode", manifest => manifest["rights"] = new JsonArray("read", "switch_mode"), "rights[1]"),
        ("rights that are no list", manifest => manifest["rights"] = "read", "rights"),
        ("an unknown field of a kind", manifest => manifest["events"]![0]!["color"] = "red", "events[0].color"),
    ];

    public static TheoryData<string> MistakeNames => [.. Mistakes.Select(mistake => mistake.What)];

    public static TheoryData<string, string> BadWords
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (string words in new[]
            {
                "<b>x</b>", "a\nb", "a\u2028b", "a\u202Eb", "a\u2066b", "a\0b", "a\tb", "a\u200Eb",

                // A tag character, outside the first plane: two UTF-16 units, neither of which says what it is.
                "a\U000E0041b",
            })
            {
                // Written as escapes, so that the test's name can be printed.
                string escaped = JsonSerializer.Serialize(words);
                data.Add(escaped, "name.en");
                data.Add(escaped, "name.de");
                data.Add(escaped, "author");
                data.Add(escaped, "events[0].name.en");
            }

            return data;
        }
    }

    [Fact]
    public void The_designs_example_is_read()
    {
        PackageManifest manifest = Good(Example);

        Assert.Equal("door_contact", manifest.Id);
        Assert.Equal("0.1.0", manifest.Version);
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Door contact", ["de"] = "Türkontakt" }, manifest.Name.ByLanguage);
        Assert.Equal("Jane Example", manifest.Author);
        Assert.Equal(TokenRights.SendEvents, manifest.Rights);
        PackageEvent only = Assert.Single(manifest.Events);
        Assert.Equal("door_open", only.Kind);
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Door opened", ["de"] = "Tür geöffnet" }, only.Name.ByLanguage);
        Assert.Equal("door", only.Icon);
    }

    [Fact]
    public void What_is_allowed_at_the_edge_is_read()
    {
        JsonObject manifest = Parsed();
        manifest["id"] = new string('a', 32);
        manifest["name"]!["en"] = new string('a', 40);
        manifest["name"]!["pt-BR"] = "Contato da porta & janela";
        manifest["author"] = new string('a', 64);
        manifest["rights"] = new JsonArray("read", "images", "names", "see_mode", "switch_mode", "send_events");
        manifest["events"] = Kinds(20);

        PackageManifest read = Good(manifest.ToJsonString());

        Assert.Equal(ModuleRightRules.All, read.Rights);
        Assert.Equal(20, read.Events.Count);
        Assert.All(read.Events, each => Assert.Null(each.Icon));

        // A module may send nothing and ask for nothing.
        manifest["rights"] = new JsonArray();
        manifest["events"] = new JsonArray();
        Assert.Equal(TokenRights.None, Good(manifest.ToJsonString()).Rights);

        // Exactly 64 KB, made up with spaces.
        string text = manifest.ToJsonString();
        Good(text + new string(' ', (64 * 1024) - text.Length));
        Assert.Equal("$", Assert.Single(Refused(text + new string(' ', (64 * 1024) - text.Length + 1))).Path);
    }

    [Fact]
    public void An_unknown_top_level_field_is_refused_by_its_name()
    {
        JsonObject manifest = Parsed();
        manifest["evnts"] = new JsonArray();

        Assert.Equal("evnts", Assert.Single(Refused(manifest.ToJsonString())).Path);
    }

    [Theory]
    [MemberData(nameof(MistakeNames))]
    public void A_wrong_manifest_names_the_field(string what)
    {
        (_, Action<JsonObject> change, string field) = Mistakes.Single(mistake => mistake.What == what);
        JsonObject manifest = Parsed();
        change(manifest);

        FieldError error = Assert.Single(Refused(manifest.ToJsonString()));

        Assert.Equal(field, error.Path);
        Assert.NotEmpty(error.Message);
    }

    [Theory]
    [MemberData(nameof(BadWords))]
    public void Words_with_markup_a_line_break_or_a_direction_mark_are_refused_by_field(string json, string field)
    {
        JsonObject manifest = Parsed();
        JsonNode words = JsonNode.Parse(json)!;
        switch (field)
        {
            case "author":
                manifest["author"] = words;
                break;
            case "events[0].name.en":
                manifest["events"]![0]!["name"]!["en"] = words;
                break;
            default:
                manifest["name"]![field["name.".Length..]] = words;
                break;
        }

        Assert.Equal(field, Assert.Single(Refused(manifest.ToJsonString())).Path);
    }

    [Fact]
    public void Several_mistakes_are_told_at_once()
    {
        JsonObject manifest = Parsed();

        // One the schema finds, and two it cannot say.
        manifest["events"]![0]!["icon"] = "skull";
        manifest["id"] = "plates";
        manifest["name"]!["de"] = "a\nb";

        Assert.Equal(["events[0].icon", "id", "name.de"], Refused(manifest.ToJsonString()).Select(error => error.Path).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{} {}")]
    public void What_is_no_manifest_at_all_is_refused_as_a_whole(string text)
    {
        Assert.Equal("$", Assert.Single(Refused(text)).Path);
    }

    [Fact]
    public void A_field_written_twice_is_refused_by_its_name()
    {
        // The reader and a person looking at the text could each believe another one.
        Assert.Equal("id", Assert.Single(Refused(Example.Replace("\"id\"", "\"id\": \"other\", \"id\"", StringComparison.Ordinal))).Path);
        Assert.Equal(
            "events[0].name.en",
            Assert.Single(Refused(Example.Replace("\"en\": \"Door opened\"", "\"en\": \"Door opened\", \"en\": \"Window\"", StringComparison.Ordinal))).Path);
    }

    [Fact]
    public void Text_that_is_no_text_is_refused_and_nothing_throws()
    {
        // Half a surrogate pair parses as JSON and cannot be read as a string.
        Assert.Equal("author", Assert.Single(Refused(Example.Replace("Jane Example", "\\uD800", StringComparison.Ordinal))).Path);
        Assert.Equal("$", Assert.Single(Refused(Example.Replace("\"author\"", "\"\\uD800\"", StringComparison.Ordinal))).Path);

        byte[] bytes = Encoding.UTF8.GetBytes(Example);
        bytes[Array.IndexOf(bytes, (byte)'J')] = 0xFF;
        (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = PackageManifestReader.Read(bytes, Builtin);
        Assert.Null(manifest);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Words_fall_back_to_the_base_language_and_then_to_english()
    {
        var words = new ModuleWords(new Dictionary<string, string>
        {
            ["en"] = "Door",
            ["de"] = "Tür",
            ["de-AT"] = "Türl",
            ["zh-Hant"] = "門",
        });

        Assert.Equal("Türl", words.In("de-AT"));
        Assert.Equal("Türl", words.In("de-at"));
        Assert.Equal("Tür", words.In("de-CH"));
        Assert.Equal("Tür", words.In("de"));
        Assert.Equal("門", words.In("zh-Hant-TW"));
        Assert.Equal("Door", words.In("fr-CA"));
        Assert.Equal("Door", words.In(""));
        Assert.Equal("Door", words.In(null));
    }

    [Fact]
    public void A_modules_source_is_its_number_and_nothing_else_is_one()
    {
        Assert.Equal("module:12", ModuleSource.Of(12));
        Assert.Equal(12, ModuleSource.NumberOf("module:12"));
        Assert.True(ModuleSource.Is("module:12"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ModuleSource.Of(0));

        foreach (string other in new[] { "", "module:", "module:0", "module:012", "module:+1", "module:-1", "module: 1", "module:1 ", "Module:1", "module:x", "module:99999999999999999999", "faces" })
        {
            Assert.Null(ModuleSource.NumberOf(other));
            Assert.False(ModuleSource.Is(other), other);
        }
    }

    [Fact]
    public void No_built_in_source_or_module_id_has_a_colon()
    {
        string[] taken =
        [
            .. Constants(typeof(EventSources)),
            .. Constants(typeof(CameraEventSources)),
            .. CameraEventSources.All,
            .. Enum.GetValues<EventSource>().Select(EventSourceNames.Name),
            .. ModuleRegistry.Builtin().All.Select(module => module.Id),
        ];

        // Guards the test itself: each list must have given something.
        Assert.Contains(EventSources.System, taken);
        Assert.Contains("server_analytics", taken);
        Assert.Contains("faces", taken);
        Assert.All(taken, name => Assert.DoesNotContain(':', name));
    }

    [Fact]
    public void The_schema_file_and_the_reader_know_the_same_icons()
    {
        using JsonDocument schema = JsonDocument.Parse(File.ReadAllText(SolutionFiles.File("src", "Bullseye.Contracts", "module-package.schema.json")));
        JsonElement properties = schema.RootElement.GetProperty("properties");
        JsonElement icon = properties.GetProperty("events").GetProperty("items").GetProperty("properties").GetProperty("icon");

        Assert.Equal(PackageIcons.All, Names(icon));
        Assert.Contains("door", PackageIcons.All);
        Assert.Equal(PackageIcons.All.Count, PackageIcons.All.Distinct(StringComparer.Ordinal).Count());

        // And the same rights.
        Assert.Equal(ModuleRightRules.NamesOf(ModuleRightRules.All), Names(properties.GetProperty("rights").GetProperty("items")));
    }

    [Fact]
    public void The_schema_check_reads_rules_for_the_fields_nobody_named()
    {
        var schema = new ManifestSchema("""
            { "type": "object", "propertyNames": { "pattern": "^[a-z]+$" }, "properties": { "en": { "type": "string" } }, "additionalProperties": { "type": "string", "maxLength": 3 } }
            """);

        Assert.Empty(Check(schema, """{ "en": "long enough", "de": "abc" }"""));
        Assert.Equal("$.de must be at most 3 characters long.", Assert.Single(Check(schema, """{ "de": "abcd" }""")));
        Assert.Equal("$.DE has a name that must match ^[a-z]+$.", Assert.Single(Check(schema, """{ "DE": "abc" }""")));

        // What it does not read is still refused when the schema is loaded, inside the two new places too.
        Assert.Throws<InvalidOperationException>(() => new ManifestSchema("""{ "additionalProperties": true }"""));
        Assert.Throws<InvalidOperationException>(() => new ManifestSchema("""{ "additionalProperties": { "format": "x" } }"""));
        Assert.Throws<InvalidOperationException>(() => new ManifestSchema("""{ "propertyNames": { "format": "x" } }"""));
        Assert.Throws<InvalidOperationException>(() => new ManifestSchema("""{ "propertyNames": { "enum": ["en"] } }"""));
    }

    private static IReadOnlyList<string> Check(ManifestSchema schema, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return schema.Check(document.RootElement);
    }

    private static PackageManifest Good(string json)
    {
        (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = Read(json);
        Assert.Empty(errors);
        return Assert.IsType<PackageManifest>(manifest);
    }

    private static IReadOnlyList<FieldError> Refused(string json)
    {
        (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = Read(json);
        Assert.Null(manifest);
        return errors;
    }

    private static (PackageManifest? Manifest, IReadOnlyList<FieldError> Errors) Read(string json) =>
        PackageManifestReader.Read(Encoding.UTF8.GetBytes(json), Builtin);

    private static JsonObject Parsed() => (JsonObject)JsonNode.Parse(Example)!;

    private static JsonArray Kinds(int count) => [.. Enumerable.Range(0, count).Select(i => Kind($"kind_{i}"))];

    private static JsonObject Kind(string kind) => new() { ["kind"] = kind, ["name"] = new JsonObject { ["en"] = "Door" } };

    private static IEnumerable<string> Names(JsonElement schema) => schema.GetProperty("enum").EnumerateArray().Select(name => name.GetString()!);

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!);
}
