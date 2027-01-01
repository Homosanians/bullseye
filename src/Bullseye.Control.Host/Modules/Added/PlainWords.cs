using System.Globalization;
using System.Text;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// What a program Bullseye does not know may have a person read. Stricter than the rule for a camera's name, which a person types and a
/// camera may bring: here nothing may look like another text, or like none.
/// </summary>
internal static class PlainWords
{
    /// <summary>
    /// The characters no category tells of: they show nothing, or look blank. Fillers of Hangul, Khmer and Mongolian, the combining grapheme
    /// joiner, the variation selectors, the blank Braille pattern and the blank note head. The rest of the plane of tags is unassigned.
    /// </summary>
    private static readonly (int From, int To)[] Blank =
    [
        (0x034F, 0x034F), (0x115F, 0x1160), (0x17B4, 0x17B5), (0x180B, 0x180F), (0x2800, 0x2800), (0x3164, 0x3164), (0xFE00, 0xFE0F),
        (0xFFA0, 0xFFA0), (0x1D159, 0x1D159), (0xE0000, 0xE0FFF),
    ];

    /// <summary>True for a name as it may be shown: no markup, nothing hidden, no space at either end, and something to see.</summary>
    public static bool IsName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().Length == text.Length && text.EnumerateRunes().All(IsPlain) && text.EnumerateRunes().Any(StandsAlone);
    }

    /// <summary>
    /// The text with every character a name may not have replaced, cut to <paramref name="most"/> UTF-16 units with an ellipsis: for showing what a
    /// program wrote where it went wrong.
    /// </summary>
    public static string Shown(string text, int most)
    {
        ArgumentNullException.ThrowIfNull(text);
        var shown = new StringBuilder(Math.Min(text.Length, most));
        foreach (Rune letter in text.EnumerateRunes())
        {
            Rune kept = IsPlain(letter) ? letter : Rune.ReplacementChar;
            if (shown.Length + kept.Utf16SequenceLength > most)
            {
                // Room for the ellipsis, without leaving half a character.
                shown.Length -= char.IsLowSurrogate(shown[^1]) ? 2 : 1;
                return shown.Append('…').ToString();
            }

            shown.Append(kept);
        }

        return shown.ToString();
    }

    private static bool IsPlain(Rune letter) =>
        letter.Value is not ('<' or '>')
        && Rune.GetUnicodeCategory(letter) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
        && !Array.Exists(Blank, range => letter.Value >= range.From && letter.Value <= range.To);

    /// <summary>True for a character seen on its own: no space, and no mark that needs a letter to sit on.</summary>
    private static bool StandsAlone(Rune letter) =>
        Rune.GetUnicodeCategory(letter) is not (UnicodeCategory.SpaceSeparator or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
}
