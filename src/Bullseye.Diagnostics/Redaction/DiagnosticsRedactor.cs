using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Hides sensitive values in a diagnostics file: by field for log properties and JSON fields, and in free text for
/// the seeded values and the address, MAC, email, path and URL patterns. One instance per bundle.
/// </summary>
/// <remarks>
/// Free text goes through, in order: <see cref="SecretRedactor"/> over the whole text and a login written before a host
/// without a scheme (always, Hide on or off); with Hide on, the URL hosts; the seeded values as written, URL-encoded and
/// JSON-escaped, longest first, in any case, not inside another word, except one that is a single common word; then
/// IPv6, IPv4, MAC, email and home-path patterns. Tokens never hold the value: seeded cameras, zones, users,
/// people and plates become <c>Camera 3</c> by creation order; the rest a prefix and 6 hex characters of the install's
/// HMAC (<see cref="TokenKey"/>).
/// </remarks>
public sealed class DiagnosticsRedactor
{
    /// <summary>What replaces text that could not be checked in time.</summary>
    private const string Mask = "***";

    private readonly TokenKey key;
    private readonly bool hide;
    private readonly HashSet<string> commonWords;
    private readonly Dictionary<(SensitiveKind Kind, string Value), SeededValue> seededByKind = [];
    private readonly Dictionary<string, SeededValue> seededInText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? seededWords;
    private readonly Dictionary<string, Dictionary<string, int>> counts = new(StringComparer.Ordinal);
    private string file = string.Empty;

    /// <summary>
    /// Builds a redactor over <paramref name="seed"/>. With <paramref name="hide"/> off only secrets go.
    /// <paramref name="commonWords"/> are the words of our own message templates plus the values of our closed
    /// vocabularies (stream names, states, reasons, codecs), in any letter case. A seeded value that is one common word
    /// (a camera called "Main" or "Gate") is hidden in fields only: in free text it cannot be told from the log's own
    /// words, so it is left there and the leak scan does not look for it (<see cref="LeakScan.Unscannable"/>).
    /// </summary>
    public DiagnosticsRedactor(RedactionSeed seed, TokenKey key, bool hide, IEnumerable<string> commonWords)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(commonWords);
        this.key = key;
        this.hide = hide;
        this.commonWords = new HashSet<string>(commonWords, StringComparer.OrdinalIgnoreCase);

        foreach (SeededValue value in seed.Values)
        {
            if (string.IsNullOrWhiteSpace(value.Value))
            {
                continue;
            }

            seededByKind.TryAdd((value.Kind, value.Value.ToUpperInvariant()), value);
            if (!IsCommonWord(value.Value))
            {
                // The first kind a value was seeded with names it in free text, in every way it is written.
                foreach (string form in TextPatterns.Forms(value.Value))
                {
                    seededInText.TryAdd(form, value);
                }
            }
        }

