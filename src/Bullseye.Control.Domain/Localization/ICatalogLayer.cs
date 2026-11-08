namespace Bullseye.Control.Domain.Localization;

/// <summary>
/// Where a layer of messages comes from, weakest first. Inline English (<see cref="LocalizedText.En"/>) is below them
/// all. Only <see cref="Shipped"/> exists today; the others are the extension points a language pack and an admin's own wording
/// plug into, each a new <see cref="ICatalogLayer"/>, with no change to <see cref="CatalogChain"/>.
/// </summary>
public enum CatalogLayerKind
{
    /// <summary>The catalogs shipped with the box: the core's <c>locales/</c>, and later each module's own.</summary>
    Shipped = 0,

    /// <summary>A language pack downloaded from the mirror, for a module whose author does not take translations.</summary>
    LanguagePack = 1,

    /// <summary>An admin's own wording for a message on this box.</summary>
    AdminOverride = 2,
}

/// <summary>One layer of ICU messages, by language and namespace.</summary>
public interface ICatalogLayer
{
    /// <summary>Its place in the order: a stronger kind wins for the same language, namespace and key.</summary>
    CatalogLayerKind Kind { get; }

    /// <summary>The languages it has any catalog for, as BCP 47 tags (<c>en</c>, <c>pt-BR</c>).</summary>
    IReadOnlyCollection<string> Locales { get; }

    /// <summary>One namespace in one language, as dotted keys to ICU messages; null when it has none.</summary>
    IReadOnlyDictionary<string, string>? Messages(string locale, string ns);
}
