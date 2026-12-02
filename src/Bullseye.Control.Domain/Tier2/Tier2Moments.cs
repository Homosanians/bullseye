using System.Buffers.Binary;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// The moments a track's second pass reads: the times its box was largest while wholly inside the picture. A
/// detail a module reads (a plate) is largest, so most legible, when the vehicle is nearest; the best frame is not that moment, since
/// its score stops growing once the box covers 5 % of the picture and halves a box at the edge, which put every moment of an arriving
/// car at a distance where its plate cannot be read. Pure.
/// </summary>
public static class Tier2Moments
{
    /// <summary>How near the picture's edge (a fraction) a box side must be to count as cut by it; the best frame's own margin.</summary>
    public const float EdgeMargin = 0.005f;

    /// <summary>The least time between two moments, so that they are not one moment read twice: the first pass's scan step.</summary>
    public static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(500);

    /// <summary>The path's version byte and the size of one box record (int32 ms, then four uint16 fractions × 65535).</summary>
    private const byte PathVersion = 1;

    private const int BoxRecord = 12;

    /// <summary>
    /// Up to <paramref name="count"/> moments of the track, largest box first: the path's records whose box is off every edge (or, with
    /// <paramref name="bottomCut"/>, off every edge but the bottom: a person nearest the camera is cut at the feet), by area,
    /// each at least <see cref="Spacing"/> from those taken, and none within <see cref="Spacing"/> of the window the first pass read
    /// already (a leaving car is largest at its start, where the first pass read and fell short). Empty when the path has no such record.
    /// </summary>
    /// <param name="boxPath">The track's box path as stored (the path codec's encoding), or null.</param>
    /// <param name="start">The track's start, which the path's milliseconds count from.</param>
    /// <param name="read">The first pass's window, when known.</param>
    /// <param name="bottomCut">A box cut at the bottom edge only counts too (<see cref="Modules.ModuleTier2.BottomCutMoments"/>).</param>
    public static IReadOnlyList<DateTimeOffset> Largest(byte[]? boxPath, DateTimeOffset start, int count, (DateTimeOffset From, DateTimeOffset To)? read = null,
        bool bottomCut = false)
    {
        if (count <= 0)
        {
            return [];
        }

        var taken = new List<DateTimeOffset>(count);
        foreach ((int ms, float area) in Boxes(boxPath).Where(box => !Unread(box, bottomCut)).Select(box => (box.Ms, Area(box))).OrderByDescending(each => each.Item2).ThenBy(each => each.Ms))
        {
            DateTimeOffset at = start.AddMilliseconds(ms);
            if (read is { } window && at > window.From - Spacing && at < window.To + Spacing)
            {
                continue;
            }

            if (taken.All(other => (at - other).Duration() >= Spacing))
            {
                taken.Add(at);
                if (taken.Count == count)
                {
                    break;
                }
            }
        }

        return taken;
    }

    /// <summary>The path's boxes, as fractions of the picture; an unknown version or an empty path reads as none, a partial last record is ignored.</summary>
    public static IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> Boxes(byte[]? boxPath)
    {
        if (boxPath is not { Length: > 0 } bytes || bytes[0] != PathVersion)
        {
            return [];
        }

        int records = (bytes.Length - 1) / BoxRecord;
        var boxes = new (int Ms, float X1, float Y1, float X2, float Y2)[records];
        for (int i = 0; i < records; i++)
        {
            ReadOnlySpan<byte> record = bytes.AsSpan(1 + (i * BoxRecord), BoxRecord);
            boxes[i] = (
                BinaryPrimitives.ReadInt32LittleEndian(record),
                Fraction(record[4..]),
                Fraction(record[6..]),
                Fraction(record[8..]),
                Fraction(record[10..]));
        }

        return boxes;
    }

    private static float Fraction(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value) / 65535f;

    private static float Area((int Ms, float X1, float Y1, float X2, float Y2) box) => Math.Max(0f, box.X2 - box.X1) * Math.Max(0f, box.Y2 - box.Y1);

    /// <summary>Whether a box of the path lies within <see cref="EdgeMargin"/> of an edge of the picture: such a box is never a moment.</summary>
    internal static bool Cut((int Ms, float X1, float Y1, float X2, float Y2) box) => Unread(box, bottomCut: false);

    /// <summary>Whether a box is never a moment: cut at an edge, the bottom one left out when <paramref name="bottomCut"/>.</summary>
    private static bool Unread((int Ms, float X1, float Y1, float X2, float Y2) box, bool bottomCut) =>
        box.X1 <= EdgeMargin || box.Y1 <= EdgeMargin || box.X2 >= 1f - EdgeMargin || (!bottomCut && box.Y2 >= 1f - EdgeMargin);
}
