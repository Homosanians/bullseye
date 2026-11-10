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

    private static readonly Lazy<IReadOnlyList<PlateFormat>> Shipped = new(() =>
    {
        using Stream stream = typeof(PlateFormats).Assembly.GetManifestResourceStream(FileName)
            ?? throw new PlateFormatException($"{FileName} is not part of this build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    /// <summary>The formats that ship with this build, in the file's order.</summary>
    public static IReadOnlyList<PlateFormat> Builtin => Shipped.Value;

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
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1)
            {
                throw new PlateFormatException("The plate formats must be an object of version 1.");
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

            return parsed;
        }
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

        return new PlateFormat(id, country, kind, enabled, layout, parsed, fold);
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
}
