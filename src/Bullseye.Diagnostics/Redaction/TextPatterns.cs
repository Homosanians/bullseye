using System.Net;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// The patterns the redactor hides and the leak scan looks for again, and the whole-word matcher both use for known
/// values. A word edge is any character that is not a letter, digit or underscore, so values that start or end with
/// punctuation (<c>[2a01::1]:554</c>, <c>/home/x</c>) match after a space.
/// </summary>
internal static partial class TextPatterns
{
    internal const int TimeoutMilliseconds = 2000;

    private const RegexOptions Options = RegexOptions.CultureInvariant;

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
    /// candidate; <see cref="ParseAddress"/> decides. Brackets and a port stay outside the match.
    /// </summary>
    [GeneratedRegex(
        @"(?<![\w:.%])(?:[0-9A-Fa-f]{0,4}:){2,7}(?:\d{1,3}(?:\.\d{1,3}){3}|[0-9A-Fa-f]{1,4})?(?:%[0-9A-Za-z_]+(?:[.-][0-9A-Za-z_]+)*)?(?![\w:])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Ipv6();

    /// <summary>A dotted IPv4 address.</summary>
    [GeneratedRegex(@"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?!\w|\.\d)", Options, TimeoutMilliseconds)]
    internal static partial Regex Ipv4();

    /// <summary>A MAC address with colons, with dashes or in three dotted groups.</summary>
    [GeneratedRegex(
        @"(?<![\w:.-])(?:[0-9A-Fa-f]{2}(?<sep>[:-])[0-9A-Fa-f]{2}(?:\k<sep>[0-9A-Fa-f]{2}){4}|[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4}\.[0-9A-Fa-f]{4})(?![\w:-])",
        Options,
        TimeoutMilliseconds)]
    internal static partial Regex Mac();

    /// <summary>An email address.</summary>
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", Options, TimeoutMilliseconds)]
    internal static partial Regex Email();

    /// <summary>The user name in a home path: <c>/home/x/</c>, <c>/Users/x/</c>, <c>C:\Users\x\</c> (also JSON-escaped), in any case.</summary>
    [GeneratedRegex(@"(?<prefix>/home/|/Users/|[A-Za-z]:\\{1,2}Users\\{1,2})(?<user>[^/\\\s""'<>]+)", Options | RegexOptions.IgnoreCase, TimeoutMilliseconds)]
    internal static partial Regex HomePath();

    /// <summary>Matches any of <paramref name="values"/> as a whole word in any letter case, the longest first; null when there are none.</summary>
    internal static Regex? Words(IEnumerable<string> values)
    {
        string[] alternatives = values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(value => value.Length)
            .Select(Regex.Escape)
            .ToArray();
        if (alternatives.Length == 0)
        {
            return null;
        }

        string pattern = $@"(?<![\p{{L}}\p{{N}}_])(?:{string.Join('|', alternatives)})(?![\p{{L}}\p{{N}}_])";
        return new Regex(pattern, Options | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(TimeoutMilliseconds));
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
