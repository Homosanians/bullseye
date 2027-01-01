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
        ("a version of 33 characters", manifest => manifest["version"] = "1.0." + new string('1', 29), "version"),
        ("a schema no number type holds", manifest => manifest["schema"] = JsonNode.Parse("1e99999999999"), "schema"),
        ("a language tag of 36 characters", manifest => manifest["name"]!["de-aaaaaaaa-aaaaaaaa-aaaaaaaa-aaaaaa"] = "Kontakt", "name.de-aaaaaaaa-aaaaaaaa-aaaaaaaa-aaaaaa"),
        ("41 languages", manifest => manifest["name"] = Languages(41), "name"),
        ("41 languages of a kind, each with markup", manifest => manifest["events"]![0]!["name"] = Languages(41, "<b>"), "events[0].name"),
        ("a language twice, by case", manifest => manifest["name"] = new JsonObject { ["en"] = "Door", ["de-AT"] = "Tür", ["de-at"] = "Tür" }, "name.de-at"),
        ("a language of a kind twice, by case", manifest => manifest["events"]![0]!["name"] = new JsonObject { ["en"] = "Door", ["pt-BR"] = "a", ["pt-br"] = "b" }, "events[0].name.pt-br"),
        ("a field with no name", manifest => manifest[string.Empty] = 1, "(empty)"),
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

                // A space at either end, of any width.
                " ab", "ab ", "ab\u00A0", "\u3000ab",

                // Characters nobody sees, each of another sort: a soft hyphen, a joiner, private use, variation selectors, fillers, a blank pattern,
                // one that no version of Unicode has given a meaning.
                "a\u00ADb", "a\u200Db", "a\uE000b", "a\uFE0Fb", "a\U000E0100b", "a\u034Fb", "a\u115Fb", "a\u1160b", "a\u17B4b", "a\u180Bb", "a\u3164b",
                "a\uFFA0b", "a\u2800b", "a\U000F0000b", "a\U0001D159b", "a\u0378b",

                // A mark that sits on a letter, with no letter.
                "\u0301",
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
        manifest["name"]!["de-aaaaaaaa-aaaaaaaa-aaaaaaaa-aaaaa"] = "Kontakt";
        manifest["version"] = "1.0." + new string('1', 28);
        manifest["author"] = new string('a', 64);
        manifest["rights"] = new JsonArray("read", "images", "names", "see_mode", "switch_mode", "send_events");
        manifest["events"] = Kinds(20);

        PackageManifest read = Good(manifest.ToJsonString());

        Assert.Equal(ModuleRightRules.All, read.Rights);
        Assert.Equal(20, read.Events.Count);
        Assert.All(read.Events, each => Assert.Null(each.Icon));
        manifest["name"] = Languages(40);
        Assert.Equal(40, Good(manifest.ToJsonString()).Name.ByLanguage.Count);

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

    [Theory]
    [InlineData("Tür & Tor (2)")]
    [InlineData("L'entrée\u00A0: porte")]
    [InlineData("門")]
    [InlineData("دروازه")]
    [InlineData("e\u0301")]
    [InlineData("\U0001F6AA 2")]
    public void Words_people_write_are_read(string words)
    {
        JsonObject manifest = Parsed();
        manifest["name"]!["en"] = words;

        Assert.Equal(words, Good(manifest.ToJsonString()).Name.In("en"));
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
    public void Numbers_no_type_holds_are_compared_and_refused_by_field()
    {
        string json = Example.Replace("[\"send_events\"]", "[1e99999999999, 1e99999999999]", StringComparison.Ordinal);
        Assert.Equal(["rights[0]", "rights[1]"], Refused(json).Select(error => error.Path).Distinct().Order(StringComparer.Ordinal));

        // The same number in another spelling is the same number, and a near one is not.
        foreach (string one in new[] { "1", "1.0", "1e0", "10e-1", "0.001E+3" })
        {
            Good(Example.Replace("\"schema\": 1", $"\"schema\": {one}", StringComparison.Ordinal));
        }

        foreach (string other in new[] { "-1", "10", "0.1", "1.00000000000000000000000000000000001", "1e-99999999999", "0", "-0", "1e1" })
        {
            Assert.Equal("schema", Assert.Single(Refused(Example.Replace("\"schema\": 1", $"\"schema\": {other}", StringComparison.Ordinal))).Path);
        }
    }

    [Fact]
    public void A_manifest_of_mistakes_gets_a_short_answer()
    {
        string key = new('k', 32_000);
        string empties = string.Join(',', Enumerable.Repeat("\"\":0", 6_000));
        string[] costly =
        [
            // One long name over thousands of fields written twice, thousands of unknown fields, and the same with a name that hides.
            $"{{\"{key}\":{{{empties}}}}}",
            $"{{{string.Join(',', Enumerable.Range(0, 6_000).Select(i => $"\"{i}\":0"))}}}",
            $"{{\"{key}\":[{string.Join(',', Enumerable.Repeat("\"\\uD800\"", 3_000))}]}}",
            Example.Replace("\"schema\"", $"\"{new string('<', 30_000)}\": 1, \"schema\"", StringComparison.Ordinal),
        ];

        foreach (string json in costly)
        {
            IReadOnlyList<FieldError> errors = Refused(json);

            Assert.InRange(errors.Count, 1, 50);
            Assert.All(errors, error => Assert.InRange(error.Path.Length, 1, 120));
            Assert.InRange(errors.Sum(error => error.Path.Length + error.Message.Length), 1, 50 * 400);
        }

        Assert.Equal(50, Refused(costly[1]).Count);
    }

    [Fact]
    public void What_is_no_right_is_not_compared_with_its_neighbours()
    {
        // Comparing wide objects is the costly part, and says nothing about what is refused already.
        string wide = "{" + string.Join(',', Enumerable.Range(0, 2_000).Select(i => $"\"k{i}\":{i}")) + "}";
        string json = Example.Replace("[\"send_events\"]", $"[{wide}, {wide}, \"read\", \"read\"]", StringComparison.Ordinal);

        IReadOnlyList<FieldError> errors = Refused(json);

        Assert.Equal(["rights[0]", "rights[1]", "rights[3]"], errors.Select(error => error.Path));
        Assert.Contains("repeats", errors[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_in_an_answer_hides_and_marks_up_nothing()
    {
        JsonObject manifest = Parsed();
        manifest["<img src=x>\u202Eab\n\u3164"] = 1;
        string path = Assert.Single(Refused(manifest.ToJsonString())).Path;

        Assert.Equal("\uFFFDimg src=x\uFFFD\uFFFDab\uFFFD\uFFFD", path);

        // Cut between characters, never through one.
        manifest = Parsed();
        manifest[string.Concat(Enumerable.Repeat("\U0001F6AA", 100))] = 1;
        path = Assert.Single(Refused(manifest.ToJsonString())).Path;
        Assert.InRange(path.Length, 100, 120);
        Assert.DoesNotContain(path.EnumerateRunes(), letter => letter == Rune.ReplacementChar);
        Assert.EndsWith("…", path, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(13)]
    public void Nothing_a_module_sends_makes_the_reader_throw(int seed)
    {
        string[] odd =
        [
            "1e99999999999", "-1e-99999999999", "1e400", "9999999999999999999999", "0.0", "null", "true", "{}", "[]", "\"\"", "\"\\uD800\"", "\"\\uDC00x\"",
            "\"\\u0000\"", "\"send_events\"", "\"images\"", "[1e99999999999,1e99999999999]", "{\"\":1,\"\":2}", "{\"en\":1e99999999999}", "{\"\\uD800\":1}",
            "[[[[[[]]]]]]", "{\"en\":{\"en\":{}}}", "\"" + new string('a', 40_000) + "\"", "\"" + string.Concat(Enumerable.Repeat("de-", 9_000)) + "\"",
        ];
        var random = new Random(seed);
        int read = 0;
        int refused = 0;
        for (int i = 0; i < 1_500; i++)
        {
            JsonObject tree = Parsed();
            string[] values = [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => odd[random.Next(odd.Length)])];
            for (int change = 0; change < values.Length; change++)
            {
                Put(tree, $"@{change}", random);
            }

            // The values go in as text, since a tree can hold neither a field written twice nor half a character.
            string text = tree.ToJsonString();
            for (int change = 0; change < values.Length; change++)
            {
                text = text.Replace($"\"@{change}\"", values[change], StringComparison.Ordinal);
            }

            byte[] bytes = Encoding.UTF8.GetBytes(text);
            for (int flips = random.Next(8) == 0 ? random.Next(1, 4) : 0; flips > 0; flips--)
            {
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
            }

            (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = PackageManifestReader.Read(
                random.Next(10) == 0 ? bytes.AsSpan(0, random.Next(bytes.Length)) : bytes, Builtin);

            Assert.Equal(manifest is null, errors.Count > 0);
            Assert.InRange(errors.Count, 0, 50);
            Assert.All(errors, error => Assert.InRange(error.Path.Length, 1, 120));
            read += manifest is null ? 0 : 1;
            refused += errors.Any(error => error.Path != "$") ? 1 : 0;
            Assert.True(manifest is null || manifest.Equals(PackageManifestReader.ReadWritten(PackageManifestWriter.Write(manifest))), $"seed {seed}, {i}: not read back as it was");
        }

        // Guards the test itself: most of it must get past the parser.
        Assert.True(refused > 750, $"only {refused} were refused by a field, {read} read");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Every_manifest_the_reader_accepts_is_written_and_read_back_equal(int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < 400; i++)
        {
            PackageManifest manifest = Good(Generated(random).ToJsonString());

            Assert.Equal(manifest, PackageManifestReader.ReadWritten(PackageManifestWriter.Write(manifest)));
        }
    }

    [Fact]
    public void One_put_together_of_two_is_read_back_though_it_is_longer_than_a_module_may_send()
    {
        PackageManifest held = Good(Long(14));
        PackageManifest sent = Good(Long(1));
        PackageEvent[] more = [.. Enumerable.Range(0, 5).Select(i => sent.Events[0] with { Kind = $"more_{i}" })];
        PackageManifest mixed = sent with { Author = "Someone else", Events = [.. held.Events, .. more] };

        string written = PackageManifestWriter.Write(mixed);

        Assert.True(Encoding.UTF8.GetByteCount(written) > 64 * 1024, "the test means one that is too long to be sent");
        Assert.Equal(mixed, PackageManifestReader.ReadWritten(written));
    }

    [Fact]
    public void A_manifest_saved_with_a_byte_order_mark_is_read_like_any_other()
    {
        byte[] plain = Encoding.UTF8.GetBytes(Example);
        byte[] marked = [.. Encoding.UTF8.Preamble, .. plain];

        (PackageManifest? manifest, IReadOnlyList<FieldError> errors) = PackageManifestReader.Read(marked, new HashSet<string>());

        Assert.Empty(errors);
        Assert.Equal(Good(Example), manifest);

        // One mark, and only at the beginning.
        Assert.Null(PackageManifestReader.Read([.. Encoding.UTF8.Preamble, .. marked], new HashSet<string>()).Manifest);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"schema\": 1")]
    public void What_is_no_manifest_is_read_back_as_none(string text) => Assert.Null(PackageManifestReader.ReadWritten(text));

    /// <summary>A manifest of so many kinds, each named in forty languages with the longest words in letters of four bytes.</summary>
    private static string Long(int kinds)
    {
        string word = string.Concat(Enumerable.Repeat("\U0001F6AA", 20));
        string words = "{\"en\":\"Door\"" + string.Concat(Enumerable.Range(0, 39).Select(i => $",\"de-x{i:00}\":\"{word}\"")) + "}";
        string events = string.Join(',', Enumerable.Range(0, kinds).Select(i => $"{{\"kind\":\"kind_{i}\",\"name\":{words}}}"));
        return $"{{\"schema\":1,\"id\":\"door_contact\",\"version\":\"1.0.0\",\"author\":\"Jane Example\",\"rights\":[],\"name\":{words},\"events\":[{events}]}}";
    }

    /// <summary>A manifest the reader takes, in as many shapes as the form allows.</summary>
    private static JsonObject Generated(Random random)
    {
        string[] tags = ["de", "de-AT", "fr", "pt-BR", "zh-Hant-TW", "uk"];
        string[] words = ["Door", "Tür \"offen\"", "門", "back\\slash", "a/b & c's", "\U0001F6AA open", "e\u0301t\u00E9", "\u05D3\u05DC\u05EA", "{\"en\":1}"];
        JsonObject Words()
        {
            var said = new JsonObject { ["en"] = words[random.Next(words.Length)] };
            foreach (string tag in tags.Where(_ => random.Next(3) == 0))
            {
                said[tag] = words[random.Next(words.Length)];
            }

            return said;
        }

        var events = new JsonArray();
        for (int i = random.Next(0, 21); i > 0; i--)
        {
            var one = new JsonObject { ["kind"] = $"kind_{i}", ["name"] = Words() };
            if (random.Next(2) == 0)
            {
                one["icon"] = PackageIcons.All[random.Next(PackageIcons.All.Count)];
            }

            events.Add((JsonNode)one);
        }

        TokenRights[] closed = [.. Enumerable.Range(0, (int)ModuleRightRules.All + 1).Select(bits => (TokenRights)bits).Where(ModuleRightRules.IsClosed)];
        string[] rights = [.. ModuleRightRules.NamesOf(closed[random.Next(closed.Length)])];
        random.Shuffle(rights);
        return new JsonObject
        {
            ["schema"] = 1,
            ["id"] = $"module_{random.Next(100)}",
            ["version"] = $"{random.Next(3)}.{random.Next(100)}.{random.Next()}",
            ["name"] = Words(),
            ["author"] = words[random.Next(words.Length)],
            ["rights"] = new JsonArray([.. rights.Select(right => (JsonNode)right)]),
            ["events"] = events,
        };
    }

    [Fact]
    public void The_same_manifest_read_twice_is_equal_and_any_change_is_told()
    {
        JsonObject two = Parsed();
        ((JsonArray)two["events"]!).Add((JsonNode)Kind("door_shut"));
        PackageManifest manifest = Good(two.ToJsonString());

        Assert.Equal(manifest, Good(two.ToJsonString()));
        Assert.Equal(manifest.GetHashCode(), Good(two.ToJsonString()).GetHashCode());

        // The order of languages says nothing.
        JsonObject reordered = (JsonObject)two.DeepClone();
        reordered["name"] = new JsonObject { ["de"] = "Türkontakt", ["en"] = "Door contact" };
        Assert.Equal(manifest, Good(reordered.ToJsonString()));
        Assert.Equal(manifest.GetHashCode(), Good(reordered.ToJsonString()).GetHashCode());

        Action<JsonObject>[] changes =
        [
            changed => changed["id"] = "window_contact",
            changed => changed["version"] = "0.1.1",
            changed => changed["name"]!["de"] = "Tür",
            changed => ((JsonObject)changed["name"]!).Remove("de"),
            changed => changed["name"]!["fr"] = "Porte",
            changed => changed["author"] = "John Example",
            changed => changed["rights"] = new JsonArray("read"),
            changed => changed["events"]![0]!["name"]!["en"] = "Opened",
            changed => changed["events"]![0]!["icon"] = "gate",
            changed => ((JsonObject)changed["events"]![0]!).Remove("icon"),
            changed => ((JsonArray)changed["events"]!).RemoveAt(1),
            changed => changed["events"] = new JsonArray(changed["events"]![1]!.DeepClone(), changed["events"]![0]!.DeepClone()),
        ];
        Assert.All(changes, change =>
        {
            JsonObject changed = (JsonObject)two.DeepClone();
            change(changed);
            Assert.NotEqual(manifest, Good(changed.ToJsonString()));
        });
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

        Assert.Equal("$ must have at most 1 field(s).", Assert.Single(Check(new ManifestSchema("""{ "maxProperties": 1 }"""), """{ "a": 1, "b": 2 }""")));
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

    /// <summary>Puts a value somewhere in the tree: in the place of one that is there, or beside it under a new name.</summary>
    private static void Put(JsonNode at, string value, Random random)
    {
        if (at is JsonArray { Count: > 0 } list)
        {
            int i = random.Next(list.Count);
            if (list[i] is JsonObject or JsonArray && random.Next(3) > 0)
            {
                Put(list[i]!, value, random);
            }
            else
            {
                list[i] = value;
            }
        }
        else if (at is JsonObject { Count: > 0 } fields)
        {
            string name = fields.ElementAt(random.Next(fields.Count)).Key;
            if (fields[name] is JsonObject or JsonArray && random.Next(3) > 0)
            {
                Put(fields[name]!, value, random);
            }
            else
            {
                fields[random.Next(4) == 0 ? name + "x" : name] = value;
            }
        }
    }

    private static JsonObject Languages(int count, string words = "Door")
    {
        var languages = new JsonObject { ["en"] = "Door" };
        for (int i = 1; i < count; i++)
        {
            languages[$"{(char)('a' + (i / 26))}{(char)('a' + (i % 26))}x"] = words;
        }

        return languages;
    }

    private static JsonObject Kind(string kind) => new() { ["kind"] = kind, ["name"] = new JsonObject { ["en"] = "Door" } };

    private static IEnumerable<string> Names(JsonElement schema) => schema.GetProperty("enum").EnumerateArray().Select(name => name.GetString()!);

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral).Select(field => (string)field.GetRawConstantValue()!);
}
