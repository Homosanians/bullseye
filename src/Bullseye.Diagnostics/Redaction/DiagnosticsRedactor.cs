using System.Collections.Frozen;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Hides sensitive values in a diagnostics file: by field for log properties and JSON fields, and in free text for
/// the seeded values and the address, MAC, email, path and URL patterns. One instance per bundle; call
/// <see cref="BeginFile"/> before hiding anything, so every count belongs to a file.
/// </summary>
/// <remarks>
/// Free text goes through, in order: <see cref="SecretRedactor"/> over the whole text and a login written before a host
/// without a scheme (always, Hide on or off); with Hide on, the URL hosts; the seeded values as written, URL-encoded and
/// JSON-escaped, longest first, in any case, not inside another word or a token it wrote, except one that is a single common
/// word; the host after a masked login; then IPv6, IPv4 (not a version number), MAC, email and home-path patterns. A
/// field whose key names a secret (<c>Password</c>, <c>ApiKey</c>, <c>accessToken</c>) is <c>***</c> in both modes,
/// whatever its value. Tokens never hold
/// the value: seeded cameras, zones, users, people and plates become <c>Camera 3</c> by creation order, whatever key
/// they are logged under; the rest a prefix and 6 hex characters of the install's HMAC (<see cref="TokenKey"/>).
/// </remarks>
public sealed class DiagnosticsRedactor
{
    /// <summary>What replaces a secret, and text that could not be checked in time.</summary>
    private const string Mask = "***";

    private readonly TokenKey key;
    private readonly bool hide;
    private readonly HashSet<string> commonWords;
    private readonly Dictionary<(SensitiveKind Kind, string Value), SeededValue> seededByKind = [];
    private readonly Dictionary<string, SeededValue> seededByValue = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SeededValue> seededInText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Regex? seededWords;
    private readonly Dictionary<string, Dictionary<string, int>> counts = new(StringComparer.Ordinal);
    private readonly HashSet<string> emitted = new(StringComparer.Ordinal);
    private string? file;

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

