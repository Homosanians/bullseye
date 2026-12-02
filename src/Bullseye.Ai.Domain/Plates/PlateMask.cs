namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// An own format's mask (an admin may enter any format), one simple syntax the settings page documents:
/// <list type="bullet">
/// <item>a capital letter, <c>A</c> to <c>Z</c>: one character of the format's set of that name;</item>
/// <item><c>9</c>: one digit, 0 to 9;</item>
/// <item><c>?</c> right after a position: that position may be left out;</item>
/// <item>a space, <c>-</c>, <c>.</c> or <c>/</c>: a separator, as the plate prints it; never read, never stored.</item>
/// </list>
/// So <c>L 999 LL</c> is a letter of L, three digits and two letters of L, and <c>99 9?</c> two or three digits. Anything else is refused.
/// The control host's validator checks the same syntax when the setting is saved (a test runs both on the same masks). Pure.
/// </summary>
public static class PlateMask
{
    /// <summary>The digit position.</summary>
    public const char Digit = '9';

    /// <summary>After a position: it may be left out.</summary>
    public const char Optional = '?';

    /// <summary>The separators a mask may show.</summary>
    public const string Separators = " -./";

    /// <summary>The most positions of a format, its region's included: the reader's slots (fpo-cct-xs-v2 reads 10).</summary>
    public const int MaxPositions = 10;

    /// <summary>The most optional positions of a format: each doubles its templates.</summary>
    public const int MaxOptional = 4;

    private const string Digits = "0123456789";

    /// <summary>
    /// The mask's positions, its sets' characters for each; null when it is not a mask: a character outside the syntax, a set it does not
    /// have, a <c>?</c> after no position, or no position that must be there.
    /// </summary>
    public static IReadOnlyList<PlatePosition>? Positions(string mask, IReadOnlyDictionary<char, string> sets)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(sets);
        var positions = new List<PlatePosition>();
        bool afterPosition = false;
        foreach (char c in mask)
        {
            if (c == Optional)
            {
                if (!afterPosition)
                {
                    return null;
                }

                positions[^1] = positions[^1] with { Optional = true };
                afterPosition = false;
            }
            else if (c == Digit)
            {
                positions.Add(new PlatePosition(Digits, false));
                afterPosition = true;
            }
            else if (char.IsAsciiLetterUpper(c) && sets.TryGetValue(c, out string? characters) && characters.Length > 0)
            {
                positions.Add(new PlatePosition(characters, false));
                afterPosition = true;
            }
            else if (Separators.Contains(c, StringComparison.Ordinal))
            {
                afterPosition = false;
            }
            else
            {
                return null;
            }
        }

        return positions.Any(position => !position.Optional) ? positions : null;
    }

    /// <summary>
    /// A set's characters as the reader writes them: upper case, each letter with a Latin twin in its script (<paramref name="twins"/>) as
    /// the twin, separators and anything not a letter or digit dropped, each once.
    /// </summary>
    public static string Letters(string characters, IReadOnlyDictionary<char, char> twins)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(twins);
        return string.Concat(characters
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .Select(c => twins.TryGetValue(c, out char twin) ? twin : c)
            .Distinct());
    }
}
