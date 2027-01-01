namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>A module's own words for one thing, by language tag (<c>en</c>, <c>de-AT</c>). English is always among them. Equal when they say the same in the same languages.</summary>
public sealed record ModuleWords(IReadOnlyDictionary<string, string> ByLanguage)
{
    private const string English = "en";

    /// <summary>The words for <paramref name="language"/>, else for the language it is a form of, else the English ones.</summary>
    public string In(string? language)
    {
        string tag = language ?? string.Empty;
        while (tag.Length > 0)
        {
            foreach ((string known, string words) in ByLanguage)
            {
                if (string.Equals(known, tag, StringComparison.OrdinalIgnoreCase))
                {
                    return words;
                }
            }

            tag = tag[..Math.Max(tag.LastIndexOf('-'), 0)];
        }

        return ByLanguage[English];
    }

    public bool Equals(ModuleWords? other) =>
        other is not null
        && ByLanguage.Count == other.ByLanguage.Count
        && ByLanguage.All(each => other.ByLanguage.TryGetValue(each.Key, out string? words) && string.Equals(words, each.Value, StringComparison.Ordinal));

    public override int GetHashCode()
    {
        // XOR, so the order the languages were written in does not matter.
        int hash = 0;
        foreach ((string language, string words) in ByLanguage)
        {
            hash ^= HashCode.Combine(language, words);
        }

        return hash;
    }
}