            // The first kind a value was seeded with names it under any key and in free text, in every way it is written.
            seededByValue.TryAdd(value.Value, value);
            if (!IsCommonWord(value.Value))
            {
                foreach (string form in TextPatterns.Forms(value.Value))
                {
                    seededInText.TryAdd(form, value);
                }
            }
        }

        seededWords = TextPatterns.Words(seededInText.Keys);
    }

    /// <summary>
    /// A snapshot of the tokens this redactor has written in the bundle so far (<c>Camera 3</c>, <c>lan-ip-0a1b2c</c>,
    /// <c>&lt;user&gt;</c>), exactly as written; the leak scan skips a seeded value only inside one of these. Take it
    /// after hiding a file and pass it to <see cref="LeakScan.Find(string, IReadOnlySet{string})"/>.
    /// </summary>
    public IReadOnlySet<string> EmittedTokens => emitted.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>How many values each rule replaced in each file (file, rule, count); no values.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Counts =>
        counts.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(pair.Value, StringComparer.Ordinal),
            StringComparer.Ordinal);

    /// <summary>Hides sensitive values in free text.</summary>
    /// <exception cref="InvalidOperationException">No file was begun.</exception>
    public string HideText(string text)
    {
        RequireFile();
        return Text(text, keepVersions: false);
    }

    /// <summary>Hides a field by its key: secrets are masked, safe values pass, known keys get their kind's token, other strings a token.</summary>
    /// <exception cref="InvalidOperationException">No file was begun.</exception>
    public JsonNode? HideField(string key, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(key);
        RequireFile();
        return Field(key, value);
    }

    /// <summary>Hides one JSON log line: the message and exception as free text, the properties by field.</summary>
    /// <exception cref="InvalidOperationException">No file was begun.</exception>
    public JsonObject HideLogLine(JsonObject line)
    {
        ArgumentNullException.ThrowIfNull(line);
        RequireFile();

        // Layer 1, by field; what it hid in a property is hidden in the line's own message and exception text too, as the
        // message is rendered from those values (layer 2). It runs on the raw text, before the patterns change it.
        JsonNode? properties = null;
        var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (line["p"] is JsonObject raw)
        {
            var hiddenProperties = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> property in raw)
            {
                // The keys are our own placeholder names.
                JsonNode? hidden = Field(property.Key, property.Value);
                hiddenProperties[property.Key] = hidden;
                CollectOwn(property.Value, hidden, own);
            }

            properties = hiddenProperties;
        }
        else if (line["p"] is { } other)
        {
            properties = Field("p", other);
            CollectOwn(other, properties, own);
        }

        // The own values are also looked for as the secret rules and the URL hosts leave them, as those run on the text
        // first.
        foreach ((string value, string hidden) in own.ToArray())
        {
            if (SecretsOnly(value) is { } secretless && !string.IsNullOrWhiteSpace(secretless) && !secretless.StartsWith(Mask, StringComparison.Ordinal))
            {
                own.TryAdd(secretless, hidden);
                if (hide)
                {
                    own.TryAdd(UrlHostsOnly(secretless), hidden);
                }
            }
        }

        string[] ownValues = [.. own.Keys.OrderByDescending(value => value.Length)];
        string Free(string text) => Text(text, keepVersions: false, ownValues, own);

        var result = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> pair in line)
        {
            result[pair.Key] = pair.Key switch
            {
                "t" or "l" or "c" or "e" or "mt" => pair.Value?.DeepClone(),
                "p" => properties,
                "m" => StringOf(pair.Value) is { } message ? JsonValue.Create(Free(message)) : Field(pair.Key, pair.Value),
                "x" when pair.Value is JsonObject exception => Exception(exception, Free),
                _ => Field(pair.Key, pair.Value),
            };
        }

        return result;
    }

    /// <summary>Counts what follows under <paramref name="name"/>; nothing can be hidden before the first file.</summary>
    public void BeginFile(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        file = name;
    }

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string? NumberOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.ToJsonString() : null;

    private void RequireFile()
    {
        if (file is null)
        {
            throw new InvalidOperationException("Begin a file before hiding anything: every count belongs to a file.");
        }
    }

    /// <summary>
    /// Hides free text; <paramref name="keepVersions"/> keeps dotted numbers, for the value of a version key. A log
    /// line's own values (<paramref name="ownValues"/>, with their tokens in <paramref name="own"/>) are replaced after
    /// the secret rules; the tokens this call writes there and in URL hosts are left alone by the seeded pass, and raw
    /// text that only looks like a token is not.
    /// </summary>
    private string Text(string text, bool keepVersions, IReadOnlyList<string>? ownValues = null, Dictionary<string, string>? own = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            // The secret rules read whole sentences, not only URLs: a query or a login without a scheme goes too. They
            // see the text as written, before any token is put in.
            string result = SecretRedactor.RedactAddress(text);
            if (!string.Equals(result, text, StringComparison.Ordinal))
            {
                Count("secret");
            }

            result = TextPatterns.Login().Replace(result, _ => Counted("secret", Mask + "@"));

            // Where this call wrote a token, so later passes of the same call leave it. URL hosts go first and whole, on
            // the text as written, so no own or seeded value leaves part of a host.
            var written = new List<(int Start, int End)>();
            if (hide)
            {
                result = ApplyEdits(result, UrlHostEdits(result, written), written);
            }

            // The line's own values and the seeded values in one pass, the longest match first, never inside a token.
            result = ApplyEdits(result, ValueEdits(result, written, ownValues, own), written);
            if (!hide)
            {
                return result;
            }

            // An email whose name was taken for a login ("to:someone@example.test") keeps no domain either.
            result = TextPatterns.MaskedLoginHost().Replace(result, match => HostToken(match.Value));

            string before = result;
            result = TextPatterns.Ipv6().Replace(before, match => AddressMatch(match, TextPatterns.Ipv6At(before, match), "ipv6"));
            if (!keepVersions)
            {
                result = TextPatterns.Ipv4().Replace(result, match => AddressMatch(match, TextPatterns.ParseAddress(match.Value), "ipv4"));
            }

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

    private JsonNode? Field(string fieldKey, JsonNode? value)
    {
        if (value is null)
        {
            return null;
        }

        if (IsSecretKey(fieldKey))
        {
            return Masked(value);
        }

        switch (value)
        {
            case JsonObject members:
                var hiddenMembers = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> member in members)
                {
                    hiddenMembers[UniqueKey(hiddenMembers, KeyText(member.Key))] = Field(member.Key, member.Value);
                }

                return hiddenMembers;
            case JsonArray items:
                var hiddenItems = new JsonArray();
                foreach (JsonNode? item in items)
                {
                    hiddenItems.Add(Field(fieldKey, item));
                }

                return hiddenItems;
            case JsonValue scalar when scalar.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(FieldText(fieldKey, scalar.GetValue<string>()));
            default:
                return value.DeepClone();
        }
    }

    /// <summary>
    /// A key that names a secret by <see cref="SecretRedactor"/>'s words, unless the key list names that very key
    /// (<c>KeyDirectory</c> is a path, not a key); an ending or a start that passes (<c>AccessTokenId</c>) does not.
    /// </summary>
    private static bool IsSecretKey(string fieldKey) => SecretRedactor.IsSecretName(fieldKey) && !FieldRules.IsListed(fieldKey);

    /// <summary>Every value under a secret key becomes <c>***</c>: no hash, so equal secrets cannot be linked.</summary>
    private JsonNode? Masked(JsonNode? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonObject members:
                var masked = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> member in members)
                {
                    masked[UniqueKey(masked, KeyText(member.Key))] = Masked(member.Value);
                }

                return masked;
            case JsonArray items:
                return new JsonArray([.. items.Select(Masked)]);
            default:
                // A number or a flag too: a PIN can be written as a number.
                return JsonValue.Create(Counted("secret", Mask));
        }
    }

    /// <summary>A JSON key as written in the file: with Hide on it is free text like any other (a dictionary keyed by camera name).</summary>
    private string KeyText(string memberKey) => hide ? Text(memberKey, keepVersions: false) : memberKey;

    /// <summary>Two keys hidden to one token (two spellings of one camera) both stay.</summary>
    private static string UniqueKey(JsonObject members, string memberKey)
    {
        string unique = memberKey;
        for (int n = 2; members.ContainsKey(unique); n++)
        {
            unique = $"{memberKey} ({n})";
        }

        return unique;
    }

    private JsonObject Exception(JsonObject exception, Func<string, string> free)
    {
        var result = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> pair in exception)
        {
            result[pair.Key] = pair.Key switch
            {
                "type" => pair.Value?.DeepClone(),
                "text" when StringOf(pair.Value) is { } text => JsonValue.Create(free(text)),
                _ => Field(pair.Key, pair.Value),
            };
        }

        return result;
    }

    /// <summary>
    /// Pairs every string a property held, in lists and nested objects too, with what layer 1 made of it, so the message
    /// and exception text lose the same values. Members pair by position, as their keys may be hidden.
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
            case (JsonObject members, JsonObject hiddenMembers) when members.Count == hiddenMembers.Count:
                foreach ((KeyValuePair<string, JsonNode?> member, KeyValuePair<string, JsonNode?> hiddenMember) in members.Zip(hiddenMembers))
                {
                    CollectOwn(member.Value, hiddenMember.Value, own);
                }

                break;
            default:
                // A secret goes from the message even when it is a common word or a number.
                bool masked = string.Equals(StringOf(after), Mask, StringComparison.Ordinal);
                if ((StringOf(before) ?? (masked ? NumberOf(before) : null)) is { } raw
                    && StringOf(after) is { } hidden
                    && !string.Equals(raw, hidden, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(raw)
                    && (!IsCommonWord(raw) || masked))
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
            return Text(value, keepVersions: false);
        }

        FieldRule rule = FieldRules.Classify(fieldKey);
        return rule.Rule switch
        {
            // A closed vocabulary still goes through the free-text rules: an address or a secret in a reason goes. A
            // version's dotted number is no address.
            FieldRuleKind.Pass => Text(value, keepVersions: FieldRules.IsVersion(fieldKey)),
            FieldRuleKind.Kind when rule.Kind is { } kind => KindToken(kind, value),
            _ => Counted("field", Hashed(SensitiveKind.Text, value)),
        };
    }

    /// <summary>The token of a field value of a known kind; a seeded value keeps its own token whatever the key.</summary>
    private string KindToken(SensitiveKind kind, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        if (seededByKind.TryGetValue((kind, value.ToUpperInvariant()), out SeededValue? seeded)
            || seededByValue.TryGetValue(value, out seeded))
        {
            return Counted(TextPatterns.Prefix(seeded.Kind), SeedToken(seeded));
        }

        switch (kind)
        {
            case SensitiveKind.Address when value.Contains("://", StringComparison.Ordinal):
            case SensitiveKind.Path:
                return Text(value, keepVersions: false);
            case SensitiveKind.Address:
            case SensitiveKind.Host:
                return HostToken(value);
            default:
                return Counted(TextPatterns.Prefix(kind), Hashed(kind, kind == SensitiveKind.Mac ? TextPatterns.MacDigits(value) : value));
        }
    }

    /// <summary>An address keeps its class (loopback and unspecified stay); a name becomes <c>host-</c> and a hash.</summary>
    private string HostToken(string value) => HostToken(value, count: true);

    private string HostToken(string value, bool count)
    {
        IPAddress? address = TextPatterns.ParseAddress(value);
        if (address is not null)
        {
            string? token = AddressToken(address);
            return token is null ? value : count ? Counted("address", token) : token;
        }

        if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase) || TextPatterns.AddressToken().IsMatch(value))
        {
            return value;
        }

        string host = "host-" + key.Hash6(SensitiveKind.Host, value);
        return count ? Counted("host", host) : host;
    }

    private string? AddressToken(IPAddress address) =>
        AddressClass.Prefix(address) is { } prefix ? prefix + "-" + key.Hash6(SensitiveKind.Address, address.ToString()) : null;

    /// <summary>The hosts of the URLs in <paramref name="text"/> as tokens; a host that touches a token already written stays.</summary>
    private List<(int Start, int Length, string Value)> UrlHostEdits(string text, List<(int Start, int End)> written)
    {
        var edits = new List<(int Start, int Length, string Value)>();
        foreach (Match url in TextPatterns.Url().Matches(text))
        {
            Match host = TextPatterns.UrlHost().Match(url.Value);
            if (!host.Success)
            {
                continue;
            }

            Group name = host.Groups["host"];
            int start = url.Index + name.Index;
            int end = start + name.Length;
            if (written.Any(span => span.Start < end && start < span.End))
            {
                continue;
            }

            string token = HostToken(name.Value);
            if (!string.Equals(token, name.Value, StringComparison.Ordinal))
            {
                edits.Add((start, name.Length, token));
            }
        }

        return edits;
    }

    /// <summary>
    /// The line's own values (both modes) and the seeded values (Hide on) in <paramref name="text"/> as tokens, matched
    /// with the tokens already written blanked out. Of matches that overlap, the leftmost wins and, at one start, the
    /// longest, so a seeded "Anna Smith" wins over an own "Anna"; the winner's token then covers every match it overlaps,
    /// so "Lee Anna Smith" leaves no "Smith".
    /// </summary>
    private List<(int Start, int Length, string Value)> ValueEdits(
        string text,
        List<(int Start, int End)> written,
        IReadOnlyList<string>? ownValues,
        Dictionary<string, string>? own)
    {
        bool withOwn = ownValues is { Count: > 0 } && own is not null;
        bool withSeeded = hide && seededWords is not null;
        var edits = new List<(int Start, int Length, string Value)>();
        if (!withOwn && !withSeeded)
        {
            return edits;
        }

        char[] blankedChars = text.ToCharArray();
        foreach ((int start, int end) in written)
        {
            Array.Fill(blankedChars, '\0', start, end - start);
        }

        string blanked = new(blankedChars);
        var candidates = new List<(int Start, int Length, bool Own)>();
        if (withOwn)
        {
            // On the text as it stands: an own value may hold a URL host token ("onvif://host-…/location/…"), but never
            // lies wholly inside one.
            candidates.AddRange(TextPatterns.WordMatches(text, ownValues!)
                .Where(match => !written.Any(span => span.Start <= match.Start && match.Start + match.Length <= span.End))
                .Select(match => (match.Start, match.Length, true)));
        }

        if (withSeeded)
        {
            // At every start, not only after the last hit, so seeded values that overlap ("Anna Smith", "Smith Orchard")
            // are all seen and folded below. The edges stay the pattern's own: it reads the characters before the start.
            for (Match match = seededWords!.Match(blanked); match.Success; match = seededWords.Match(blanked, match.Index + 1))
            {
                candidates.Add((match.Index, match.Length, false));
            }
        }

        // A candidate that overlaps the winner, or another candidate it was folded into, widens the winner's edit: one
        // token, the winner's, over the union, so no tail of the loser stays.
        (int Start, int End, string Token)? group = null;
        foreach ((int start, int length, bool isOwn) in candidates.OrderBy(match => match.Start).ThenByDescending(match => match.Length))
        {
            if (group is { } current && start < current.End)
            {
                group = current with { End = Math.Max(current.End, start + length) };
                continue;
            }

            AddGroup(group);
            string value = text.Substring(start, length);
            string token = isOwn
                ? Counted("property", own!.TryGetValue(value, out string? hidden) ? hidden : Mask)
                : SeededToken(value);
            group = (start, start + length, token);
        }

        AddGroup(group);
        return edits;

        void AddGroup((int Start, int End, string Token)? done)
        {
            if (done is { } union && !string.Equals(text.Substring(union.Start, union.End - union.Start), union.Token, StringComparison.Ordinal))
            {
                edits.Add((union.Start, union.End - union.Start, union.Token));
            }
        }
    }

    /// <summary>
    /// Applies <paramref name="edits"/> (in order, apart) to <paramref name="text"/> and moves <paramref name="written"/>
    /// with them: a span an edit touches is dropped, and every edit is a written token from then on.
    /// </summary>
    private static string ApplyEdits(string text, List<(int Start, int Length, string Value)> edits, List<(int Start, int End)> written)
    {
        if (edits.Count == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var moved = new List<(int Start, int End)>();
        int copied = 0;
        foreach ((int start, int length, string value) in edits)
        {
            builder.Append(text, copied, start - copied);
            int at = builder.Length;
            builder.Append(value);
            moved.Add((at, builder.Length));
            copied = start + length;
        }

        builder.Append(text, copied, text.Length - copied);
        foreach ((int start, int end) in written)
        {
            if (edits.Any(edit => edit.Start < end && start < edit.Start + edit.Length))
            {
                continue;
            }

            int shift = edits.Where(edit => edit.Start + edit.Length <= start).Sum(edit => edit.Value.Length - edit.Length);
            moved.Add((start + shift, end + shift));
        }

        written.Clear();
        written.AddRange(moved);
        return builder.ToString();
    }

    /// <summary>What the URL-host pass leaves of <paramref name="value"/>, without counting.</summary>
    private string UrlHostsOnly(string value)
    {
        List<(int Start, int Length, string Value)> edits = [];
        foreach (Match url in TextPatterns.Url().Matches(value))
        {
            Match host = TextPatterns.UrlHost().Match(url.Value);
            if (host.Success)
            {
                Group name = host.Groups["host"];
                edits.Add((url.Index + name.Index, name.Length, HostToken(name.Value, count: false)));
            }
        }

        return ApplyEdits(value, edits, []);
    }

    /// <summary>What the secret rules leave of <paramref name="value"/>, without counting; null if it cannot be read in time.</summary>
    private static string? SecretsOnly(string value)
    {
        try
        {
            return TextPatterns.Login().Replace(SecretRedactor.RedactAddress(value), Mask + "@");
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private string SeededToken(string written) =>
        seededInText.TryGetValue(written, out SeededValue? seeded)
            ? SeedReplacement(seeded, written)
            : Counted("seed", Hashed(SensitiveKind.Text, written));

    private string SeedReplacement(SeededValue seeded, string written)
    {
        string token = SeedToken(seeded);
        if (string.Equals(token, written, StringComparison.Ordinal))
        {
            // A camera named as its own token ("Camera 1" made first) stays, and is a token all the same.
            return Emitted(written);
        }

        return Counted(TextPatterns.Prefix(seeded.Kind), token);
    }

    /// <summary>A seeded value's token: <c>Camera 3</c> for the numbered kinds, the address class or a hash for the rest.</summary>
    private string SeedToken(SeededValue seeded) => seeded.Kind switch
    {
        _ when TextPatterns.IsNumbered(seeded.Kind) => $"{seeded.Kind} {seeded.Order}",
        SensitiveKind.Address or SensitiveKind.Host => TextPatterns.ParseAddress(seeded.Value) is { } address
            ? AddressToken(address) ?? seeded.Value
            : "host-" + key.Hash6(SensitiveKind.Host, seeded.Value),
        SensitiveKind.Mac => Hashed(SensitiveKind.Mac, TextPatterns.MacDigits(seeded.Value)),
        _ => Hashed(seeded.Kind, seeded.Value),
    };

    private string Hashed(SensitiveKind kind, string value) => TextPatterns.Prefix(kind) + "-" + key.Hash6(kind, value);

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
            : Counted("path", match.Groups["prefix"].Value + Emitted(User));
    }

    /// <summary>Keeps <paramref name="token"/> in <see cref="EmittedTokens"/> when it is token-shaped (not a path or a whole field).</summary>
    private string Emitted(string token)
    {
        if (TextPatterns.IsToken(token))
        {
            emitted.Add(token);
        }

        return token;
    }

    private string Counted(string rule, string token)
    {
        Count(rule);
        return Emitted(token);
    }

    private void Count(string rule)
    {
        string current = file ?? throw new InvalidOperationException("Begin a file before hiding anything: every count belongs to a file.");
        if (!counts.TryGetValue(current, out Dictionary<string, int>? rules))
        {
            rules = new Dictionary<string, int>(StringComparer.Ordinal);
            counts[current] = rules;
        }

        rules[rule] = rules.GetValueOrDefault(rule) + 1;
    }
}
