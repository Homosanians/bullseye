using System.Net;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Checks a redacted file again: every seeded value (case-folded, URL-encoded, JSON-escaped) and leftover IP, MAC and
/// email patterns. A value that is one of the template words cannot be told from the log's own words and is not scanned.
/// </summary>
public static class LeakScan
{
    /// <summary>The leaks in <paramref name="text"/>, by rule and offset.</summary>
    public static IReadOnlyList<Leak> Find(string text, RedactionSeed seed, IEnumerable<string> templateWords)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(seed);
        var words = new HashSet<string>(templateWords, StringComparer.OrdinalIgnoreCase);
        var leaks = new List<Leak>();
        try
        {
            foreach (SeededValue value in Scannable(seed, words))
            {
                // Anywhere in any letter case: wider than the redactor's word edges, so what it would miss is caught here,
                // at the price of a file left out now and then for a name inside another word.
                Regex? forms = TextPatterns.Anywhere(TextPatterns.Forms(value.Value));
                if (forms is null)
                {
                    continue;
                }

                string rule = "seed-" + value.Kind.ToString().ToUpperInvariant();
                leaks.AddRange(forms.Matches(text).Select(match => new Leak(rule, match.Index)));
            }

            leaks.AddRange(Addresses(text, TextPatterns.Ipv6(), "ipv6"));
            leaks.AddRange(Addresses(text, TextPatterns.Ipv4(), "ipv4"));
            leaks.AddRange(TextPatterns.Mac().Matches(text).Select(match => new Leak("mac", match.Index)));
            leaks.AddRange(TextPatterns.Email().Matches(text).Select(match => new Leak("email", match.Index)));
        }
        catch (RegexMatchTimeoutException)
        {
            // A text that cannot be checked in time counts as a leak.
            leaks.Add(new Leak("timeout", 0));
        }

        return [.. leaks.OrderBy(leak => leak.Offset)];
    }

    /// <summary>How many seeded values are template words and so cannot be scanned for.</summary>
    public static int Unscannable(RedactionSeed seed, IEnumerable<string> templateWords)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var words = new HashSet<string>(templateWords, StringComparer.OrdinalIgnoreCase);
        return seed.Values.Count(value => !string.IsNullOrWhiteSpace(value.Value) && words.Contains(value.Value.Trim()));
    }

    private static IEnumerable<SeededValue> Scannable(RedactionSeed seed, HashSet<string> words) =>
        seed.Values.Where(value => !string.IsNullOrWhiteSpace(value.Value) && !words.Contains(value.Value.Trim()));

    /// <summary>Addresses a redactor would have hidden: loopback and unspecified ones are not leaks.</summary>
    private static IEnumerable<Leak> Addresses(string text, Regex pattern, string rule) =>
        pattern.Matches(text)
            .Where(match => TextPatterns.ParseAddress(match.Value) is IPAddress address && AddressClass.Prefix(address) is not null)
            .Select(match => new Leak(rule, match.Index));
}

/// <summary>A leak: the rule that found it and where; never the value.</summary>
public sealed record Leak(string Rule, int Offset);
