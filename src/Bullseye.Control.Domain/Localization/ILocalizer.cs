namespace Bullseye.Control.Domain.Localization;

/// <summary>
/// Renders a <see cref="LocalizedText"/> in one language on the server: for what leaves the box as words, such as a push or an
/// e-mail in its recipient's language. The web app renders the same texts itself from the same catalogs. The server's log stays
/// English and never goes through this.
/// </summary>
public interface ILocalizer
{
    /// <summary>
    /// The text in <paramref name="locale"/>, or the nearest language there is a message in, or English. Never throws for a bad
    /// translation or a missing argument: it falls back to English, then to <see cref="LocalizedText.En"/> as written.
    /// </summary>
    string Render(LocalizedText text, string locale);
}
