namespace Bullseye.Control.Domain.Tier2;

/// <summary>One text an identity on a list is known by: the list, the identity and the entry as stored (a <c>?</c> kept).</summary>
public sealed record ListEntry(string ListId, string IdentityId, string Text);

/// <summary>A list a read matched, and the identity on it whose text matched.</summary>
public sealed record ListMatch(string ListId, string IdentityId);

/// <summary>
/// Which lists a module's read is on: a list whose identity has a text matching the read on the folded forms
/// (<see cref="EnrichmentText.Matches"/>: folded equality, an entry's <c>?</c> one character), never by an edit distance. Of several that
/// match, one with no <c>?</c> has it, however old the others are: it is that one's text, and theirs only stand for it. Pure.
/// </summary>
public static class ListMatcher
{
    /// <summary>
    /// The known identity a read's text is, by the same rule, on a list or not: of those with a text that matches, the first in the order of
    /// <paramref name="known"/>; null for none.
    /// </summary>
    public static string? Known(string? text, IEnumerable<(string IdentityId, string Text)> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return string.IsNullOrEmpty(text)
            ? null
            : Best(text, known, entry => entry.Text).IdentityId;
    }

    /// <summary>The first entry whose text is the read's, else the first whose <c>?</c> stands for it; the default for none.</summary>
    private static T? Best<T>(string text, IEnumerable<T> entries, Func<T, string> textOf) =>
        entries.Where(entry => EnrichmentText.Matches(textOf(entry), text)).OrderBy(entry => EnrichmentText.HasWildcard(textOf(entry))).FirstOrDefault();

    /// <summary>The lists the read is on, each once with the identity on it that the read is, in the order of <paramref name="entries"/>.</summary>
    public static IReadOnlyList<ListMatch> Match(string? text, IEnumerable<ListEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return [.. entries.GroupBy(entry => entry.ListId, StringComparer.Ordinal).Select(list => Best(text, list, entry => entry.Text)).OfType<ListEntry>()
            .Select(entry => new ListMatch(entry.ListId, entry.IdentityId))];
    }
}
