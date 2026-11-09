namespace Bullseye.Control.Domain.Tier2;

/// <summary>One text an identity on a list is known by: the list, the identity and the entry as stored (a <c>?</c> kept).</summary>
public sealed record ListEntry(string ListId, string IdentityId, string Text);

/// <summary>A list a read matched, and the identity on it whose text matched.</summary>
public sealed record ListMatch(string ListId, string IdentityId);

/// <summary>
/// Which lists a module's read is on (1f Task 14, Q4): a list whose identity has a text matching the read on the folded forms
/// (<see cref="EnrichmentText.Matches"/>: folded equality, an entry's <c>?</c> one character), never by an edit distance. Pure.
/// </summary>
public static class ListMatcher
{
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
