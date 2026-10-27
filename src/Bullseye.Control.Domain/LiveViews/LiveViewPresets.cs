namespace Bullseye.Control.Domain.LiveViews;

public enum LiveViewLayout
{
    Auto,
    Fixed,
}

/// <summary>A grid shape. <paramref name="LargeSpan"/> is 1 for a plain grid, and the side of the large tile for a one-large preset (D3).</summary>
public sealed record LiveViewPreset(string Name, int Columns, int Rows, int LargeSpan)
{
    /// <summary>Slots on one page: Columns × Rows, less the cells the large tile covers beyond its first.</summary>
    public int SlotsPerPage { get; } = (Columns * Rows) - ((LargeSpan * LargeSpan) - 1);
}

public static class LiveViewPresets
{
    /// <summary>In the contract's order: 1x1 2x1 2x2 3x2 3x3 4x3 4x4 5x5 1+5 1+7 1+12 (D2, D3).</summary>
    public static IReadOnlyList<LiveViewPreset> All { get; } =
    [
        new("1x1", 1, 1, 1),
        new("2x1", 2, 1, 1),
        new("2x2", 2, 2, 1),
        new("3x2", 3, 2, 1),
        new("3x3", 3, 3, 1),
        new("4x3", 4, 3, 1),
        new("4x4", 4, 4, 1),
        new("5x5", 5, 5, 1),
        new("1+5", 3, 3, 2),
        new("1+7", 4, 4, 3),
        new("1+12", 4, 4, 2),
    ];

    public static bool TryGet(string name, out LiveViewPreset preset)
    {
        foreach (LiveViewPreset candidate in All)
        {
            if (string.Equals(candidate.Name, name, StringComparison.Ordinal))
            {
                preset = candidate;
                return true;
            }
        }

        preset = null!;
        return false;
    }
}
