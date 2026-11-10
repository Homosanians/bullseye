namespace Bullseye.Ai.Domain.Plates;

/// <summary>Where a format's plate puts a separate region box: none, or right of the main line (a Russian plate's).</summary>
public enum PlateRegionBox
{
    None,
    Right,
}

/// <summary>
/// A format's layout: its lines (1 or 2), its width over its height, and where a separate region box sits. The fixed-slot reader sees one
/// stretched picture and reports no lines or boxes, and the detector's box of a skewed plate is far from its nominal shape (the spike:
/// median 2.3 against 4.6 for a Russian plate), so the decoder does not use the layout yet: it is data for a layout-aware reader.
/// </summary>
public sealed record PlateLayout(int Lines, double Aspect, PlateRegionBox RegionBox);

/// <summary>One position of a field: the characters it allows, and whether it may be left out.</summary>
public sealed record PlatePosition(string Characters, bool Optional);

/// <summary>A field of a format (the main part, the region): its positions in order.</summary>
public sealed record PlateField(string Name, IReadOnlyList<PlatePosition> Positions);

/// <summary>
/// One plate format (a format is data, not code), as <c>plate-formats.json</c> states it: a country's kind of plate,
/// its fields' allowed characters per position, its layout, and its fold, the reader's characters that stand for one of its own (a
/// Cyrillic А read for a Latin A). <see cref="Templates"/> are its fields put together with every choice of its optional positions.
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

    /// <summary>Every whole plate the format allows, as its positions' character sets in order, shortest first.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Templates { get; } = Expand(Fields);

    /// <summary>The character a reader's <paramref name="character"/> stands for in this format: its fold, else itself.</summary>
    public char Folded(char character) => Fold.TryGetValue(character, out char to) ? to : character;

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
