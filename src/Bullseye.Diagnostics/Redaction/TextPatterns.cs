using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// The patterns the redactor hides and the leak scan looks for again, and the matchers both use for known values.
/// Only a value's own kind of character blocks an edge: digits and dots for an IPv4 address, hex digits and separators
/// for IPv6 and MAC, letters next to a name that starts or ends with a letter. So an underscore, a digit next to a name
/// or a letter next to an IPv4 address is an edge, and <c>snapshot_192.168.1.64.jpg</c> and <c>Back Gate_main</c> are
/// found.
/// </summary>
internal static partial class TextPatterns
{
    internal const int TimeoutMilliseconds = 2000;

    private const RegexOptions Options = RegexOptions.CultureInvariant;

    private static readonly Regex TokenPattern = BuildToken();

    /// <summary>An absolute URL of any scheme, to the next whitespace or quote.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9+.-])[A-Za-z][A-Za-z0-9+.-]*://[^\s""'<>]+", Options, TimeoutMilliseconds)]
    internal static partial Regex Url();

    /// <summary>The host of a URL whose login is already gone: a bracketed IPv6 address or a name up to the port or path.</summary>
    [GeneratedRegex(@"^(?<scheme>[A-Za-z][A-Za-z0-9+.-]*://)(?<host>\[[^\]\s]*\]|[^/:?#\s\[\]]+)", Options, TimeoutMilliseconds)]
    internal static partial Regex UrlHost();

    /// <summary>A token this redactor made, so it is never hidden twice.</summary>
    [GeneratedRegex("^(?:lan-ip|public-ip|ip6-link|ip6-public|host)-[0-9a-f]{6}$", Options, TimeoutMilliseconds)]
    internal static partial Regex AddressToken();

