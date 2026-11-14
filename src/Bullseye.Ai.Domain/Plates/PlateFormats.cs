using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Ai.Domain.Plates;

/// <summary>A plate formats file that cannot be used, with the reason.</summary>
public sealed class PlateFormatException(string message) : Exception(message);

/// <summary>
/// The plate formats: the module's data file <c>plate-formats.json</c>, shipped in this build, read and checked once.
/// Its shape is <c>plate-formats.schema.json</c>; <see cref="Parse"/> checks that and what a schema cannot say: ids unique, a pattern
/// names only its format's sets, a set holds no character twice, a fold lands on one of the format's characters and never folds away
/// one of them, and a field has a position that is not optional. The reader's pad is the reader's (its model entry's), not the formats':
/// the decoder never counts it as a character. <see cref="Enabled"/> turns <c>plates.formats</c> into the formats tried, in the admin's
/// order.
/// </summary>
public static partial class PlateFormats
{
    /// <summary>The file's name, as embedded.</summary>
    public const string FileName = "plate-formats.json";

    /// <summary>The scripts a format's letters may be in, as the file's <c>scripts</c> lists them.</summary>
    public static readonly IReadOnlyList<string> ScriptIds = ["latin", "cyrillic", "greek", "kana", "other"];

    /// <summary>The most own formats an admin may define (<c>plates.own_formats</c>); the control host's validator holds the same.</summary>
    public const int MaxOwn = 16;

    /// <summary>The most formats the file may hold; <c>plates.formats</c> lists at most these and the own ones (the control host's limits).</summary>
    public const int MaxBuiltin = 48;

