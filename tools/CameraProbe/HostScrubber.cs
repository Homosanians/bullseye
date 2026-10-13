using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Diagnostics;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// Keeps hosts, the login and hostile characters out of what the probe prints. It works at
/// two levels, and which text goes through which is the whole design.
/// <para>
/// <b>Untrusted text</b> is every piece of text the tool did not write itself: what a
/// camera supplies (the name and hardware it announces, manufacturer, model, profile names,
/// encoder strings, fault codes and fault text, status text, the path of a stream address)
/// and what a library says about a camera (the arguments of its log lines, the messages of
/// its exceptions). Each such piece goes through <see cref="Untrusted"/> before it is put
/// into a line, and this is the one rule for it:
/// </para>
/// <list type="number">
/// <item>Characters that only look different are made plain (fullwidth forms), and characters that do not show (zero-width, direction overrides, soft hyphens) are removed.</item>
/// <item>The login is masked as <c>***</c>: the user name in any case, the password as typed, each also percent-encoded, form-encoded, XML-escaped and JSON-escaped, and the two packed for a Basic header. A match must be a whole word: it never begins or ends inside a longer run of letters and digits. Any <c>Basic</c> or <c>Digest</c> credential is masked whatever it holds.</item>
/// <item>A host of this run becomes its camera's name, <c>camera 3</c>, also by its short name. The host of any address, any IP address and any name shaped like a host name (a dotted name ending in a top-level domain or in <c>.lan</c>, <c>.local</c>, <c>.home</c> and the like) becomes <c>(address)</c>.</item>
/// <item>Everything that is not printable ASCII becomes <c>?</c>, and so does <c>|</c>: no escape sequence, no line break that would forge a line, no bar that would add a table column.</item>
/// <item>The text is cut at a cap and the cut is marked with <c>...</c>.</item>
/// </list>
/// <para>
/// Steps 2 and 3 are done with the control characters in place, so that step 4 can show
/// them, and again without them, so that one placed inside an address or the login hides
/// nothing; see <see cref="Judged"/>.
/// </para>
/// <para>
/// <b>Every line</b>, the tool's own words included, then goes through <see cref="Scrub"/>
/// in <see cref="ScrubbingWriter"/> as a last line of defence: control and format
/// characters are removed, credentials are masked, and hosts and IP addresses are replaced
/// as above. The login is not looked for at this level, on purpose: the tool's own words
/// ("camera", "user", "main", the numbers of a resolution) could be someone's user name or
/// password, and masking them would give that away.
/// </para>
/// What it cannot see: a host name that was never registered, has no dot or no known
/// ending, and stands outside an address; and a host or login a camera spells out in some
/// way of its own.
/// </summary>
public sealed partial class HostScrubber
{
    public const string Unknown = "(address)";

    /// <summary>The cap of a field: a name, a model, an encoder string.</summary>
    public const int FieldCap = 64;

    /// <summary>The cap of a sentence shown under <c>--debug-camera</c>: a fault text, an error message, an address.</summary>
    public const int DetailCap = 160;

    private const string Mask = "***";

    /// <summary>Untrusted text is cut here before anything is matched, so that a camera cannot make matching slow.</summary>
    private const int LongestUntrusted = 4096;

    /// <summary>
    /// What a dotted name must end in to be taken for a host name: the endings home and office
    /// networks and their routers use, the ones reserved for documentation and tests, and the
    /// common top-level domains. This is the one list; a name with another ending is not seen.
    /// </summary>
    private const string HostEndings =
        "lan|local|localdomain|localhost|home|house|box|me|office|work|workgroup|internal|intranet|int|private|priv|corp|company|domain|dmz|mgmt|network|wifi|wlan|router|gateway|nas|cluster|svc|"
        + "example|test|invalid|arpa|"
        + "com|net|org|edu|gov|mil|info|biz|io|dev|app|cloud|tech|online|site|xyz|top|"
        + "ru|de|uk|cn|jp|fr|nl|eu|tv|cc|ca|au|br|pl|se|fi|ch|cz|kr|tw|ua|by|kz";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private volatile Hosts _hosts = Hosts.None;
    private volatile Login _login = Login.None;

    /// <summary>From now on <paramref name="host"/>, on any port, is printed as <paramref name="label"/>.</summary>
    public void AddHost(string host, string label) => Add(host, null, label);

