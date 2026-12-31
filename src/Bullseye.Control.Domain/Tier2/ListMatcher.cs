namespace Bullseye.Control.Domain.Tier2;

/// <summary>One text an identity on a list is known by: the list, the identity and the entry as stored (a <c>?</c> kept).</summary>
public sealed record ListEntry(string ListId, string IdentityId, string Text);

/// <summary>A list a read matched, and the identity on it whose text matched.</summary>
public sealed record ListMatch(string ListId, string IdentityId);

/// <summary>
/// Whose a module's read is, and so which lists it is on, decided once over every known thing of the module: a text matches the read on the
/// folded forms (<see cref="EnrichmentText.Matches"/>: folded equality, an entry's <c>?</c> one character), never by an edit distance. When
/// one known thing has the read's very text, the read is that one's and no other's, on whatever list the others are: a <c>?</c> only stands
/// for it. Pure.
/// </summary>
public static class ListMatcher
{
    /// <summary>
    /// The known identities the read's text may be, each once, in the order of <paramref name="known"/>: those with this very text, else all
    /// whose <c>?</c> stands for it. The read is the first one's.
    /// </summary>
    public static IReadOnlyList<string> Whose(string? text, IEnumerable<(string IdentityId, string Text)> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        (string IdentityId, string Text)[] matching = [.. known.Where(entry => EnrichmentText.Matches(entry.Text, text))];
        (string IdentityId, string Text)[] very = [.. matching.Where(entry => !EnrichmentText.HasWildcard(entry.Text))];
        return [.. (very.Length > 0 ? very : matching).Select(entry => entry.IdentityId).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The lists a read that is <paramref name="whose"/> (<see cref="Whose"/>) is on, each once with the first of them on it, in the order of
    /// <paramref name="entries"/>. Only when wildcards alone fit the read may a list hold it by another than the first: which of them it is
    /// cannot be told, and the list's owner asked for every one it stands for.
    /// </summary>
    public static IReadOnlyList<ListMatch> Match(IReadOnlyList<string> whose, IEnumerable<ListEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(whose);
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<string, int> place = whose.Select((id, at) => (id, at)).ToDictionary(each => each.id, each => each.at, StringComparer.Ordinal);
        return [.. entries.Where(entry => place.ContainsKey(entry.IdentityId)).GroupBy(entry => entry.ListId, StringComparer.Ordinal)
            .Select(list => new ListMatch(list.Key, list.MinBy(entry => place[entry.IdentityId])!.IdentityId))];
    }
}
