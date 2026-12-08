namespace Bullseye.Diagnostics.Redaction;

/// <summary>
/// Checks a redacted file again: every seeded value (case-folded, URL-encoded, JSON-escaped) and leftover IP, MAC and
/// email patterns. A value that is one of the template words cannot be told from the log's own words and is not scanned.
/// </summary>
public static class LeakScan
{
    /// <summary>The leaks in <paramref name="text"/>, by rule and offset.</summary>
    public static IReadOnlyList<Leak> Find(string text, RedactionSeed seed, IEnumerable<string> templateWords) =>
        throw new NotImplementedException();

    /// <summary>How many seeded values are template words and so cannot be scanned for.</summary>
    public static int Unscannable(RedactionSeed seed, IEnumerable<string> templateWords) => throw new NotImplementedException();
}

/// <summary>A leak: the rule that found it and where; never the value.</summary>
public sealed record Leak(string Rule, int Offset);