    private static readonly Lazy<string> ShippedText = new(() =>
    {
        using Stream stream = typeof(PlateFormats).Assembly.GetManifestResourceStream(FileName)
            ?? throw new PlateFormatException($"{FileName} is not part of this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    private static readonly Lazy<IReadOnlyList<PlateFormat>> Shipped = new(() => Parse(ShippedText.Value));

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyDictionary<char, char>>> ShippedScripts = new(() => ParseScripts(ShippedText.Value));

    /// <summary>The formats that ship with this build, in the file's order.</summary>
    public static IReadOnlyList<PlateFormat> Builtin => Shipped.Value;

    /// <summary>
    /// Each script's letters that look like a Latin capital, as their Latin twins (the file's <c>scripts</c>): what an own format's letters
    /// are written as, and what a read is shown back in its script by. The control host's search fold holds the same (a test keeps them equal).
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<char, char>> Scripts => ShippedScripts.Value;

    /// <summary>
    /// The formats <c>plates.formats</c> enables, in its order (the admin's priority): a JSON array of format ids. An id this build does
    /// not know is passed over (a newer box's), as is one listed twice. Absent or unreadable, the formats enabled by default; an empty
    /// list enables none, so every read is stored as unknown format.
    /// </summary>
    public static IReadOnlyList<PlateFormat> Enabled(IReadOnlyList<PlateFormat> catalogue, string? setting)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        string[]? ids = null;
        if (!string.IsNullOrWhiteSpace(setting))
        {
            try
            {
                ids = JsonSerializer.Deserialize<string[]>(setting);
            }
            catch (JsonException)
            {
                ids = null;
            }
        }

        if (ids is null)
        {
            return [.. catalogue.Where(format => format.EnabledByDefault)];
        }

        return [.. ids.Distinct(StringComparer.Ordinal).Select(id => catalogue.FirstOrDefault(format => format.Id == id)).OfType<PlateFormat>()];
    }

    /// <summary>Reads and checks a formats file. Throws <see cref="PlateFormatException"/> naming the first thing wrong.</summary>
    public static IReadOnlyList<PlateFormat> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException error)
        {
            throw new PlateFormatException($"The plate formats are not JSON: {error.Message}");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 2)
            {
                throw new PlateFormatException("The plate formats must be an object of version 2.");
            }

            if (!root.TryGetProperty("formats", out JsonElement formats) || formats.ValueKind != JsonValueKind.Array)
            {
                throw new PlateFormatException("The plate formats have no formats list.");
            }

            var parsed = new List<PlateFormat>();
            int index = 0;
            foreach (JsonElement element in formats.EnumerateArray())
            {
                PlateFormat format = Format(element, $"formats[{index++}]");
                if (parsed.Any(other => other.Id == format.Id))
                {
                    throw new PlateFormatException($"The plate format id {format.Id} is listed twice.");
                }

                parsed.Add(format);
            }

            if (parsed.Count > MaxBuiltin)
            {
                throw new PlateFormatException($"The plate formats hold {parsed.Count} formats; at most {MaxBuiltin}.");
            }

            return parsed;
        }
    }

    /// <summary>
    /// An admin's own formats (<c>plates.own_formats</c>), as the control host passes the setting on: a JSON array of
    /// <c>{id, name, country?, script, mask, region?, sets: [{name, characters}]}</c>. Each is compiled into a format like the file's: its
    /// letters written as the reader writes them (a letter with a Latin twin in its script as the twin), its fold its script's twins of
    /// them, its mask's positions its main field and the region's its region field (<see cref="PlateMask"/>). The control host refused any
    /// entry that does not compile when it was saved; one that still does not (a setting from a newer box) is passed over, never fatal.
    /// </summary>
    public static IReadOnlyList<PlateFormat> Own(string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting))
        {
            return [];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(setting);
        }
        catch (JsonException)
        {
            return [];
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var own = new List<PlateFormat>();
            foreach (JsonElement element in document.RootElement.EnumerateArray().Take(MaxOwn))
            {
                if (OwnFormat(element) is { } format && own.All(other => other.Id != format.Id))
                {
                    own.Add(format);
                }
            }

            return own;
        }
    }

    private static PlateFormat? OwnFormat(JsonElement element)
    {
        string? Read(string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        string? id = Read("id"), name = Read("name"), script = Read("script"), mask = Read("mask"), region = Read("region");
        string country = Read("country") ?? string.Empty;
        if (id is null || !OwnIdPattern().IsMatch(id) || id.Length > 32 || name is null || script is null || !Scripts.TryGetValue(script, out IReadOnlyDictionary<char, char>? twins)
            || mask is null || (country.Length > 0 && !CountryPattern().IsMatch(country))
            || !element.TryGetProperty("sets", out JsonElement setsElement) || setsElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var sets = new Dictionary<char, string>();
        foreach (JsonElement set in setsElement.EnumerateArray())
        {
            string? setName = set.ValueKind == JsonValueKind.Object && set.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            string? characters = set.ValueKind == JsonValueKind.Object && set.TryGetProperty("characters", out JsonElement c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (setName is not { Length: 1 } || characters is null || !sets.TryAdd(setName[0], PlateMask.Letters(characters, twins)))
            {
                return null;
            }
        }

        if (PlateMask.Positions(mask, sets) is not { } main)
        {
            return null;
        }

        var fields = new List<PlateField> { new("main", main) };
        if (!string.IsNullOrWhiteSpace(region))
        {
            if (PlateMask.Positions(region, sets) is not { } regionPositions)
            {
                return null;
            }

            fields.Add(new PlateField("region", regionPositions));
        }

        if (fields.Sum(field => field.Positions.Count) > PlateMask.MaxPositions || fields.Sum(field => field.Positions.Count(position => position.Optional)) > PlateMask.MaxOptional)
        {
            return null;
        }

        // The fold: the script's letters whose twin is one of the format's.
        HashSet<char> letters = [.. fields.SelectMany(field => field.Positions).SelectMany(position => position.Characters)];
        Dictionary<char, char> fold = twins.Where(pair => letters.Contains(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);
        var layout = new PlateLayout(1, 4, fields.Count > 1 ? PlateRegionBox.Right : PlateRegionBox.None);
        return new PlateFormat(id, country, PlateFormat.OwnKind, false, layout, fields, fold) { Script = script, Name = name };
    }

    private static Dictionary<string, IReadOnlyDictionary<char, char>> ParseScripts(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("scripts", out JsonElement scripts) || scripts.ValueKind != JsonValueKind.Array)
        {
            throw new PlateFormatException("The plate formats have no scripts list.");
        }

        var parsed = new Dictionary<string, IReadOnlyDictionary<char, char>>(StringComparer.Ordinal);
        foreach (JsonElement script in scripts.EnumerateArray())
        {
            string id = Text(script, "id", "scripts");
            var twins = new Dictionary<char, char>();
            foreach (JsonElement pair in Property(script, "lookAlikes", id).EnumerateArray())
            {
                string from = Text(pair, "from", id), to = Text(pair, "to", id);
                if (from.Length != 1 || to.Length != 1 || !char.IsAsciiLetterUpper(to[0]) || !twins.TryAdd(from[0], to[0]))
                {
                    throw new PlateFormatException($"scripts.{id}: a look-alike is one letter onto one Latin capital, each letter once.");
                }
            }

            parsed[id] = twins;
        }

        if (!ScriptIds.SequenceEqual(parsed.Keys))
        {
            throw new PlateFormatException($"The plate formats' scripts must be {string.Join(", ", ScriptIds)}, in that order.");
        }

        return parsed;
    }

    private static PlateFormat Format(JsonElement element, string where)
    {
        string id = Text(element, "id", where);
        if (!IdPattern().IsMatch(id) || id.Length > 32 || id == PlateFormat.Unknown)
        {
            throw new PlateFormatException($"{where}: the id {id} must be a country in lower case, then its kind (ru-car).");
        }

        where = id;
        string country = Text(element, "country", where);
        if (!CountryPattern().IsMatch(country))
        {
            throw new PlateFormatException($"{where}: the country {country} must be ISO 3166-1 alpha-2, in capitals.");
        }

        string kind = Text(element, "kind", where);
        if (kind is not ("car" or "motorcycle" or "trailer"))
        {
            throw new PlateFormatException($"{where}: the kind {kind} must be car, motorcycle or trailer.");
        }

        string script = Text(element, "script", where);
        if (!ScriptIds.Contains(script))
        {
            throw new PlateFormatException($"{where}: the script {script} must be one of {string.Join(", ", ScriptIds)}.");
        }

        string source = Text(element, "source", where);
        if (source.Trim().Length == 0)
        {
            throw new PlateFormatException($"{where}: the source must say where the format is stated, so it can be checked.");
        }

        string? subdivision = null;
        if (element.TryGetProperty("subdivision", out _))
        {
            subdivision = Text(element, "subdivision", where);
            if (!SubdivisionPattern().IsMatch(subdivision) || !subdivision.StartsWith(country + "-", StringComparison.Ordinal))
            {
                throw new PlateFormatException($"{where}: the subdivision {subdivision} must be ISO 3166-2 of its country ({country}-..).");
            }
        }

        bool enabled = Property(element, "enabledByDefault", where).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new PlateFormatException($"{where}: enabledByDefault must be true or false."),
        };

        PlateLayout layout = Layout(Property(element, "layout", where), where);
        Dictionary<string, string> sets = Sets(Property(element, "sets", where), where);
        Dictionary<char, char> fold = Fold(Property(element, "fold", where), sets, where);
        JsonElement fields = Property(element, "fields", where);
        if (fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() == 0)
        {
            throw new PlateFormatException($"{where}: fields must list at least one field.");
        }

        var parsed = new List<PlateField>();
        foreach (JsonElement field in fields.EnumerateArray())
        {
            string name = Text(field, "name", where);
            if (parsed.Any(other => other.Name == name))
            {
                throw new PlateFormatException($"{where}: the field {name} is listed twice.");
            }

            JsonElement pattern = Property(field, "pattern", where);
            if (pattern.ValueKind != JsonValueKind.Array || pattern.GetArrayLength() == 0)
            {
                throw new PlateFormatException($"{where}: the field {name} has no pattern.");
            }

            var positions = new List<PlatePosition>();
            foreach (JsonElement token in pattern.EnumerateArray())
            {
                string text = token.ValueKind == JsonValueKind.String ? token.GetString()! : string.Empty;
                bool optional = text.EndsWith('?');
                string set = optional ? text[..^1] : text;
                if (!sets.TryGetValue(set, out string? characters))
                {
                    throw new PlateFormatException($"{where}: the field {name} names the set {text}, which the format does not have.");
                }

                positions.Add(new PlatePosition(characters, optional));
            }

            if (positions.All(position => position.Optional))
            {
                throw new PlateFormatException($"{where}: the field {name} has only optional positions.");
            }

            parsed.Add(new PlateField(name, positions));
        }

        // The reader reads at most its slots: a longer template could never fit, so a format says its longest forms are left out instead.
        int length = parsed.Sum(field => field.Positions.Count);
        if (length > PlateMask.MaxPositions)
        {
            throw new PlateFormatException($"{where}: {length} positions; the reader reads at most {PlateMask.MaxPositions}, so leave its longest forms out (formsLeftOut).");
        }

        bool formsLeftOut = element.TryGetProperty("formsLeftOut", out JsonElement forms) && forms.ValueKind == JsonValueKind.True;
        string leftOut = element.TryGetProperty("lettersLeftOut", out _) ? Text(element, "lettersLeftOut", where) : string.Empty;
        if (leftOut.Any(letter => !char.IsLetter(letter) || sets.Values.Any(characters => characters.Contains(letter, StringComparison.Ordinal))))
        {
            throw new PlateFormatException($"{where}: lettersLeftOut lists letters the format's sets leave out, so none of them is in a set.");
        }

        return new PlateFormat(id, country, kind, enabled, layout, parsed, fold) { Script = script, Subdivision = subdivision, Source = source, LettersLeftOut = leftOut, FormsLeftOut = formsLeftOut };
    }

    private static PlateLayout Layout(JsonElement element, string where)
    {
        JsonElement lines = Property(element, "lines", where), aspect = Property(element, "aspect", where);
        if (lines.ValueKind != JsonValueKind.Number || !lines.TryGetInt32(out int count) || count is < 1 or > 2)
        {
            throw new PlateFormatException($"{where}: the layout's lines must be 1 or 2.");
        }

        if (aspect.ValueKind != JsonValueKind.Number || aspect.GetDouble() is < 0.5 or > 10)
        {
            throw new PlateFormatException($"{where}: the layout's aspect (width over height) must be 0.5 to 10.");
        }

        PlateRegionBox box = Text(element, "regionBox", where) switch
        {
            "none" => PlateRegionBox.None,
            "right" => PlateRegionBox.Right,
            string other => throw new PlateFormatException($"{where}: the layout's regionBox {other} must be none or right."),
        };
        return new PlateLayout(count, aspect.GetDouble(), box);
    }

    private static Dictionary<string, string> Sets(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() == 0)
        {
            throw new PlateFormatException($"{where}: sets must list at least one set.");
        }

        var sets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement set in element.EnumerateArray())
        {
            string name = Text(set, "name", where), characters = Text(set, "characters", where);
            if (name.Length != 1 || !char.IsAsciiLetterUpper(name[0]))
            {
                throw new PlateFormatException($"{where}: the set name {name} must be one capital letter.");
            }

            if (characters.Length == 0 || characters.Distinct().Count() != characters.Length)
            {
                throw new PlateFormatException($"{where}: the set {name} must hold at least one character, none twice.");
            }

            if (!sets.TryAdd(name, characters))
            {
                throw new PlateFormatException($"{where}: the set {name} is listed twice.");
            }
        }

        return sets;
    }

    private static Dictionary<char, char> Fold(JsonElement element, Dictionary<string, string> sets, string where)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new PlateFormatException($"{where}: fold must be a list.");
        }

        var fold = new Dictionary<char, char>();
        foreach (JsonElement pair in element.EnumerateArray())
        {
            string from = Text(pair, "from", where), to = Text(pair, "to", where);
            if (from.Length != 1 || to.Length != 1 || from == to)
            {
                throw new PlateFormatException($"{where}: a fold is one character onto another.");
            }

            if (!sets.Values.Any(characters => characters.Contains(to[0], StringComparison.Ordinal)))
            {
                throw new PlateFormatException($"{where}: the fold {from} lands on {to}, which no set of the format holds.");
            }

            // A character of the format's own folded onto another would never be read as itself: a "0" folded onto "O" makes 0 unreachable.
            if (sets.Values.Any(characters => characters.Contains(from[0], StringComparison.Ordinal)))
            {
                throw new PlateFormatException($"{where}: the fold {from} is one of the format's own characters, which could then never be read.");
            }

            if (!fold.TryAdd(from[0], to[0]))
            {
                throw new PlateFormatException($"{where}: {from} is folded twice.");
            }

            // A read is shown back in its script by the fold read backwards, which must then say one letter.
            if (fold.Count(pair => pair.Value == to[0]) > 1)
            {
                throw new PlateFormatException($"{where}: two letters fold onto {to}, so a read could not be shown in its script.");
            }
        }

        return fold;
    }

    private static JsonElement Property(JsonElement element, string name, string where) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            ? value
            : throw new PlateFormatException($"{where}: {name} is missing.");

    private static string Text(JsonElement element, string name, string where)
    {
        JsonElement value = Property(element, name, where);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new PlateFormatException(string.Create(CultureInfo.InvariantCulture, $"{where}: {name} must be text."));
    }

    [GeneratedRegex("^[a-z]{2}(-[a-z0-9]+)+$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex CountryPattern();

    [GeneratedRegex("^[A-Z]{2}-[A-Z0-9]{1,3}$")]
    private static partial Regex SubdivisionPattern();

    [GeneratedRegex("^own(-[a-z0-9]+)+$")]
    private static partial Regex OwnIdPattern();

}
