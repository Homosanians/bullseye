namespace Bullseye.Control.Domain.Modules.Added;

/// <summary>A module's own words for one thing, by language tag (<c>en</c>, <c>de-AT</c>). English is always among them.</summary>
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
}
