using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Checks a document against <c>module.schema.json</c> (embedded from <c>src/Bullseye.Contracts</c>), so the schema is the one statement
/// of a manifest's shape: the registry refuses a manifest it does not pass, and a plugin's is checked the same way later.
/// <para>
/// Reads the part of JSON Schema 2020-12 the schema uses: <c>type</c>, <c>const</c>, <c>enum</c>, <c>properties</c>, <c>required</c>,
/// <c>additionalProperties: false</c>, <c>items</c>, <c>minItems</c>, <c>maxItems</c>, <c>uniqueItems</c>, <c>minLength</c>, <c>maxLength</c>,
/// <c>pattern</c>, <c>minimum</c> and <c>maximum</c>. A schema with any other keyword is refused when it is loaded, so nothing in it
/// goes unchecked.
/// </para>
/// </summary>
public sealed class ManifestSchema
{
    private const string ResourceName = "module.schema.json";

    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal) { "$schema", "$id", "title", "description" };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "type", "const", "enum", "properties", "required", "additionalProperties", "items", "minItems", "maxItems", "uniqueItems",
        "minLength", "maxLength", "pattern", "minimum", "maximum",
    };

    private readonly JsonElement _root;

    public ManifestSchema(string schemaJson)
    {
        ArgumentNullException.ThrowIfNull(schemaJson);
        using JsonDocument document = JsonDocument.Parse(schemaJson);
        _root = document.RootElement.Clone();
        Known(_root, "#");
    }

    /// <summary>The schema that ships with this build.</summary>
    public static ManifestSchema Builtin()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The module manifest schema is not part of this build.");
        using var reader = new StreamReader(stream);
        return new ManifestSchema(reader.ReadToEnd());
    }

    /// <summary>Every place the document differs from the schema, by JSON path; empty when it passes.</summary>
    public IReadOnlyList<string> Check(JsonElement document)
    {
        var problems = new List<string>();
        Check(_root, document, "$", problems);
        return problems;
    }

    private static void Known(JsonElement schema, string where)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"The module manifest schema at {where} is not an object.");
        }

        foreach (JsonProperty keyword in schema.EnumerateObject())
        {
            if (Annotations.Contains(keyword.Name))
            {
                continue;
            }

            if (!Keywords.Contains(keyword.Name))
            {
                throw new InvalidOperationException($"The module manifest schema uses {keyword.Name} at {where}, which this check does not read.");
            }

            if (keyword.Name == "additionalProperties" && keyword.Value.ValueKind != JsonValueKind.False)
            {
                throw new InvalidOperationException($"The module manifest schema at {where}: additionalProperties may only be false.");
            }
        }

        if (schema.TryGetProperty("properties", out JsonElement properties))
        {
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                Known(property.Value, $"{where}/properties/{property.Name}");
            }
        }

        if (schema.TryGetProperty("items", out JsonElement items))
        {
            Known(items, $"{where}/items");
        }
    }

    private static void Check(JsonElement schema, JsonElement value, string path, List<string> problems)
    {
        if (schema.TryGetProperty("type", out JsonElement type) && !OfType(value, type.GetString()!))
        {
            problems.Add($"{path} must be of type {type.GetString()}.");
            return;
        }

        if (schema.TryGetProperty("const", out JsonElement constant) && !JsonElement.DeepEquals(constant, value))
        {
            problems.Add($"{path} must be {constant.GetRawText()}.");
        }

        if (schema.TryGetProperty("enum", out JsonElement choices) && !choices.EnumerateArray().Any(choice => JsonElement.DeepEquals(choice, value)))
        {
            problems.Add($"{path} must be one of {string.Join(", ", choices.EnumerateArray().Select(choice => choice.GetRawText()))}.");
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                CheckObject(schema, value, path, problems);
                break;
            case JsonValueKind.Array:
                CheckArray(schema, value, path, problems);
                break;
            case JsonValueKind.String:
                CheckString(schema, value.GetString()!, path, problems);
                break;
            case JsonValueKind.Number:
                CheckNumber(schema, value.GetDouble(), path, problems);
                break;
            default:
                break;
        }
    }

    private static void CheckObject(JsonElement schema, JsonElement value, string path, List<string> problems)
    {
        if (schema.TryGetProperty("required", out JsonElement required))
        {
            foreach (string name in required.EnumerateArray().Select(name => name.GetString()!).Where(name => !value.TryGetProperty(name, out _)))
            {
                problems.Add($"{path}.{name} is missing.");
            }
        }

        bool closed = schema.TryGetProperty("additionalProperties", out _);
        bool hasProperties = schema.TryGetProperty("properties", out JsonElement properties);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (hasProperties && properties.TryGetProperty(property.Name, out JsonElement inner))
            {
                Check(inner, property.Value, $"{path}.{property.Name}", problems);
            }
            else if (closed)
            {
                problems.Add($"{path}.{property.Name} is not a field of the manifest.");
            }
        }
    }

    private static void CheckArray(JsonElement schema, JsonElement value, string path, List<string> problems)
    {
        int count = value.GetArrayLength();
        if (schema.TryGetProperty("minItems", out JsonElement minItems) && count < minItems.GetInt32())
        {
            problems.Add($"{path} must have at least {minItems.GetInt32()} item(s).");
        }

        if (schema.TryGetProperty("maxItems", out JsonElement maxItems) && count > maxItems.GetInt32())
        {
            problems.Add($"{path} must have at most {maxItems.GetInt32()} item(s).");
        }

        JsonElement[] items = [.. value.EnumerateArray()];
        if (schema.TryGetProperty("uniqueItems", out JsonElement unique) && unique.GetBoolean())
        {
            for (int i = 0; i < items.Length; i++)
            {
                if (items.Take(i).Any(earlier => JsonElement.DeepEquals(earlier, items[i])))
                {
                    problems.Add($"{path}[{i}] repeats an earlier item.");
                }
            }
        }

        if (schema.TryGetProperty("items", out JsonElement itemSchema))
        {
            for (int i = 0; i < items.Length; i++)
            {
                Check(itemSchema, items[i], string.Create(CultureInfo.InvariantCulture, $"{path}[{i}]"), problems);
            }
        }
    }

    private static void CheckString(JsonElement schema, string text, string path, List<string> problems)
    {
        if (schema.TryGetProperty("minLength", out JsonElement minLength) && text.Length < minLength.GetInt32())
        {
            problems.Add($"{path} must be at least {minLength.GetInt32()} character(s) long.");
        }

        if (schema.TryGetProperty("maxLength", out JsonElement maxLength) && text.Length > maxLength.GetInt32())
        {
            problems.Add($"{path} must be at most {maxLength.GetInt32()} characters long.");
        }

        if (schema.TryGetProperty("pattern", out JsonElement pattern)
            && !Regex.IsMatch(text, Ecma(pattern.GetString()!), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            problems.Add($"{path} must match {pattern.GetString()}.");
        }
    }

    /// <summary>
    /// A schema's closing <c>$</c> as JSON Schema means it: the end of the text. In .NET it also matches before a last line feed,
    /// which would let <c>"demo\n"</c> through.
    /// </summary>
    private static string Ecma(string pattern) =>
        pattern.EndsWith('$') && !pattern.EndsWith(@"\$", StringComparison.Ordinal) ? pattern[..^1] + @"\z" : pattern;

    private static void CheckNumber(JsonElement schema, double number, string path, List<string> problems)
    {
        if (schema.TryGetProperty("minimum", out JsonElement minimum) && number < minimum.GetDouble())
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture, $"{path} must be at least {minimum.GetDouble()}."));
        }

        if (schema.TryGetProperty("maximum", out JsonElement maximum) && number > maximum.GetDouble())
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture, $"{path} must be at most {maximum.GetDouble()}."));
        }
    }

    private static bool OfType(JsonElement value, string type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => throw new InvalidOperationException($"The module manifest schema names the type {type}, which this check does not read."),
    };
}
