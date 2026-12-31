namespace Bullseye.Control.Domain.Tier2;

/// <summary>One text an identity on a list is known by: the list, the identity and the entry as stored (a <c>?</c> kept).</summary>
public sealed record ListEntry(string ListId, string IdentityId, string Text);

/// <summary>A list a read matched, and the identity on it whose text matched.</summary>
public sealed record ListMatch(string ListId, string IdentityId);

/// <summary>
/// Which lists a module's read is on: a list whose identity has a text matching the read on the folded forms
/// (<see cref="EnrichmentText.Matches"/>: folded equality, an entry's <c>?</c> one character), never by an edit distance. Pure.
/// </summary>
public static class ListMatcher
{
    /// <summary>
    /// The known identity a read's text is, by the same rule, on a list or not: the first of them, in the order each is first named in
    /// <paramref name="known"/>, one of whose texts matches; null for none.
    /// </summary>
    public static string? Known(string? text, IEnumerable<(string IdentityId, string Text)> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return string.IsNullOrEmpty(text)
            ? null
            : known.GroupBy(entry => entry.IdentityId, StringComparer.Ordinal).FirstOrDefault(one => one.Any(entry => EnrichmentText.Matches(entry.Text, text)))?.Key;
    }

    /// <summary>The lists the read is on, each once with its first matching identity, in the order of <paramref name="entries"/>.</summary>
    public static IReadOnlyList<ListMatch> Match(string? text, IEnumerable<ListEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var matched = new List<ListMatch>();
        foreach (ListEntry entry in entries)
        {
            if (!matched.Any(match => match.ListId == entry.ListId) && EnrichmentText.Matches(entry.Text, text))
            {
                matched.Add(new ListMatch(entry.ListId, entry.IdentityId));
            }
        }

        return matched;
    }
}
