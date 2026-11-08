namespace Bullseye.Control.Domain.Localization;

/// <summary>
/// Text the UI shows, kept as what it means rather than as words in one language (record truth, adapt at display).
/// <see cref="Ns"/> and <see cref="Key"/> name an ICU message in <c>locales/&lt;lang&gt;/&lt;ns&gt;.json</c>, <see cref="Args"/> fill it,
/// and <see cref="En"/> is the English message itself, so a client or a log that has no catalog still reads a sentence and never a
/// key. It is stored and sent as is; each viewer's language is applied when it is drawn (the web app) or sent (<see cref="ILocalizer"/>).
/// </summary>
/// <param name="Ns">The namespace: <c>core</c>, a screen's, or a module's id.</param>
/// <param name="Key">The message's key in the namespace, dotted (<c>signIn.refused</c>).</param>
/// <param name="Args">The ICU arguments by name: strings and numbers.</param>
/// <param name="En">The English ICU message, the same as the English catalog's.</param>
public sealed record LocalizedText(string Ns, string Key, IReadOnlyDictionary<string, object?> Args, string En)
{
    private static readonly IReadOnlyDictionary<string, object?> NoArgs = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>A text with these arguments, or none.</summary>
    public static LocalizedText Of(string ns, string key, string en, IReadOnlyDictionary<string, object?>? args = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ns);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(en);
        return new LocalizedText(ns, key, args ?? NoArgs, en);
    }
}
