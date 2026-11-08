using System.Globalization;
using Bullseye.Control.Domain.Localization;
using Jeffijoe.MessageFormat;

namespace Bullseye.Control.Host.Localization;

/// <summary>
/// <see cref="ILocalizer"/> over MessageFormat.NET, which reads the same ICU messages the web app's i18next-icu does. The message
/// comes from <see cref="CatalogChain"/>; a translation that fails to format (a broken message, a missing argument) gives English,
/// and English that fails gives <see cref="LocalizedText.En"/> as written, so a user is never shown an error or a key.
/// </summary>
public sealed class MessageFormatLocalizer(CatalogChain catalogs) : ILocalizer
{
    private readonly MessageFormatter formatter = new(useCache: true, culture: CultureInfo.InvariantCulture, customValueFormatter: null);

    // The library does not say its formatter is safe across threads; texts are few, a lock costs nothing here.
    private readonly Lock gate = new();

    public string Render(LocalizedText text, string locale)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(locale);
        string resolved = catalogs.Resolve(locale);
        string? pattern = catalogs.Pattern(resolved, text.Ns, text.Key);
        if (pattern is not null && TryFormat(pattern, text.Args, resolved, out string? rendered))
        {
            return rendered;
        }

        string? english = catalogs.Pattern(CatalogChain.SourceLocale, text.Ns, text.Key);
        if (english is not null && TryFormat(english, text.Args, CatalogChain.SourceLocale, out rendered))
        {
            return rendered;
        }

        return TryFormat(text.En, text.Args, CatalogChain.SourceLocale, out rendered) ? rendered : text.En;
    }

    private bool TryFormat(string pattern, IReadOnlyDictionary<string, object?> args, string locale, out string rendered)
    {
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.InvariantCulture;
        }

        try
        {
            lock (gate)
            {
                rendered = formatter.FormatMessage(pattern, args, culture);
            }

            return true;
        }
        catch (Exception error) when (error is MessageFormatterException or FormatException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            rendered = string.Empty;
            return false;
        }
    }
}
