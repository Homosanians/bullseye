namespace Bullseye.Control.Domain.Localization;

/// <summary>
/// The catalog layers in their order, strongest first (admin override, language pack, the shipped catalog, then
/// inline English), and the one place that decides which message a language gets. It knows layers only by
/// <see cref="ICatalogLayer.Kind"/>, so a new layer is a new registration (open/closed).
/// </summary>
public sealed class CatalogChain
{
    /// <summary>The source language: every catalog exists in it, and every other language falls back to it.</summary>
    public const string SourceLocale = "en";

    private readonly ICatalogLayer[] strongestFirst;

    public CatalogChain(IEnumerable<ICatalogLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        strongestFirst = [.. layers.OrderByDescending(layer => layer.Kind)];
    }

    /// <summary>
    /// The language a request for <paramref name="requested"/> gets: the same tag (any case), else its language without region or
    /// script (<c>pt-BR</c> to <c>pt</c>), else English. As a layer names it.
    /// </summary>
    public string Resolve(string requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        string? Known(string tag) => strongestFirst.SelectMany(layer => layer.Locales)
            .FirstOrDefault(locale => string.Equals(locale, tag, StringComparison.OrdinalIgnoreCase));

        int dash = requested.IndexOf('-', StringComparison.Ordinal);
        return Known(requested) ?? (dash > 0 ? Known(requested[..dash]) : null) ?? SourceLocale;
    }

    /// <summary>True when some layer has the namespace in English, the language every namespace starts in.</summary>
    public bool HasNamespace(string ns) => strongestFirst.Any(layer => layer.Messages(SourceLocale, ns) is not null);

    /// <summary>
    /// Every message of a namespace in one language (<see cref="Resolve"/> it first), each from the strongest layer that has it.
    /// A key no layer has in the language is left out: the client falls back to English for it.
    /// </summary>
    public IReadOnlyDictionary<string, string> Merged(string locale, string ns)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ICatalogLayer layer in strongestFirst.Reverse())
        {
            foreach ((string key, string message) in layer.Messages(locale, ns) ?? EmptyMessages)
            {
                merged[key] = message;
            }
        }

        return merged;
    }

    /// <summary>
    /// The ICU message for a key: in the resolved language from the strongest layer that has it, else in English the same way;
    /// null when no layer has it (the caller then uses <see cref="LocalizedText.En"/>).
    /// </summary>
    public string? Pattern(string locale, string ns, string key)
    {
        string resolved = Resolve(locale);
        foreach (string language in resolved == SourceLocale ? [SourceLocale] : new[] { resolved, SourceLocale })
        {
            foreach (ICatalogLayer layer in strongestFirst)
            {
                if (layer.Messages(language, ns) is { } messages && messages.TryGetValue(key, out string? message))
                {
                    return message;
                }
            }
        }

        return null;
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyMessages = new Dictionary<string, string>(StringComparer.Ordinal);
}