    /// <summary>
    /// From now on <paramref name="host"/> is printed as <paramref name="label"/>. Two cameras
    /// on one host are told apart by <paramref name="port"/>; where no port says which one is
    /// meant, both names are printed.
    /// </summary>
    public void AddHost(string host, int port, string label) => Add(host, port, label);

    /// <summary>The login to mask in untrusted text, in every spelling. An empty part is not looked for.</summary>
    public void SetLogin(string userName, string password)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        var words = new List<(string Text, bool AnyCase)>();
        words.AddRange(Spellings(userName).Select(text => (text, true)));
        words.AddRange(Spellings(password).Select(text => (text, false)));

        string packed = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{password}"));
        _login = new Login(
            [.. words.OrderByDescending(word => word.Text.Length).Select(word => WholeWord(word.Text, word.AnyCase))],
            userName.Length + password.Length == 0 ? [] : [.. new[] { packed, packed.TrimEnd('=') }.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>Cleans one piece of untrusted text by the rule in this type's remarks.</summary>
    public string Untrusted(string? text, int cap = FieldCap)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        try
        {
            // Control characters are kept while matching, as line breaks, so that they can be shown
            // as "?" afterwards. But one put inside an address or the login hides it from the
            // matching, and "192.0.?2.10" still reads as an address. So every word with a control
            // character in it is judged with and without that character first, and the whole text
            // is matched once more at the end with the control characters taken out, for a login
            // that has spaces in it.
            string plain = Plain(text.Length > LongestUntrusted ? text[..LongestUntrusted] : text, keepControls: true);
            string result = Masked(WordWithControl().Replace(plain, match => Judged(match.Value)));
            if (result.Contains('\n', StringComparison.Ordinal))
            {
                string joined = result.Replace("\n", string.Empty, StringComparison.Ordinal);
                string again = Masked(joined);
                result = string.Equals(again, joined, StringComparison.Ordinal) ? result : again;
            }

            var printable = new StringBuilder(result.Length);
            foreach (char letter in result)
            {
                char shown = letter is < ' ' or > '~' or '|' ? '?' : letter;
                if (shown != ' ' || (printable.Length > 0 && printable[^1] != ' '))
                {
                    printable.Append(shown);
                }
            }

            result = printable.ToString().TrimEnd();
            return result.Length > cap ? result[..cap] + "..." : result;
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to show nothing than something that may hold a host or a login.
            return Mask;
        }
    }

    /// <summary>Steps 2 and 3 of the rule: the login, credentials, hosts and addresses.</summary>
    private string Masked(string text)
    {
        string result = text;
        foreach (Regex word in _login.Words)
        {
            result = word.Replace(result, Mask);
        }

        result = Credentials(result);
        result = EscapedDotOrHyphen().Replace(result, match => match.Value[2] is 'E' or 'e' ? "." : "-");
        result = SecretRedactor.RedactAddress(result);
        return ReplaceHosts(result, untrusted: true);
    }

    /// <summary>
    /// One word that has control characters in it, masked. The characters may stand between
    /// two things ("host.lan" and a forged line after it) or inside one ("192.0." and "2.10"),
    /// and only the first reading keeps a word's ends where they are, only the second finds
    /// what was split. Where the readings agree the characters stay, to be shown; where only
    /// the second finds something, it is used; where they find different things, the whole
    /// word is masked.
    /// </summary>
    private string Judged(string word)
    {
        string joined = word.Replace("\n", string.Empty, StringComparison.Ordinal);
        string apart = Masked(word);
        string together = Masked(joined);
        if (string.Equals(apart, word, StringComparison.Ordinal))
        {
            return string.Equals(together, joined, StringComparison.Ordinal) ? word : together;
        }

        return string.Equals(apart.Replace("\n", string.Empty, StringComparison.Ordinal), together, StringComparison.Ordinal) ? apart : Mask;
    }

    /// <summary>The last line of defence for one whole line; see this type's remarks.</summary>
    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        try
        {
            string result = Credentials(Plain(text, keepControls: false));
            result = EscapedDotOrHyphen().Replace(result, match => match.Value[2] is 'E' or 'e' ? "." : "-");
            result = SecretRedactor.RedactAddress(result);
            return ReplaceHosts(result, untrusted: false);
        }
        catch (RegexMatchTimeoutException)
        {
            return Mask;
        }
    }