    /// <summary>
    /// What may be an IPv6 address in any spelling: compressed, full, with a dotted IPv4 tail or a <c>%zone</c>. Only a
    /// candidate; <see cref="Ipv6At"/> decides. Brackets and a port stay outside the match. Only hex digits, ':', '.' and
    /// '%' block an edge, so <c>cam2001:db8::1</c> is found.
    /// </summary>
    [GeneratedRegex(
        @"(?<![0-9A-Fa-f:.%])(?:[0-9A-Fa-f]{0,4}:){2,7}(?:\d{1,3}(?:\.\d{1,3}){3}|[0-9A-Fa-f]{1,4})?(?:%[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?(?![0-9A-Fa-f:])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Ipv6();

    /// <summary>
    /// A dotted IPv4 address, but not a version number: not right after "Version=", "version ", a JSON
    /// <c>"Version":"</c> or <c>"Revision":"</c>, or a "v" that starts a word (<c>v10.2.3.4</c>). Only digits and dots
    /// block an edge otherwise, so <c>cam_10.1.2.3</c> and <c>dev10.1.2.3</c> are found.
    /// </summary>
    [GeneratedRegex(
        @"(?<!(?:(?<![A-Za-z])(?i:version|revision)|Version|Revision)""?\s*[=:]?\s*""?)(?<!(?<![A-Za-z])[vV])(?<![0-9.])(?:\d{1,3}\.){3}\d{1,3}(?![0-9]|\.\d)",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Ipv4();

    /// <summary>A MAC address with colons, with dashes or in three dotted groups; only hex digits and separators block an edge.</summary>
    [GeneratedRegex(
        @"(?<![0-9A-Fa-f:.-])(?:[0-9A-Fa-f]{2}(?<sep>[:-])[0-9A-Fa-f]{2}(?:\k<sep>[0-9A-Fa-f]{2}){4}|[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4})(?![0-9A-Fa-f:-])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Mac();

    /// <summary>An email address.</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", Options, TimeoutMilliseconds)]
    internal static partial Regex Email();

    /// <summary>The user name in a home path: <c>/home/x/</c>, <c>/Users/x/</c>, <c>C:\Users\x\</c> (also JSON-escaped), in any case.</summary>
    [GeneratedRegex(@"(?<prefix>/home/|/Users/|[A-Za-z]:\\{1,2}Users\\{1,2})(?<user>[^/\\\s""'<>]+)", Options | RegexOptions.IgnoreCase, TimeoutMilliseconds)]
    internal static partial Regex HomePath();

    /// <summary>
    /// A login written before a host without a scheme (<c>admin:pw@10.0.0.5</c>), up to the last '@' of the word and
    /// never across a quote. It starts after any character a user name cannot hold (space, quote, ':', '/', brackets,
    /// '=' and so on), so a quoted login in exception text or JSON is found.
    /// </summary>
    [GeneratedRegex(@"[^\s:/@""'<>\[\]()]+:[^\s""']*@(?=[0-9A-Za-z\[])", Options, TimeoutMilliseconds)]
    internal static partial Regex Login();

    /// <summary>
    /// The host name after a masked login (<c>***@example.test</c>), so an email whose name was taken for a login
    /// (<c>to:someone@example.test</c>) keeps no domain. An address after it is left to the address patterns.
    /// </summary>
    [GeneratedRegex(@"(?<=\*\*\*@)[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}(?![A-Za-z0-9-]|\.[A-Za-z0-9])", Options, TimeoutMilliseconds)]
    internal static partial Regex MaskedLoginHost();

    /// <summary>
    /// A token the redactor wrote: a numbered one (<c>Camera 3</c>), a prefix and 6 hex characters (<c>lan-ip-0a1b2c</c>,
    /// <c>host-…</c>, <c>text-…</c>) or the <c>&lt;user&gt;</c> of a home path, also JSON-escaped. The leak scan does not
    /// take a seeded value inside one for a leak.
    /// </summary>
    internal static Regex Token() => TokenPattern;

    /// <summary>Where the redactor's tokens (<see cref="Token"/>) stand in <paramref name="text"/>, as start and end.</summary>
    internal static (int Start, int End)[] TokenSpans(string text) =>
        [.. TokenPattern.Matches(text).Select(token => (token.Index, token.Index + token.Length))];

    /// <summary>Whether the text from <paramref name="start"/> to <paramref name="end"/> lies wholly inside one of <paramref name="spans"/>.</summary>
    internal static bool Inside(IReadOnlyList<(int Start, int End)> spans, int start, int end) =>
        spans.Any(span => span.Start <= start && end <= span.End);

    /// <summary>The token prefix of a kind, as the redactor writes it before a hash.</summary>
    internal static string Prefix(SensitiveKind kind) => kind switch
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

    /// <summary>Kinds whose seeded values become <c>Camera 3</c> by creation order rather than a hash.</summary>
    internal static bool IsNumbered(SensitiveKind kind) =>
        kind is SensitiveKind.Camera or SensitiveKind.Zone or SensitiveKind.User or SensitiveKind.Person or SensitiveKind.Plate;

    /// <summary>
    /// The address an <see cref="Ipv6"/> match in <paramref name="text"/> stands for, or null. A candidate glued to a
    /// letter or '_' needs three groups or a first group of three or more digits, so code such as <c>std::vector</c> and
    /// <c>Foo::Bar</c> is no address.
    /// </summary>
    internal static IPAddress? Ipv6At(string text, Match match)
    {
        IPAddress? address = ParseAddress(match.Value);
        if (address is null)
        {
            return null;
        }

        int end = match.Index + match.Length;
        bool glued = (match.Index > 0 && IsGlue(text[match.Index - 1])) || (end < text.Length && IsGlue(text[end]));
        if (!glued)
        {
            return address;
        }

        string core = match.Value.Split('%')[0];
        string[] groups = core.Split(':');
        return groups.Count(group => group.Length > 0) >= 3 || groups[0].Length >= 3 ? address : null;
    }

    /// <summary>
    /// The leak scan's IPv6 candidates: <see cref="Ipv6"/> without its lookbehind, so an address glued to a word that ends
    /// in hex letters (<c>cafe2001:db8::1</c>) is found at its first group. <see cref="Ipv6ScanAt"/> decides.
    /// </summary>
    [GeneratedRegex(
        @"(?:[0-9A-Fa-f]{0,4}:){2,7}(?:\d{1,3}(?:\.\d{1,3}){3}|[0-9A-Fa-f]{1,4})?(?:%[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?(?![0-9A-Fa-f:])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Ipv6Scan();

    /// <summary>
    /// The leak scan's MAC candidates: only digits and separators block the start, so <c>cafe00:11:22:33:44:55</c> is
    /// found; a group is exactly two hex characters, so a match cannot start inside one.
    /// </summary>
    [GeneratedRegex(
        @"(?<![0-9:.-])(?:[0-9A-Fa-f]{2}(?<sep>[:-])[0-9A-Fa-f]{2}(?:\k<sep>[0-9A-Fa-f]{2}){4}|[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4})(?![0-9A-Fa-f:-])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex MacScan();

    /// <summary>
    /// The address an <see cref="Ipv6Scan"/> match stands for, or null. A match right after a letter or digit needs three
    /// groups, or a first group of three or more characters holding a digit, so <c>Interface::Add</c> (<c>face::Add</c>)
    /// and <c>std::vector</c> are no address.
    /// </summary>
    internal static IPAddress? Ipv6ScanAt(string text, Match match)
    {
        IPAddress? address = ParseAddress(match.Value);
        if (address is null || match.Index == 0 || !char.IsLetterOrDigit(text[match.Index - 1]))
        {
            return address;
        }

        string[] groups = match.Value.Split('%')[0].Split(':');
        bool numberedFirst = groups[0].Length >= 3 && groups[0].Any(char.IsAsciiDigit);
        return groups.Count(group => group.Length > 0) >= 3 || numberedFirst ? address : null;
    }

    private static bool IsGlue(char c) => char.IsLetter(c) || c == '_';

    /// <summary>
    /// Matches any of <paramref name="values"/> in any letter case, the longest first; null when there are none. A value
    /// that starts or ends with a letter does not match next to another letter, so "Gate" leaves "Gateway", and one that
    /// starts or ends with a digit not next to another digit; an underscore or punctuation is always an edge.
    /// </summary>
    internal static Regex? Words(IEnumerable<string> values) => Alternation(values, Word);

    /// <summary>
    /// For the leak scan, one pattern for all <paramref name="values"/>, longest first, in any letter case: a value of
    /// <paramref name="anywhereLength"/> or more characters anywhere, even inside another word (wider than
    /// <see cref="Words"/>); a shorter one with the edges of <see cref="Words"/>, so "Up" does not flag every "Update".
    /// </summary>
    internal static Regex? Scan(IEnumerable<string> values, int anywhereLength) =>
        Alternation(values, value => value.Length >= anywhereLength ? Regex.Escape(value) : Word(value));

    /// <summary>
    /// Replaces every one of <paramref name="valuesLongestFirst"/> in <paramref name="text"/>, in any letter case, with
    /// what <paramref name="replace"/> makes of the text as written. The edges are those of <see cref="Words"/>; it
    /// compares ordinally, so nothing is compiled per call. A value wholly inside one of <paramref name="skip"/> stays.
    /// </summary>
    internal static string ReplaceWords(
        string text,
        IReadOnlyList<string> valuesLongestFirst,
        Func<string, string> replace,
        IReadOnlyList<(int Start, int End)> skip)
    {
        if (valuesLongestFirst.Count == 0 || string.IsNullOrEmpty(text))
        {
            return text;
        }

        StringBuilder? result = null;
        int copied = 0;
        int i = 0;
        while (i < text.Length)
        {
            string? found = null;
            foreach (string value in valuesLongestFirst)
            {
                if (value.Length > 0
                    && text.AsSpan(i).StartsWith(value, StringComparison.OrdinalIgnoreCase)
                    && EdgeHolds(text, i - 1, value[0])
                    && EdgeHolds(text, i + value.Length, value[^1])
                    && !Inside(skip, i, i + value.Length))
                {
                    found = value;
                    break;
                }
            }

            if (found is null)
            {
                i++;
                continue;
            }

            result ??= new StringBuilder(text.Length);
            result.Append(text, copied, i - copied).Append(replace(text.Substring(i, found.Length)));
            i += found.Length;
            copied = i;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>The ways a value is written in a file: as is, URL-encoded (with %20 or +) and JSON-escaped.</summary>
    internal static string[] Forms(string value)
    {
        string encoded = Uri.EscapeDataString(value);
        return [value, encoded, encoded.Replace("%20", "+", StringComparison.Ordinal), JsonEncodedText.Encode(value).ToString()];
    }

    /// <summary>Built from the same prefixes the redactor writes, so the two cannot drift apart.</summary>
    private static Regex BuildToken()
    {
        SensitiveKind[] kinds = Enum.GetValues<SensitiveKind>();
        string numbered = string.Join('|', kinds.Where(IsNumbered).Select(kind => kind.ToString()));
        string hashed = string.Join(
            '|',
            AddressClass.Prefixes.Concat(kinds.Select(Prefix)).Distinct(StringComparer.Ordinal).OrderByDescending(prefix => prefix.Length).Select(Regex.Escape));
        return new Regex(
            $@"(?:{numbered}) \p{{N}}+(?!\p{{N}})|(?:{hashed})-[0-9a-f]{{6}}|<user>|\\u003[Cc]user\\u003[Ee]",
            Options,
            TimeSpan.FromMilliseconds(TimeoutMilliseconds));
    }

    private static string Word(string value) => Edge(value[0], before: true) + Regex.Escape(value) + Edge(value[^1], before: false);

    /// <summary>The ordinal twin of <see cref="Edge"/>: whether the character at <paramref name="at"/> may stand next to a value's end <paramref name="end"/>.</summary>
    private static bool EdgeHolds(string text, int at, char end)
    {
        if (at < 0 || at >= text.Length)
        {
            return true;
        }

        char next = text[at];
        return char.IsLetter(end) ? !char.IsLetter(next) : !char.IsDigit(end) || !char.IsNumber(next);
    }

    private static string Edge(char c, bool before) =>
        char.IsLetter(c) ? (before ? @"(?<!\p{L})" : @"(?!\p{L})")
        : char.IsDigit(c) ? (before ? @"(?<!\p{N})" : @"(?!\p{N})")
        : string.Empty;

    private static Regex? Alternation(IEnumerable<string> values, Func<string, string> alternative)
    {
        string[] alternatives = values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length)
            .Select(alternative)
            .ToArray();
        return alternatives.Length == 0
            ? null
            : new Regex($"(?:{string.Join('|', alternatives)})", Options | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(TimeoutMilliseconds));
    }

    /// <summary>
    /// Reads an address the way it is written in logs: bare, bracketed with or without a port, with a zone, or an IPv4
    /// address with a port. IPv4-mapped IPv6 addresses come back as IPv4. Null when it is not an address.
    /// </summary>
    internal static IPAddress? ParseAddress(string text)
    {
        string candidate = text.Trim();
        if (candidate.StartsWith('['))
        {
            int close = candidate.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                return null;
            }

            candidate = candidate[1..close];
        }
        else if (candidate.Count(c => c == ':') == 1 && candidate.Contains('.', StringComparison.Ordinal))
        {
            candidate = candidate[..candidate.IndexOf(':', StringComparison.Ordinal)];
        }

        int zone = candidate.IndexOf('%', StringComparison.Ordinal);
        if (zone >= 0)
        {
            candidate = candidate[..zone];
        }

        // IPAddress also takes "1", "1.2" and hex IPv4 forms; an address in a log is a dotted quad or has colons.
        bool dottedQuad = candidate.Count(c => c == '.') == 3 && candidate.All(c => char.IsAsciiDigit(c) || c == '.');
        if ((!dottedQuad && !candidate.Contains(':', StringComparison.Ordinal))
            || !IPAddress.TryParse(candidate, out IPAddress? address))
        {
            return null;
        }

        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    /// <summary>A MAC address as its 12 hex digits, so every spelling of one MAC gets one token (tokens ignore letter case).</summary>
    internal static string MacDigits(string mac) => string.Concat(mac.Where(char.IsAsciiHexDigit));
}
