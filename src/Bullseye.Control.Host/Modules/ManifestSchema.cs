using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Checks a document against a schema embedded from <c>src/Bullseye.Contracts</c>, so the schema is the one statement of a manifest's
/// shape: <c>module.schema.json</c> for the modules that are part of Bullseye, whose registry refuses a manifest it does not pass, and
/// <c>module-package.schema.json</c> for the added ones.
/// <para>
/// Reads the part of JSON Schema 2020-12 the schema uses: <c>type</c>, <c>const</c>, <c>enum</c>, <c>properties</c>, <c>required</c>,
/// <c>additionalProperties</c> (false or a schema), <c>propertyNames</c> (the length and the pattern of a name),
/// <c>maxProperties</c>, <c>items</c>, <c>minItems</c>, <c>maxItems</c>, <c>uniqueItems</c>, <c>minLength</c>, <c>maxLength</c>, <c>pattern</c>, <c>minimum</c> and <c>maximum</c>. A schema with any other keyword is refused when it is loaded, so nothing in it
/// goes unchecked.
/// </para>
/// </summary>
public sealed class ManifestSchema
{
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal) { "$schema", "$id", "title", "description" };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "type", "const", "enum", "properties", "required", "additionalProperties", "propertyNames", "maxProperties", "items", "minItems", "maxItems", "uniqueItems",
        "minLength", "maxLength", "pattern", "minimum", "maximum",
    };

    private readonly JsonElement _root;

    /// <summary>One place a document differs from the schema: its JSON path, and what is wrong there.</summary>
    internal readonly record struct Problem(string Path, string Message);

    /// <summary>The problems found so far, no more than were asked for.</summary>
    private sealed class Found(int most)
    {
        public List<Problem> All { get; } = [];

        public bool Full => All.Count >= most;

        public void Add(Problem problem)
        {
            if (!Full)
            {
                All.Add(problem);
            }
        }
    }

    public ManifestSchema(string schemaJson)
    {
        ArgumentNullException.ThrowIfNull(schemaJson);
        using JsonDocument document = JsonDocument.Parse(schemaJson);
        _root = document.RootElement.Clone();
        Known(_root, "#");
    }

    /// <summary>The schema of the modules that are part of Bullseye, as it ships with this build.</summary>
    public static ManifestSchema Builtin() => Embedded("module.schema.json");

    /// <summary>The schema of the modules added to Bullseye, as it ships with this build.</summary>
    public static ManifestSchema Package() => Embedded("module-package.schema.json");

    private static ManifestSchema Embedded(string resource)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("The module manifest schema is not part of this build.");
        using var reader = new StreamReader(stream);
        return new ManifestSchema(reader.ReadToEnd());
    }

    /// <summary>Every place the document differs from the schema, by JSON path; empty when it passes.</summary>
    public IReadOnlyList<string> Check(JsonElement document) => [.. Problems(document).Select(problem => $"{problem.Path} {problem.Message}")];

    /// <summary>The same, with the path apart from what is wrong there. The check ends with the last of <paramref name="most"/> problems.</summary>
    internal IReadOnlyList<Problem> Problems(JsonElement document, int most = int.MaxValue)
    {
        var problems = new Found(most);
        Check(_root, document, "$", problems);
        return problems.All;
    }

    /// <summary>The path of a field of what is at <paramref name="path"/>. A field whose name is empty has a path that can be seen.</summary>
    internal static string Under(string path, string name) => $"{path}.{(name.Length == 0 ? "(empty)" : name)}";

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

            if (keyword.Name == "additionalProperties" && keyword.Value.ValueKind is not (JsonValueKind.False or JsonValueKind.Object))
            {
                throw new InvalidOperationException($"The module manifest schema at {where}: additionalProperties may only be false or a schema.");
            }

            if (keyword.Name == "propertyNames" && keyword.Value.EnumerateObject().Any(rule => rule.Name is not ("minLength" or "maxLength" or "pattern")))
            {
                throw new InvalidOperationException($"The module manifest schema at {where}: propertyNames may only hold a length and a pattern.");
            }

            if (keyword.Name == "additionalProperties" && keyword.Value.ValueKind == JsonValueKind.Object)
            {
                Known(keyword.Value, $"{where}/{keyword.Name}");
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

    private static void Check(JsonElement schema, JsonElement value, string path, Found problems)
    {
        if (schema.TryGetProperty("type", out JsonElement type) && !OfType(value, type.GetString()!))
        {
            problems.Add(new(path, $"must be of type {type.GetString()}."));
            return;
        }

        if (schema.TryGetProperty("const", out JsonElement constant) && !Same(constant, value))
        {
            problems.Add(new(path, $"must be {constant.GetRawText()}."));
        }

        if (schema.TryGetProperty("enum", out JsonElement choices) && !choices.EnumerateArray().Any(choice => Same(choice, value)))
        {
            problems.Add(new(path, $"must be one of {string.Join(", ", choices.EnumerateArray().Select(choice => choice.GetRawText()))}."));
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
                CheckNumber(schema, value, path, problems);
                break;
            default:
                break;
        }
    }

    private static void CheckObject(JsonElement schema, JsonElement value, string path, Found problems)
    {
        if (schema.TryGetProperty("required", out JsonElement required))
        {
            foreach (string name in required.EnumerateArray().Select(name => name.GetString()!).Where(name => !value.TryGetProperty(name, out _)))
            {
                problems.Add(new(Under(path, name), "is missing."));
            }
        }

        // The fields of what has too many are not looked at, as with a list that is too long.
        if (schema.TryGetProperty("maxProperties", out JsonElement maxProperties) && value.EnumerateObject().Skip(maxProperties.GetInt32()).Any())
        {
            problems.Add(new(path, $"must have at most {maxProperties.GetInt32()} field(s)."));
            return;
        }

        bool others = schema.TryGetProperty("additionalProperties", out JsonElement other);
        bool namesRuled = schema.TryGetProperty("propertyNames", out JsonElement names);
        bool hasProperties = schema.TryGetProperty("properties", out JsonElement properties);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (problems.Full)
            {
                return;
            }

            if (namesRuled)
            {
                var wrong = new Found(1);
                CheckString(names, property.Name, Under(path, property.Name), wrong);
                if (wrong.Full)
                {
                    problems.Add(wrong.All[0] with { Message = $"has a name that {wrong.All[0].Message}" });
                    continue;
                }
            }

            if (hasProperties && properties.TryGetProperty(property.Name, out JsonElement inner))
            {
                Check(inner, property.Value, Under(path, property.Name), problems);
            }
            else if (others && other.ValueKind == JsonValueKind.False)
            {
                problems.Add(new(Under(path, property.Name), "is not a field of the manifest."));
            }
            else if (others)
            {
                Check(other, property.Value, Under(path, property.Name), problems);
            }
        }
    }

    private static void CheckArray(JsonElement schema, JsonElement value, string path, Found problems)
    {
        int count = value.GetArrayLength();
        if (schema.TryGetProperty("minItems", out JsonElement minItems) && count < minItems.GetInt32())
        {
            problems.Add(new(path, $"must have at least {minItems.GetInt32()} item(s)."));
        }

        if (schema.TryGetProperty("maxItems", out JsonElement maxItems) && count > maxItems.GetInt32())
        {
            problems.Add(new(path, $"must have at most {maxItems.GetInt32()} item(s)."));

            // The items of a list that is too long are not looked at: comparing every one with every other takes long, and a module's text is not trusted.
            return;
        }

        bool ruled = schema.TryGetProperty("items", out JsonElement itemSchema);
        bool unique = schema.TryGetProperty("uniqueItems", out JsonElement once) && once.GetBoolean();
        var good = new List<JsonElement>();
        int i = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (problems.Full)
            {
                return;
            }

            string at = string.Create(CultureInfo.InvariantCulture, $"{path}[{i++}]");
            int before = problems.All.Count;
            if (ruled)
            {
                Check(itemSchema, item, at, problems);
            }

            // Only what is no mistake by itself is compared: what a module sent may be wide, and comparing it costs the most.
            if (!unique || problems.All.Count > before)
            {
                continue;
            }

            if (good.Exists(earlier => Same(earlier, item)))
            {
                problems.Add(new(at, "repeats an earlier item."));
            }

            good.Add(item);
        }
    }

    private static void CheckString(JsonElement schema, string text, string path, Found problems)
    {
        if (schema.TryGetProperty("minLength", out JsonElement minLength) && text.Length < minLength.GetInt32())
        {
            problems.Add(new(path, $"must be at least {minLength.GetInt32()} character(s) long."));
        }

        if (schema.TryGetProperty("maxLength", out JsonElement maxLength) && text.Length > maxLength.GetInt32())
        {
            problems.Add(new(path, $"must be at most {maxLength.GetInt32()} characters long."));

            // No pattern is tried on a text of any length.
            return;
        }

        if (schema.TryGetProperty("pattern", out JsonElement pattern)
            && !Regex.IsMatch(text, Ecma(pattern.GetString()!), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            problems.Add(new(path, $"must match {pattern.GetString()}."));
        }
    }

    /// <summary>
    /// A schema's closing <c>$</c> as JSON Schema means it: the end of the text. In .NET it also matches before a last line feed,
    /// which would let <c>"demo\n"</c> through.
    /// </summary>
    private static string Ecma(string pattern) =>
        pattern.EndsWith('$') && !pattern.EndsWith(@"\$", StringComparison.Ordinal) ? pattern[..^1] + @"\z" : pattern;

    private static void CheckNumber(JsonElement schema, JsonElement value, string path, Found problems)
    {
        // Read only where a rule asks for it: JSON has numbers that no type here holds.
        if (!schema.TryGetProperty("minimum", out _) && !schema.TryGetProperty("maximum", out _))
        {
            return;
        }

        if (!value.TryGetDouble(out double number))
        {
            problems.Add(new(path, "is a number out of range."));
            return;
        }

        if (schema.TryGetProperty("minimum", out JsonElement minimum) && number < minimum.GetDouble())
        {
            problems.Add(new(path, string.Create(CultureInfo.InvariantCulture, $"must be at least {minimum.GetDouble()}.")));
        }

        if (schema.TryGetProperty("maximum", out JsonElement maximum) && number > maximum.GetDouble())
        {
            problems.Add(new(path, string.Create(CultureInfo.InvariantCulture, $"must be at most {maximum.GetDouble()}.")));
        }
    }

    /// <summary>
    /// True when two values say the same. <see cref="JsonElement.DeepEquals"/> throws for a number whose exponent is beyond its own range, so
    /// a document that comes from outside is not given to it.
    /// </summary>
    private static bool Same(JsonElement one, JsonElement other)
    {
        if (one.ValueKind != other.ValueKind)
        {
            return false;
        }

        return one.ValueKind switch
        {
            JsonValueKind.Number => Value(one.GetRawText()) == Value(other.GetRawText()),
            JsonValueKind.String => string.Equals(one.GetString(), other.GetString(), StringComparison.Ordinal),
            JsonValueKind.Array => one.GetArrayLength() == other.GetArrayLength()
                && one.EnumerateArray().Zip(other.EnumerateArray()).All(pair => Same(pair.First, pair.Second)),
            JsonValueKind.Object => one.EnumerateObject().Count() == other.EnumerateObject().Count()
                && one.EnumerateObject().All(field => other.TryGetProperty(field.Name, out JsonElement same) && Same(field.Value, same)),
            _ => true,
        };
    }

    /// <summary>
    /// A JSON number as its value and not its spelling: its sign, its digits without the zeros at either end, and the power of ten they are
    /// multiplied by. <c>1</c>, <c>1.0</c> and <c>10e-1</c> are one number, and no zero has a sign.
    /// </summary>
    private static (bool Negative, string Digits, BigInteger Power) Value(string number)
    {
        int e = number.IndexOfAny(['e', 'E']);
        BigInteger power = e < 0 ? BigInteger.Zero : BigInteger.Parse(number.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string mantissa = (e < 0 ? number : number[..e]).TrimStart('-');
        int dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        string digits = (dot < 0 ? mantissa : mantissa.Remove(dot, 1)).TrimStart('0');
        string bare = digits.TrimEnd('0');
        return bare.Length == 0
            ? (false, string.Empty, BigInteger.Zero)
            : (number[0] == '-', bare, power - (dot < 0 ? 0 : mantissa.Length - dot - 1) + (digits.Length - bare.Length));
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