    /// <summary>
    /// Makes look-alike characters plain and removes the ones that do not show. For a whole
    /// line, control characters are removed too and what is still not ASCII becomes <c>?</c>;
    /// in untrusted text they stay for now, to be made visible as <c>?</c> at the end.
    /// </summary>
    private static string Plain(string text, bool keepControls)
    {
        bool ascii = true;
        foreach (char letter in text)
        {
            ascii &= letter is >= ' ' and <= '~';
        }

        if (ascii)
        {
            return text;
        }

        string normal;
        try
        {
            normal = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // Half a surrogate pair: not text. It becomes question marks below.
            normal = text;
        }

        var plain = new StringBuilder(normal.Length);
        foreach (char letter in normal)
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(letter))
            {
                case UnicodeCategory.Format:
                    break;
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    if (keepControls)
                    {
                        plain.Append('\n');
                    }

                    break;
                default:
                    plain.Append(keepControls || letter <= '~' ? letter : '?');
                    break;
            }
        }

        return plain.ToString();
    }

    /// <summary>Masks credentials that are recognised by their shape, whatever they hold.</summary>
    private string Credentials(string text)
    {
        string result = text;
        foreach (string packed in _login.Packed)
        {
            result = result.Replace(packed, Mask, StringComparison.Ordinal);
        }

        // "Basic authentication" is two words; "Basic dXNlcjpwYXNz" is a credential.
        result = BasicCredential().Replace(result, match =>
            PlainWord().IsMatch(match.Groups["token"].Value) ? match.Value : $"{match.Groups["word"].Value} {Mask}");
        result = DigestCredential().Replace(result, match => $"{match.Groups["word"].Value} {Mask}{match.Value[match.Value.TrimEnd().Length..]}");
        return DigestField().Replace(result, match => $"{match.Groups["name"].Value}=\"{Mask}\"");
    }

    private string ReplaceHosts(string text, bool untrusted)
    {
        // Names first and in one pass: a name put in for a host is never read again as a host,
        // which it would be when a camera's host name is a word of a name, as in "camera.example".
        Hosts hosts = _hosts;
        string named = (untrusted ? hosts.EveryName : hosts.DottedNames) is { } names
            ? names.Replace(text, match => Named(hosts, hosts.FullNames[match.Groups["name"].Value], null, match.Groups["port"]))
            : text;
        string result = AddressAuthority().Replace(named, match => InAddress(hosts, named, match));
        result = BracketedIPv6().Replace(result, match =>
            match.Groups["inner"].Value.Count(letter => letter == ':') < 2
                ? match.Value
                : Named(hosts, null, ParseAddress(match.Groups["inner"].Value), match.Groups["port"]));
        result = BareIPv6().Replace(result, match => BareIPv6(hosts, match));
        result = IPv4().Replace(result, match =>
            ParseAddress(match.Groups["ip"].Value) is { } address ? Named(hosts, null, address, match.Groups["port"]) : match.Value);
        return untrusted ? HostShaped().Replace(result, Unknown) : result;
    }

    /// <summary>The scheme and the name for the host of an address; user, host and port all go.</summary>
    private static string InAddress(Hosts hosts, string text, Match match)
    {
        // Scrubbed before: "rtsp://camera 1/..." would be read as the host "camera", which nobody registered.
        ReadOnlySpan<char> after = text.AsSpan(match.Groups["authority"].Index);
        foreach (string label in hosts.Labels)
        {
            if (after.StartsWith(label, StringComparison.Ordinal))
            {
                return match.Value;
            }
        }

        string authority = match.Groups["authority"].Value;
        string host = authority[(authority.LastIndexOf('@') + 1)..];
        int? port = null;
        int colon = host.StartsWith('[') ? host.IndexOf("]:", StringComparison.Ordinal) + 1 : host.LastIndexOf(':');
        if (colon > 0)
        {
            port = int.TryParse(host[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;
            host = host[..colon];
        }

        return match.Groups["scheme"].Value + (hosts.Resolve(host, ParseAddress(host), port)?.Label ?? Unknown);
    }

    private static string BareIPv6(Hosts hosts, Match match)
    {
        string text = match.Groups["ip"].Value;
        string tail = string.Empty;
        if (text.EndsWith(':') && !text.EndsWith("::", StringComparison.Ordinal))
        {
            // "at fe80::1:" ends a clause; the colon is not part of the address.
            tail = ":";
            text = text[..^1];
        }

        bool looksLikeOne = text.Count(letter => letter == ':') >= 2 && text.Any(char.IsAsciiHexDigit);
        return looksLikeOne && ParseAddress(text) is { } address
            ? (hosts.Resolve(null, address, null)?.Label ?? Unknown) + tail
            : match.Value;
    }

    /// <summary>The name for a host, with the port after it unless the port is what told two cameras apart.</summary>
    private static string Named(Hosts hosts, string? name, IPAddress? address, Group port)
    {
        int? number = port.Success ? int.Parse(port.Value, CultureInfo.InvariantCulture) : null;
        (string label, bool byPort) = hosts.Resolve(name, address, number) ?? (Unknown, false);
        return port.Success && !byPort ? $"{label}:{port.Value}" : label;
    }

    /// <summary>
    /// Reads an IP address in any spelling: with brackets, with a zone, IPv4 written as IPv6.
    /// Null for anything else. A run of digits is not an address here, though the platform
    /// would read one as IPv4.
    /// </summary>
    private static IPAddress? ParseAddress(string text)
    {
        string bare = text.Trim().TrimStart('[').TrimEnd(']');
        int zone = bare.IndexOf('%', StringComparison.Ordinal);
        bare = zone < 0 ? bare : bare[..zone];
        if (bare.Contains(':', StringComparison.Ordinal))
        {
            return IPAddress.TryParse(bare, out IPAddress? parsed) && parsed.AddressFamily == AddressFamily.InterNetworkV6
                ? (parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4() : parsed)
                : null;
        }

        string[] parts = bare.Split('.');
        byte[] bytes = new byte[4];
        if (parts.Length != 4)
        {
            return null;
        }

        for (int i = 0; i < 4; i++)
        {
            if (parts[i].Length is 0 or > 3 || !byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i]))
            {
                return null;
            }
        }

        return new IPAddress(bytes);
    }

    private void Add(string host, int? port, string label)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(label);
        string bare = host.Trim().TrimStart('[').TrimEnd(']');
        if (bare.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            _entries.Add(new Entry(bare, ParseAddress(bare), port, label));
            _hosts = Hosts.Of(_entries);
        }
    }

    /// <summary>Every way a secret could be written back: as it is and in the encodings of addresses, forms, XML and JSON.</summary>
    private static IEnumerable<string> Spellings(string secret)
    {
        if (secret.Length == 0)
        {
            return [];
        }

        string json = JsonSerializer.Serialize(secret)[1..^1];
        string[] spellings =
        [
            secret,
            Uri.EscapeDataString(secret),
            WebUtility.UrlEncode(secret),
            SecurityElement.Escape(secret) ?? secret,
            json,
        ];

        // Escapes are written with upper-case or lower-case hex digits; the platform writes upper.
        return spellings
            .Concat(spellings.Select(spelling => HexEscape().Replace(spelling, match => match.Value.ToLowerInvariant())))
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>Matches the text where no letter or digit continues it on a side that itself is a letter or digit.</summary>
    private static Regex WholeWord(string text, bool anyCase)
    {
        string before = char.IsAsciiLetterOrDigit(text[0]) ? "(?<![A-Za-z0-9])" : string.Empty;
        string after = char.IsAsciiLetterOrDigit(text[^1]) ? "(?![A-Za-z0-9])" : string.Empty;
        return new Regex(
            before + Regex.Escape(text) + after,
            RegexOptions.CultureInvariant | (anyCase ? RegexOptions.IgnoreCase : RegexOptions.None),
            MatchTimeout);
    }

    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]*://)(?<authority>[^/\s?#""'<>\\]+)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AddressAuthority();

    [GeneratedRegex(@"\[(?<inner>[0-9A-Za-z:.%]{2,64})\](?::(?<port>[0-9]{1,5})(?![0-9]))?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BracketedIPv6();

    [GeneratedRegex(@"(?<![0-9A-Za-z.%])(?<ip>[0-9A-Fa-f:]{2,45}(?:\.[0-9]{1,3}){0,3})(?:%[0-9A-Za-z_\-]{1,32})?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BareIPv6();

    [GeneratedRegex(@"(?<![0-9.])(?<ip>(?:[0-9]{1,3}\.){3}[0-9]{1,3})(?![0-9]|\.[0-9])(?::(?<port>[0-9]{1,5})(?![0-9]))?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex IPv4();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9.\-_@%])(?:[A-Za-z0-9](?:[A-Za-z0-9\-]{0,61}[A-Za-z0-9])?\.)+(?:" + HostEndings + @")(?![A-Za-z0-9\-]|\.[A-Za-z0-9])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        1000)]
    private static partial Regex HostShaped();

    /// <summary>A run without a space that holds a control character, which <see cref="Plain"/> has made a line break.</summary>
    [GeneratedRegex(@"[^ \n]*\n[^ ]*", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex WordWithControl();

    [GeneratedRegex("%2[EeDd]", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex EscapedDotOrHyphen();

    [GeneratedRegex(@"%[0-9A-F]{2}|\\u[0-9A-F]{4}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HexEscape();

    [GeneratedRegex(@"\b(?<word>Basic)\s+(?<token>[A-Za-z0-9+/_\-]{8,}={0,2})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex BasicCredential();

    [GeneratedRegex("^[A-Za-z]?[a-z]+$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PlainWord();

    [GeneratedRegex(@"\b(?<word>Digest)\s+(?:[A-Za-z\-]{1,32}\s*=\s*(?:""[^""]*""|[^\s,""]+)\s*,?\s*)+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex DigestCredential();

    [GeneratedRegex(@"\b(?<name>username|response|nonce|cnonce|opaque)\s*=\s*""[^""]*""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex DigestField();

    private sealed record Entry(string Host, IPAddress? Address, int? Port, string Label);

    private sealed record Login(Regex[] Words, string[] Packed)
    {
        public static Login None { get; } = new([], []);
    }

    /// <summary>The hosts of the run as they stood after the last one was added; never changed afterwards.</summary>
    /// <param name="Entries">Every host with its port and its camera's name.</param>
    /// <param name="DottedNames">Matches the host names that have a dot. Null when there is none.</param>
    /// <param name="EveryName">Matches every host name, the short names too. Null when there is none.</param>
    /// <param name="FullNames">The host a matched name stands for: itself, or the host it is the short name of.</param>
    /// <param name="Labels">Every camera name and <see cref="Unknown"/>, longest first.</param>
    private sealed record Hosts(Entry[] Entries, Regex? DottedNames, Regex? EveryName, Dictionary<string, string> FullNames, string[] Labels)
    {
        public static Hosts None { get; } = new([], null, null, [], [Unknown]);

        public static Hosts Of(IReadOnlyCollection<Entry> entries)
        {
            // Longest first, so that one name is never replaced inside a longer one.
            string[] names =
            [
                .. entries.Where(entry => entry.Address is null)
                    .Select(entry => entry.Host)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(name => name.Length)
                    .ThenBy(name => name, StringComparer.Ordinal),
            ];
            string[] dotted = [.. names.Where(name => name.Contains('.', StringComparison.Ordinal))];
            var full = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                full[name] = name;
            }

            // "cam-front" for "cam-front.lan": how people and devices call a host among themselves.
            foreach (string name in dotted)
            {
                string brief = name[..name.IndexOf('.', StringComparison.Ordinal)];
                if (brief.Length >= 3 && brief.Any(char.IsAsciiLetter))
                {
                    full.TryAdd(brief, name);
                }
            }

            // A name that a camera's name begins with, as "camera" does, is not looked for alone:
            // it would be found in the names this type puts in, and in half the sentences about cameras.
            foreach (string word in entries.Select(entry => entry.Label.Split(' ')[0]).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                full.Remove(word);
            }

            return new Hosts(
                [.. entries],
                Standalone(dotted),
                Standalone([.. full.Keys.OrderByDescending(name => name.Length).ThenBy(name => name, StringComparer.Ordinal)]),
                full,
                [.. entries.Select(entry => entry.Label).Append(Unknown).Distinct(StringComparer.Ordinal).OrderByDescending(label => label.Length)]);
        }

        /// <summary>The name for a host, and whether it was the port that picked it among several cameras on the host.</summary>
        public (string Label, bool ByPort)? Resolve(string? name, IPAddress? address, int? port)
        {
            Entry[] found =
            [
                .. Entries.Where(entry => address is not null
                    ? address.Equals(entry.Address)
                    : entry.Address is null && string.Equals(entry.Host, name, StringComparison.OrdinalIgnoreCase)),
            ];
            if (found.Length == 0)
            {
                return null;
            }

            string[] onPort = [.. found.Where(entry => port is not null && entry.Port == port).Select(entry => entry.Label).Distinct(StringComparer.Ordinal)];
            return onPort.Length == 1
                ? (onPort[0], true)
                : (string.Join('+', found.Select(entry => entry.Label).Distinct(StringComparer.Ordinal)), false);
        }

        /// <summary>
        /// Matches any of the names where it stands alone: no letter, digit, dot or hyphen
        /// continues it on either side, and a dot that ends a sentence does not continue it.
        /// A port may follow. The names are given longest first.
        /// </summary>
        private static Regex? Standalone(string[] names) => names.Length == 0
            ? null
            : new Regex(
                $@"(?<![A-Za-z0-9.\-])(?<name>{string.Join('|', names.Select(Regex.Escape))})(?![A-Za-z0-9\-]|\.[A-Za-z0-9])(?::(?<port>[0-9]{{1,5}})(?![0-9]))?",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                MatchTimeout);
    }
}

/// <summary>
/// A writer that passes every line through <see cref="HostScrubber.Scrub"/> before the line
/// reaches the writer behind it. It collects text until a line ends, because a host can
/// arrive in pieces. A line longer than <see cref="LongestLine"/> is cut and marked, so that
/// nothing can make the tool hold or match megabytes. The writer behind it belongs to the
/// caller and is not closed.
/// </summary>
public sealed class ScrubbingWriter : TextWriter
{
    public const int LongestLine = 64 * 1024;

    private const string CutMark = " [line cut]";

    /// <summary>How far back a cut looks for a space, so that it does not go through the middle of an address.</summary>
    private const int CutBack = 256;

    private readonly TextWriter _inner;
    private readonly HostScrubber _scrubber;
    private readonly Lock _gate = new();
    private readonly StringBuilder _line = new();
    private bool _cut;

    public ScrubbingWriter(TextWriter inner, HostScrubber scrubber)
        : base(CultureInfo.InvariantCulture)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(scrubber);
        _inner = inner;
        _scrubber = scrubber;
    }

    public override Encoding Encoding => _inner.Encoding;

    public override void Write(char value)
    {
        lock (_gate)
        {
            Take(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        lock (_gate)
        {
            foreach (char value in buffer.AsSpan(index, count))
            {
                Take(value);
            }
        }
    }

    public override void Write(string? value)
    {
        // One lock for the whole text: lines of two threads must not mix.
        lock (_gate)
        {
            foreach (char letter in value ?? string.Empty)
            {
                Take(letter);
            }
        }
    }

    public override void WriteLine(string? value)
    {
        lock (_gate)
        {
            Write(value);
            EndLine();
        }
    }

    public override void WriteLine()
    {
        lock (_gate)
        {
            EndLine();
        }
    }

    public override void Flush()
    {
        lock (_gate)
        {
            _inner.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_gate)
            {
                if (_line.Length > 0)
                {
                    EndLine();
                }

                _inner.Flush();
            }
        }

        base.Dispose(disposing);
    }

    private void Take(char value)
    {
        if (value == '\n')
        {
            EndLine();
        }
        else if (value == '\r' || _cut)
        {
            // A carriage return never reaches the terminal; what follows a cut is dropped up to the line's end.
        }
        else if (_line.Length >= LongestLine)
        {
            _cut = true;
        }
        else
        {
            _line.Append(value);
        }
    }

    private void EndLine()
    {
        string line = _line.ToString();
        bool cut = _cut;
        _line.Clear();
        _cut = false;
        if (cut)
        {
            // Back to the last space: an address the cut went through would no longer look like one.
            int space = line.LastIndexOf(' ', line.Length - 1, Math.Min(CutBack, line.Length));
            line = line[..(space >= 0 ? space : line.Length - Math.Min(CutBack, line.Length))];
        }

        _inner.WriteLine(_scrubber.Scrub(line) + (cut ? CutMark : string.Empty));
    }
}
