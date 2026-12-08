using System.Net;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Checks a redacted file again: every seeded value (case-folded, URL-encoded, JSON-escaped) and leftover IP, MAC and
/// email patterns. Built once per bundle. A seeded value that is one common word cannot be told from the log's own words
/// and is not scanned for (<see cref="Unscannable"/>).
/// </summary>
public sealed class LeakScan
{
    /// <summary>The shortest written form of a seeded value that is looked for inside other words.</summary>
    private const int AnywhereLength = 4;

    /// <summary>All seeded forms in one pattern; null when nothing is seeded.</summary>
    private readonly Regex? seeded;

    /// <summary>The rule a seeded form is reported under (<c>seed-CAMERA</c>), by the form in any letter case.</summary>
    private readonly Dictionary<string, string> seededRules = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Builds the scan for one bundle's <paramref name="seed"/> and the same common words the redactor had.</summary>
    public LeakScan(RedactionSeed seed, IEnumerable<string> commonWords)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(commonWords);
        var common = new HashSet<string>(commonWords, StringComparer.OrdinalIgnoreCase);
        foreach (SeededValue value in seed.Values)
        {
            if (string.IsNullOrWhiteSpace(value.Value))
            {
                continue;
            }

            if (common.Contains(value.Value.Trim()))
            {
                Unscannable++;
                continue;
            }

            string rule = "seed-" + value.Kind.ToString().ToUpperInvariant();
            foreach (string form in TextPatterns.Forms(value.Value))
            {
                seededRules.TryAdd(form, rule);
            }
        }

        // A form of AnywhereLength or more characters is found anywhere, in any letter case: wider than the redactor's
        // edges, at the price of a file left out now and then for a name inside another word.
        seeded = TextPatterns.Scan(seededRules.Keys, AnywhereLength);
    }

    /// <summary>How many seeded values are common words and so cannot be scanned for.</summary>
    public int Unscannable { get; }

    /// <summary>
    /// The leaks in <paramref name="text"/>, by rule and offset in the whole text. It is scanned line by line, so a
    /// line that cannot be checked in time counts as a leak (<c>timeout</c>) without stopping the scan of the others.
    /// </summary>
    public IReadOnlyList<Leak> Find(string text, IReadOnlySet<string> emittedTokens)
    {
        ArgumentNullException.ThrowIfNull(emittedTokens);
        return Find(text);
    }

    public IReadOnlyList<Leak> Find(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var leaks = new List<Leak>();
        int start = 0;
        while (start <= text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0)
            {
                end = text.Length;
            }

            FindInLine(text[start..end], start, leaks);
            start = end + 1;
        }

        return [.. leaks.OrderBy(leak => leak.Offset)];
    }

    private void FindInLine(string line, int offset, List<Leak> leaks)
    {
        try
        {
            if (seeded is not null)
            {
                FindSeeded(line, offset, leaks);
            }

            // The scan's own IPv6 and MAC patterns start inside words the redactor's do not, so it is wider than the redactor.
            leaks.AddRange(Addresses(TextPatterns.Ipv6Scan(), line, offset, match => TextPatterns.Ipv6ScanAt(line, match), "ipv6"));
            leaks.AddRange(Addresses(TextPatterns.Ipv4(), line, offset, match => TextPatterns.ParseAddress(match.Value), "ipv4"));
            leaks.AddRange(TextPatterns.MacScan().Matches(line).Select(match => new Leak("mac", offset + match.Index)));
            leaks.AddRange(TextPatterns.Email().Matches(line).Select(match => new Leak("email", offset + match.Index)));
        }
        catch (RegexMatchTimeoutException)
        {
            // A line that cannot be checked in time counts as a leak.
            leaks.Add(new Leak("timeout", offset));
        }
    }

    /// <summary>
    /// Seeded values in a line, except one wholly inside a redactor token: a camera called "Camera 1", or a short seed
    /// such as "lan" or "mac", is no leak inside <c>Camera 12</c> or <c>lan-ip-0a1b2c</c>.
    /// </summary>
    private void FindSeeded(string line, int offset, List<Leak> leaks)
    {
        MatchCollection matches = seeded!.Matches(line);
        if (matches.Count == 0)
        {
            return;
        }

        (int Start, int End)[] tokens = [.. TextPatterns.Token().Matches(line).Select(token => (token.Index, token.Index + token.Length))];
        var found = new HashSet<int>();
        bool skipped = false;
        foreach (Match match in matches)
        {
            if (tokens.Any(token => token.Start <= match.Index && match.Index + match.Length <= token.End))
            {
                skipped = true;
                continue;
            }

            found.Add(match.Index);
            leaks.Add(new Leak(seededRules.GetValueOrDefault(match.Value, "seed"), offset + match.Index));
        }

        if (!skipped)
        {
            return;
        }

        // A match inside a token took up text a value overlapping that token could have started in: look again with the
        // tokens blanked, keeping every offset.
        char[] blanked = line.ToCharArray();
        foreach ((int start, int end) in tokens)
        {
            Array.Fill(blanked, '\0', start, end - start);
        }

        foreach (Match match in seeded.Matches(new string(blanked)))
        {
            if (found.Add(match.Index))
            {
                leaks.Add(new Leak(seededRules.GetValueOrDefault(match.Value, "seed"), offset + match.Index));
            }
        }
    }

    /// <summary>Addresses a redactor would have hidden: loopback and unspecified ones are not leaks.</summary>
    private static IEnumerable<Leak> Addresses(Regex pattern, string line, int offset, Func<Match, IPAddress?> read, string rule) =>
        pattern.Matches(line)
            .Where(match => read(match) is IPAddress address && AddressClass.Prefix(address) is not null)
            .Select(match => new Leak(rule, offset + match.Index));
}

/// <summary>A leak: the rule that found it and where; never the value.</summary>
public sealed record Leak(string Rule, int Offset);
