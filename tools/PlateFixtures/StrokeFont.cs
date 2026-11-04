namespace Bullseye.Tools.PlateFixtures;

/// <summary>
/// A stroke font for 0 to 9 and A to Z, defined here so that no font file (and no font licence) is involved and every
/// platform draws the same glyphs. A glyph is a set of polylines on a 4 x 8 cell, y downward. It is plainly not any
/// jurisdiction's plate typeface.
/// </summary>
public static class StrokeFont
{
    public const double CellWidth = 4;
    public const double CellHeight = 8;

    public const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static readonly double[] RoundO = [0, 2, 1, 0, 3, 0, 4, 2, 4, 6, 3, 8, 1, 8, 0, 6, 0, 2];
    private static readonly double[] Bowl = [0, 8, 0, 0, 3, 0, 4, 1, 4, 3.5, 3, 4.5, 0, 4.5];

    private static readonly Dictionary<char, double[][]> Glyphs = new()
    {
        ['0'] = [[0.5, 1, 1.5, 0, 2.5, 0, 3.5, 1, 3.5, 7, 2.5, 8, 1.5, 8, 0.5, 7, 0.5, 1]],
        ['1'] = [[1, 2, 2.5, 0, 2.5, 8]],
        ['2'] = [[0, 1, 1, 0, 3, 0, 4, 1, 4, 3, 0, 8, 4, 8]],
        ['3'] = [[0, 0, 4, 0, 2, 3.5, 3, 3.5, 4, 4.5, 4, 7, 3, 8, 1, 8, 0, 7]],
        ['4'] = [[3, 8, 3, 0, 0, 5.5, 4, 5.5]],
        ['5'] = [[4, 0, 0, 0, 0, 3.5, 3, 3.5, 4, 4.5, 4, 7, 3, 8, 0, 8]],
        ['6'] = [[3.5, 0, 1, 0, 0, 1.5, 0, 7, 1, 8, 3, 8, 4, 7, 4, 5, 3, 4, 0, 4]],
        ['7'] = [[0, 0, 4, 0, 1.5, 8]],
        ['8'] = [[1, 3.8, 0, 2.8, 0, 1, 1, 0, 3, 0, 4, 1, 4, 2.8, 3, 3.8, 1, 3.8, 0, 4.8, 0, 7, 1, 8, 3, 8, 4, 7, 4, 4.8, 3, 3.8]],
        ['9'] = [[0.5, 8, 3, 8, 4, 6.5, 4, 1, 3, 0, 1, 0, 0, 1, 0, 3, 1, 4, 4, 4]],
        ['A'] = [[0, 8, 2, 0, 4, 8], [0.75, 5, 3.25, 5]],
        ['B'] = [[0, 0, 0, 8, 3, 8, 4, 7, 4, 5, 3, 4, 0, 4], [0, 0, 3, 0, 3.8, 0.8, 3.8, 3.2, 3, 4]],
        ['C'] = [[4, 1, 3, 0, 1, 0, 0, 1, 0, 7, 1, 8, 3, 8, 4, 7]],
        ['D'] = [[0, 0, 0, 8, 2.5, 8, 4, 6.5, 4, 1.5, 2.5, 0, 0, 0]],
        ['E'] = [[4, 0, 0, 0, 0, 8, 4, 8], [0, 4, 3, 4]],
        ['F'] = [[4, 0, 0, 0, 0, 8], [0, 4, 3, 4]],
        ['G'] = [[4, 1, 3, 0, 1, 0, 0, 1, 0, 7, 1, 8, 3, 8, 4, 7, 4, 4.5, 2, 4.5]],
        ['H'] = [[0, 0, 0, 8], [4, 0, 4, 8], [0, 4, 4, 4]],
        ['I'] = [[2, 0, 2, 8], [1, 0, 3, 0], [1, 8, 3, 8]],
        ['J'] = [[4, 0, 4, 7, 3, 8, 1, 8, 0, 7, 0, 6]],
        ['K'] = [[0, 0, 0, 8], [4, 0, 0, 5], [1.3, 3.7, 4, 8]],
        ['L'] = [[0, 0, 0, 8, 4, 8]],
        ['M'] = [[0, 8, 0, 0, 2, 4.5, 4, 0, 4, 8]],
        ['N'] = [[0, 8, 0, 0, 4, 8, 4, 0]],
        ['O'] = [RoundO],
        ['P'] = [Bowl],
        ['Q'] = [RoundO, [2.5, 6, 4.3, 8.3]],
        ['R'] = [Bowl, [2, 4.5, 4, 8]],
        ['S'] = [[4, 1, 3, 0, 1, 0, 0, 1, 0, 3, 1, 4, 3, 4, 4, 5, 4, 7, 3, 8, 1, 8, 0, 7]],
        ['T'] = [[0, 0, 4, 0], [2, 0, 2, 8]],
        ['U'] = [[0, 0, 0, 7, 1, 8, 3, 8, 4, 7, 4, 0]],
        ['V'] = [[0, 0, 2, 8, 4, 0]],
        ['W'] = [[0, 0, 1, 8, 2, 3, 3, 8, 4, 0]],
        ['X'] = [[0, 0, 4, 8], [4, 0, 0, 8]],
        ['Y'] = [[0, 0, 2, 4, 4, 0], [2, 4, 2, 8]],
        ['Z'] = [[0, 0, 4, 0, 0, 8, 4, 8]],
    };

    /// <summary>The polylines of one glyph (x, y pairs on the 4 x 8 cell). A space has none.</summary>
    public static IReadOnlyList<double[]> Strokes(char c) =>
        c == ' ' ? [] : Glyphs.TryGetValue(c, out double[][]? strokes) ? strokes
            : throw new ArgumentOutOfRangeException(nameof(c), c, "The stroke font has 0 to 9, A to Z and the space.");
}
