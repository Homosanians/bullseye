using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// Q1: the replay's "Main stream at full size", a diagnostic only. The detector letterboxes every frame to its fixed input, so a
/// full-size frame alone is sharper but no bigger. Here the frame goes to the detector whole and as a 2×2 grid of tiles that
/// overlap by <see cref="Overlap"/> of a tile, each its own frame; the boxes come back in fractions of the whole frame, merged by
/// label at the detector's NMS IoU. Live never runs this: only <see cref="ReplayJob"/> uses it, on <c>main_full</c>.
/// </summary>
internal sealed class TiledDetector
{
    /// <summary>Tiles across and down.</summary>
    public const int Grid = 2;

    /// <summary>The share of a tile its neighbour also covers.</summary>
    public const float Overlap = 0.2f;

    /// <summary>How near a tile's inner edge (in fractions of the tile) a box ends to count as cut by it.</summary>
    internal const float CutMargin = 0.01f;

    private byte[] _tile = [];

    /// <summary>The whole frame first, then the grid's tiles row by row, in pixels of a <paramref name="width"/> × <paramref name="height"/> frame.</summary>
    public static IReadOnlyList<Rect> Tiles(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int tileWidth = Side(width), tileHeight = Side(height);
        var tiles = new List<Rect>(1 + (Grid * Grid)) { new(0, 0, width, height) };
        for (int row = 0; row < Grid; row++)
        {
            for (int column = 0; column < Grid; column++)
            {
                tiles.Add(new Rect(Start(column, width, tileWidth), Start(row, height, tileHeight), tileWidth, tileHeight));
            }
        }

        return tiles;
    }

    /// <summary>
    /// The boxes found on each tile, in fractions of that tile, as one list in fractions of the frame. Of two boxes of one label
    /// that overlap by at least <paramref name="nmsIoU"/>, the higher score stays. A box that ends at a tile's inner edge is the
    /// part of an object that tile cut: it goes when most of it lies in a box of its label that another tile, or the whole frame,
    /// saw whole. Two cut halves of one object are left as they are.
    /// </summary>
    public static IReadOnlyList<Detection> Merge(IReadOnlyList<(Box Tile, IReadOnlyList<Detection> Found)> found, float nmsIoU)
    {
        ArgumentNullException.ThrowIfNull(found);
        var candidates = new List<(Detection Detection, bool Cut)>();
        foreach ((Box tile, IReadOnlyList<Detection> boxes) in found)
        {
            foreach (Detection detection in boxes)
            {
                candidates.Add((detection with { Box = ToFrame(tile, detection.Box) }, IsCut(tile, detection.Box)));
            }
        }

        // Whole boxes first, each by score: a cut box is weighed against the whole ones, never the other way round.
        var kept = new List<Detection>(candidates.Count);
        foreach ((Detection candidate, bool cut) in candidates.OrderBy(c => c.Cut).ThenByDescending(c => c.Detection.Score))
        {
            bool merged = kept.Exists(k => k.Label == candidate.Label
                && (Box.IoU(k.Box, candidate.Box) >= nmsIoU || (cut && Inside(candidate.Box, k.Box) >= nmsIoU)));
            if (!merged)
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    /// <summary>
    /// The detections on <paramref name="frame"/>, whole and in tiles, each through <paramref name="detect"/> one after another, merged.
    /// Every tile is its own frame at the parent's time, with its grey plane; the tile's buffer is reused once its detections are back.
    /// </summary>
    public async Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)> DetectAsync(
        DecodedFrame frame, Func<DecodedFrame, Task<(IReadOnlyList<Detection> Found, DetectorIdentity Model)>> detect, float nmsIoU)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(detect);
        IReadOnlyList<Rect> tiles = Tiles(frame.Width, frame.Height);
        var found = new List<(Box Tile, IReadOnlyList<Detection> Found)>(tiles.Count);
        DetectorIdentity model = default;
        for (int i = 0; i < tiles.Count; i++)
        {
            Rect tile = tiles[i];
            (IReadOnlyList<Detection> boxes, DetectorIdentity used) = await detect(i == 0 ? frame : Crop(frame, tile)).ConfigureAwait(false);
            if (i == 0)
            {
                model = used;
            }

            found.Add((tile.Fraction(frame.Width, frame.Height), boxes));
        }

        return (Merge(found, nmsIoU), model);
    }

    private DecodedFrame Crop(DecodedFrame frame, Rect tile)
    {
        int row = tile.Width * 3, size = row * tile.Height;
        if (_tile.Length < size)
        {
            _tile = new byte[size];
        }

        ReadOnlySpan<byte> source = frame.Bgr.Span;
        Span<byte> target = _tile.AsSpan(0, size);
        for (int y = 0; y < tile.Height; y++)
        {
            source.Slice((((tile.Y + y) * frame.Width) + tile.X) * 3, row).CopyTo(target.Slice(y * row, row));
        }

        return new DecodedFrame(frame.At, tile.Width, tile.Height, _tile.AsMemory(0, size), frame.Grey);
    }

    // A tile of a side: two tiles cover it, overlapping by Overlap of a tile.
    private static int Side(int length) => Math.Clamp((int)Math.Round(length / (Grid - ((Grid - 1) * Overlap))), 1, length);

    private static int Start(int index, int length, int side) => Grid == 1 ? 0 : (int)Math.Round((double)index * (length - side) / (Grid - 1));

    private static Box ToFrame(Box tile, Box box) => new(
        tile.X1 + (box.X1 * tile.Width), tile.Y1 + (box.Y1 * tile.Height), tile.X1 + (box.X2 * tile.Width), tile.Y1 + (box.Y2 * tile.Height));

    // An edge of the tile inside the frame (not the frame's own) that the box reaches.
    private static bool IsCut(Box tile, Box box) =>
        (tile.X1 > 0f && box.X1 <= CutMargin) || (tile.Y1 > 0f && box.Y1 <= CutMargin)
        || (tile.X2 < 1f && box.X2 >= 1f - CutMargin) || (tile.Y2 < 1f && box.Y2 >= 1f - CutMargin);

    // The share of a that lies in b.
    private static float Inside(Box a, Box b)
    {
        float width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        float height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        float area = a.Width * a.Height;
        return width <= 0f || height <= 0f || area <= 0f ? 0f : width * height / area;
    }
}

/// <summary>A tile, in pixels of its frame.</summary>
internal readonly record struct Rect(int X, int Y, int Width, int Height)
{
    /// <summary>The tile in fractions of a <paramref name="frameWidth"/> × <paramref name="frameHeight"/> frame.</summary>
    public Box Fraction(int frameWidth, int frameHeight) =>
        new((float)X / frameWidth, (float)Y / frameHeight, (float)(X + Width) / frameWidth, (float)(Y + Height) / frameHeight);
}
