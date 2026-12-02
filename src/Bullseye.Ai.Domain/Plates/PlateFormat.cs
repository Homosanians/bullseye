namespace Bullseye.Ai.Domain.Plates;

/// <summary>Where a format's plate puts a separate region box: none, or right of the main line (a Russian plate's).</summary>
public enum PlateRegionBox
{
    None,
    Right,
}

/// <summary>
/// A format's layout: its lines (1 or 2), its width over its height, and where a separate region box sits. The fixed-slot reader sees one
/// stretched picture and reports no lines or boxes, and the detector's box of a skewed plate is far from its nominal shape (the reader comparison:
/// median 2.3 against 4.6 for a Russian plate), so the decoder does not use the layout yet: it is data for a layout-aware reader.
/// </summary>
public sealed record PlateLayout(int Lines, double Aspect, PlateRegionBox RegionBox);

/// <summary>One position of a field: the characters it allows, and whether it may be left out.</summary>
public sealed record PlatePosition(string Characters, bool Optional);

/// <summary>A field of a format (the main part, the region): its positions in order.</summary>
public sealed record PlateField(string Name, IReadOnlyList<PlatePosition> Positions);

/// <summary>
/// One plate format (a format is data, not code), as <c>plate-formats.json</c> states it or an admin defines it
/// (<c>plates.own_formats</c>): a country's kind of plate, its script, its fields' allowed characters per position, its
/// layout, and its fold, the reader's characters that stand for one of its own (a Cyrillic А read for a Latin A). The sets are written as
/// the reader writes them: a letter with a Latin twin in its script (<see cref="Script"/>) as the twin, one without as itself (Ө, さ), which
/// only a reader of that script can read (<see cref="Unreadable"/>). <see cref="Templates"/> are its fields put together with every choice
/// of its optional positions. An own format has its <see cref="Name"/>, an empty <see cref="Country"/> when the admin gave none, and the
/// kind <c>own</c>.
/// </summary>
public sealed record PlateFormat(
    string Id,
    string Country,
    string Kind,
    bool EnabledByDefault,
    PlateLayout Layout,
    IReadOnlyList<PlateField> Fields,
    IReadOnlyDictionary<char, char> Fold)
{
    /// <summary>The id stored on a read that fits no enabled format.</summary>
    public const string Unknown = "unknown";

    /// <summary>The kind of an admin's own format.</summary>
    public const string OwnKind = "own";

    /// <summary>The script its letters are in (<c>latin</c>, <c>cyrillic</c>, <c>greek</c>, <c>kana</c>, <c>other</c>).</summary>
    public string Script { get; init; } = "latin";

    /// <summary>The part of its country it is for (ISO 3166-2, <c>US-NY</c>), when the country has no one format.</summary>
    public string? Subdivision { get; init; }

    /// <summary>Where the format is stated, so it can be checked: a regulation's name or a public page's address. Null for an own format.</summary>
    public string? Source { get; init; }

    /// <summary>
    /// Letters the country prints that this reader cannot give and the format leaves out of its sets (German Ä, Ö, Ü): a plate with one
    /// fits no format with this reader and is kept as unknown format. Empty when none.
    /// </summary>
    public string LettersLeftOut { get; init; } = string.Empty;

    /// <summary>
    /// Whether the country's longest forms are left out: longer than the reader's slots (<see cref="PlateMask.MaxPositions"/>), they could
    /// never fit, so the format stops at what the reader can read and says so (India's three-letter series).
    /// </summary>
    public bool FormsLeftOut { get; init; }

    /// <summary>An own format's name, as its admin gave it; null for one of the file's.</summary>
    public string? Name { get; init; }

    /// <summary>Every whole plate the format allows, as its positions' character sets in order, shortest first.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Templates { get; } = Expand(Fields);

    /// <summary>
    /// Whether some whole plate of the format can be digits only: every position of one of its <see cref="Templates"/> allows a digit. A
    /// read with no letter is junk unless an enabled format allows this (<see cref="PlateTier2Family.Plausible"/>); Russia's car format
    /// does not.
    /// </summary>
    public bool AllowsDigitsOnly => Templates.Any(template => template.All(set => set.Any(char.IsAsciiDigit)));

    /// <summary>The character a reader's <paramref name="character"/> stands for in this format: its fold, else itself.</summary>
    public char Folded(char character) => Fold.TryGetValue(character, out char to) ? to : character;

    /// <summary>
    /// The format's characters a reader of <paramref name="alphabet"/> can never give, directly or by the fold, in the sets' order: a
    /// format with any is not decoded with that reader (it needs a reader of its script), and says which letters it lacks.
    /// </summary>
    public string Unreadable(string alphabet)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        var reachable = new HashSet<char>(alphabet.Select(Folded));
        return string.Concat(Fields.SelectMany(field => field.Positions).SelectMany(position => position.Characters).Distinct().Where(character => !reachable.Contains(character)));
    }

    /// <summary>Whether <paramref name="text"/> is one of the plates the format allows, as written (no fold).</summary>
    public bool Fits(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Templates.Any(template => template.Count == text.Length && template.Select((set, i) => set.Contains(text[i], StringComparison.Ordinal)).All(fits => fits));
    }

    private static IReadOnlyList<IReadOnlyList<string>> Expand(IReadOnlyList<PlateField> fields)
    {
        List<List<string>> templates = [[]];
        foreach (PlatePosition position in fields.SelectMany(field => field.Positions))
        {
            List<List<string>> next = [.. templates.Select(template => new List<string>(template) { position.Characters })];
            if (position.Optional)
            {
                next.AddRange(templates);
            }

            templates = next;
        }

        return [.. templates.DistinctBy(template => string.Join('\u0001', template)).OrderBy(template => template.Count)];
    }
}