        seededWords = TextPatterns.Words(seededInText.Keys);
    }

    /// <summary>How many values each rule replaced in each file (file, rule, count); no values.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Counts =>
        counts.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(pair.Value, StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>Hides sensitive values in free text.</summary>
    public string HideText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            // The secret rules read whole sentences, not only URLs: a query or a login without a scheme goes too.
            string result = SecretRedactor.RedactAddress(text);
            if (!string.Equals(result, text, StringComparison.Ordinal))
            {
                Count("secret");
            }

            result = TextPatterns.Login().Replace(result, _ => Counted("secret", Mask + "@"));
            if (!hide)
            {
                return result;
            }

            result = TextPatterns.Url().Replace(result, match => UrlHost(match.Value));

            if (seededWords is not null)
            {
                result = seededWords.Replace(result, SeededToken);
            }

            string before = result;
            result = TextPatterns.Ipv6().Replace(before, match => AddressMatch(match, TextPatterns.Ipv6At(before, match), "ipv6"));
            result = TextPatterns.Ipv4().Replace(result, match => AddressMatch(match, TextPatterns.ParseAddress(match.Value), "ipv4"));
            result = TextPatterns.Mac().Replace(result, match => Counted("mac", "mac-" + key.Hash6(SensitiveKind.Mac, TextPatterns.MacDigits(match.Value))));
            result = TextPatterns.Email().Replace(result, match => Counted("email", "email-" + key.Hash6(SensitiveKind.Email, match.Value)));
            result = TextPatterns.HomePath().Replace(result, HomePath);
            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to show nothing than something that may be sensitive.
            Count("timeout");
            return Mask;
        }
    }

    /// <summary>Hides a field by its key: safe values pass, known keys get their kind's token, other strings a token.</summary>
    public JsonNode? HideField(string key, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        switch (value)
        {
            case null:
                return null;
            case JsonObject members:
                var hiddenMembers = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> member in members)
                {
                    hiddenMembers[member.Key] = HideField(member.Key, member.Value);
                }

                return hiddenMembers;
            case JsonArray items:
                var hiddenItems = new JsonArray();
                foreach (JsonNode? item in items)
                {
                    hiddenItems.Add(HideField(key, item));
                }

                return hiddenItems;
            case JsonValue scalar when scalar.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(FieldText(key, scalar.GetValue<string>()));
            default:
                return value.DeepClone();
        }
    }

    /// <summary>Hides one JSON log line: the message and exception as free text, the properties by field.</summary>
    public JsonObject HideLogLine(JsonObject line)
    {
        ArgumentNullException.ThrowIfNull(line);

        // Layer 1, by field; what it hid in a property is hidden in the line's own message and exception text too, as the
        // message is rendered from those values (layer 2). It runs on the raw text, before the patterns change it.
        JsonObject? properties = null;
        var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (line["p"] is JsonObject raw)
        {
            properties = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> property in raw)
            {
                JsonNode? hidden = HideField(property.Key, property.Value);
                properties[property.Key] = hidden;
                if (hide)
                {
                    CollectOwn(property.Value, hidden, own);
                }
            }
        }

        // Matched ordinally, not by a regex built for each line.
        string[] ownValues = [.. own.Keys.OrderByDescending(value => value.Length)];
        string Free(string text)
        {
            text = TextPatterns.ReplaceWords(text, ownValues, written => Counted("property", own.TryGetValue(written, out string? token) ? token : Mask));
            return HideText(text);
        }

        var result = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> pair in line)
        {
            result[pair.Key] = pair.Key switch
            {
                "t" or "l" or "c" or "e" or "mt" => pair.Value?.DeepClone(),
                "p" => properties ?? pair.Value?.DeepClone(),
                "m" => StringOf(pair.Value) is { } message ? JsonValue.Create(Free(message)) : HideField(pair.Key, pair.Value),
                "x" when pair.Value is JsonObject exception => Exception(exception, Free),
                _ => HideField(pair.Key, pair.Value),
            };
        }

        return result;
    }

    /// <summary>Counts what follows under <paramref name="name"/>.</summary>
    public void BeginFile(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        file = name;
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private JsonObject Exception(JsonObject exception, Func<string, string> free)
    {
        var result = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> pair in exception)
        {
            result[pair.Key] = pair.Key switch
            {
                "type" => pair.Value?.DeepClone(),
                "text" when StringOf(pair.Value) is { } text => JsonValue.Create(free(text)),
                _ => HideField(pair.Key, pair.Value),
            };
        }

        return result;
    }

    /// <summary>
    /// Pairs every string a property held, in lists and nested objects too, with what layer 1 made of it, so the message
    /// and exception text lose the same values.
    /// </summary>
    private void CollectOwn(JsonNode? before, JsonNode? after, Dictionary<string, string> own)
    {
        switch (before, after)
        {
            case (JsonArray items, JsonArray hiddenItems) when items.Count == hiddenItems.Count:
                for (int i = 0; i < items.Count; i++)
                {
                    CollectOwn(items[i], hiddenItems[i], own);
                }

                break;
            case (JsonObject members, JsonObject hiddenMembers):
                foreach (KeyValuePair<string, JsonNode?> member in members)
                {
                    CollectOwn(member.Value, hiddenMembers[member.Key], own);
                }

                break;
            default:
                if (StringOf(before) is { } raw
                    && StringOf(after) is { } hidden
                    && !string.Equals(raw, hidden, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(raw)
                    && !IsCommonWord(raw))
                {
                    own.TryAdd(raw, hidden);
                }

                break;
        }
    }

    private bool IsCommonWord(string value) => commonWords.Contains(value.Trim());

    private string FieldText(string fieldKey, string value)
    {
        if (!hide)
        {
            return HideText(value);
        }

        FieldRule rule = FieldRules.Classify(fieldKey);
        return rule.Rule switch
        {
            // A closed vocabulary still goes through the free-text rules: an address or a secret in a reason goes.
            FieldRuleKind.Pass => HideText(value),
            FieldRuleKind.Kind when rule.Kind is { } kind => KindToken(kind, value),
            _ => Counted("field", Hashed(SensitiveKind.Text, value)),
        };
    }

    /// <summary>The token of a field value of a known kind.</summary>
    private string KindToken(SensitiveKind kind, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        switch (kind)
        {
            case SensitiveKind.Address when value.Contains("://", StringComparison.Ordinal):
            case SensitiveKind.Path:
                return HideText(value);
            case SensitiveKind.Address:
            case SensitiveKind.Host:
                return HostToken(value);
            default:
                return seededByKind.TryGetValue((kind, value.ToUpperInvariant()), out SeededValue? seeded)
                    ? Counted(Prefix(kind), SeedToken(seeded))
                    : Counted(Prefix(kind), Hashed(kind, kind == SensitiveKind.Mac ? TextPatterns.MacDigits(value) : value));
        }
    }

    /// <summary>An address keeps its class (loopback and unspecified stay); a name becomes <c>host-</c> and a hash.</summary>
    private string HostToken(string value)
    {
        IPAddress? address = TextPatterns.ParseAddress(value);
        if (address is not null)
        {
            string? token = AddressToken(address);
            return token is null ? value : Counted("address", token);
        }

        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase) || TextPatterns.AddressToken().IsMatch(value))
        {
            return value;
        }

        return Counted("host", "host-" + key.Hash6(SensitiveKind.Host, value));
    }

    private string? AddressToken(IPAddress address) =>
        AddressClass.Prefix(address) is { } prefix ? prefix + "-" + key.Hash6(SensitiveKind.Address, address.ToString()) : null;

    /// <summary>A URL's host becomes a token; its login and secrets are gone already.</summary>
    private string UrlHost(string url) =>
        TextPatterns.UrlHost().Replace(url, host => host.Groups["scheme"].Value + HostToken(host.Groups["host"].Value), 1);

    private string SeededToken(Match match) =>
        seededInText.TryGetValue(match.Value, out SeededValue? seeded)
            ? SeedReplacement(seeded, match.Value)
            : Counted("seed", Hashed(SensitiveKind.Text, match.Value));

    private string SeedReplacement(SeededValue seeded, string written)
    {
        string token = SeedToken(seeded);
        return string.Equals(token, written, StringComparison.Ordinal) ? written : Counted(Prefix(seeded.Kind), token);
    }

    /// <summary>A seeded value's token: <c>Camera 3</c> for the numbered kinds, the address class or a hash for the rest.</summary>
    private string SeedToken(SeededValue seeded) => seeded.Kind switch
    {
        SensitiveKind.Camera or SensitiveKind.Zone or SensitiveKind.User or SensitiveKind.Person or SensitiveKind.Plate =>
            $"{seeded.Kind} {seeded.Order}",
        SensitiveKind.Address or SensitiveKind.Host => TextPatterns.ParseAddress(seeded.Value) is { } address
            ? AddressToken(address) ?? seeded.Value
            : "host-" + key.Hash6(SensitiveKind.Host, seeded.Value),
        SensitiveKind.Mac => Hashed(SensitiveKind.Mac, TextPatterns.MacDigits(seeded.Value)),
        _ => Hashed(seeded.Kind, seeded.Value),
    };

    private string Hashed(SensitiveKind kind, string value) => Prefix(kind) + "-" + key.Hash6(kind, value);

    private string AddressMatch(Match match, IPAddress? address, string rule)
    {
        string? token = address is null ? null : AddressToken(address);
        return token is null ? match.Value : Counted(rule, token);
    }

    private string HomePath(Match match)
    {
        const string User = "<user>";
        return string.Equals(match.Groups["user"].Value, User, StringComparison.Ordinal)
            ? match.Value
            : Counted("path", match.Groups["prefix"].Value + User);
    }

    private static string Prefix(SensitiveKind kind) => kind switch
    {
        SensitiveKind.Camera => "camera",
        SensitiveKind.Zone => "zone",
        SensitiveKind.User => "user",
        SensitiveKind.Person => "person",
        SensitiveKind.Plate => "plate",
        SensitiveKind.Serial => "serial",
        SensitiveKind.Mac => "mac",
        SensitiveKind.Email => "email",
        SensitiveKind.Host => "host",
        SensitiveKind.Address => "address",
        SensitiveKind.Path => "path",
        _ => "text",
    };

    private string Counted(string rule, string token)
    {
        Count(rule);
        return token;
    }

    private void Count(string rule)
    {
        if (!counts.TryGetValue(file, out Dictionary<string, int>? rules))
        {
            rules = new Dictionary<string, int>(StringComparer.Ordinal);
            counts[file] = rules;
        }

        rules[rule] = rules.GetValueOrDefault(rule) + 1;
    }
}
