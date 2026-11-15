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

    /// <summary>The share of a cut box that must lie in a whole box of its label for it to go as part of that object.</summary>
    internal const float CutInside = 0.8f;

    /// <summary>The share of the shorter side two cut halves must have in common across their cut to be one object.</summary>
    internal const float HalvesAlign = 0.5f;

    private byte[] _tile = [];

    /// <summary>The inner tile edges a box reaches.</summary>
    [Flags]
    internal enum Side
    {
        None = 0,
        Left = 1,
        Top = 2,
        Right = 4,
        Bottom = 8,
    }

    /// <summary>The whole frame first, then the grid's tiles row by row, in pixels of a <paramref name="width"/> × <paramref name="height"/> frame.</summary>
    public static IReadOnlyList<Rect> Tiles(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        int tileWidth = TileSide(width), tileHeight = TileSide(height);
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
    /// The boxes found on each tile, in fractions of that tile, as one list in fractions of the frame. A box that ends at a tile's
    /// inner edge is the part of an object that tile cut. First, two cut boxes of one label from neighbouring tiles, each cut
    /// toward the other and meeting in the band the tiles share, are one object larger than a tile: they become their union.
    /// Then, of two boxes of one label that overlap by at least <paramref name="nmsIoU"/>, the higher score stays; and a cut box
    /// goes when nearly all of it (<see cref="CutInside"/>) lies in a box of its label seen whole, so a small object beside a
    /// larger one at a tile's edge stays.
    /// </summary>
    public static IReadOnlyList<Detection> Merge(IReadOnlyList<(Box Tile, IReadOnlyList<Detection> Found)> found, float nmsIoU)
    {
        ArgumentNullException.ThrowIfNull(found);
        var candidates = new List<Piece>();
        foreach ((Box tile, IReadOnlyList<Detection> boxes) in found)
        {
            foreach (Detection detection in boxes)
            {
                candidates.Add(new Piece(detection with { Box = ToFrame(tile, detection.Box) }, tile));
            }
        }

        Fuse(candidates);

        // Whole boxes first, each by score: a cut box is weighed against the whole ones, never the other way round.
        var kept = new List<Detection>(candidates.Count);
        foreach (Piece piece in candidates.OrderBy(c => c.Cut != Side.None).ThenByDescending(c => c.Detection.Score))
        {
            Detection candidate = piece.Detection;
            bool cut = piece.Cut != Side.None;
            bool merged = kept.Exists(k => k.Label == candidate.Label
                && (Box.IoU(k.Box, candidate.Box) >= nmsIoU || (cut && Inside(candidate.Box, k.Box) >= CutInside)));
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
    private static int TileSide(int length) => Math.Clamp((int)Math.Round(length / (Grid - ((Grid - 1) * Overlap))), 1, length);

    private static int Start(int index, int length, int side) => Grid == 1 ? 0 : (int)Math.Round((double)index * (length - side) / (Grid - 1));

    private static Box ToFrame(Box tile, Box box) => new(
        tile.X1 + (box.X1 * tile.Width), tile.Y1 + (box.Y1 * tile.Height), tile.X1 + (box.X2 * tile.Width), tile.Y1 + (box.Y2 * tile.Height));

    // Joins the cut halves of objects larger than a tile, again and again, so the four quarters of one become one box.
    private static void Fuse(List<Piece> pieces)
    {
        bool fused = true;
        while (fused)
        {
            fused = false;
            for (int i = 0; i < pieces.Count && !fused; i++)
            {
                for (int j = i + 1; j < pieces.Count && !fused; j++)
                {
                    if (Halves(pieces[i], pieces[j]))
                    {
                        Piece a = pieces[i], b = pieces[j];
                        Detection best = a.Detection.Score >= b.Detection.Score ? a.Detection : b.Detection;
                        pieces[i] = new Piece(best with { Box = Union(a.Detection.Box, b.Detection.Box) }, Union(a.Tile, b.Tile));
                        pieces.RemoveAt(j);
                        fused = true;
                    }
                }
            }
        }
    }

    // Two cut boxes of one label from different tiles, one cut on its right (or bottom) toward the other's tile and the other cut
    // on its left (or top), that overlap in the band the tiles share and line up across the cut.
    private static bool Halves(Piece a, Piece b)
    {
        if (a.Detection.Label != b.Detection.Label || a.Tile == b.Tile || a.Cut == Side.None || b.Cut == Side.None
            || Box.IoU(a.Detection.Box, b.Detection.Box) <= 0f)
        {
            return false;
        }

        Box ab = a.Detection.Box, bb = b.Detection.Box;
        bool across = Toward(a, b, Side.Right) || Toward(b, a, Side.Right);
        bool down = Toward(a, b, Side.Bottom) || Toward(b, a, Side.Bottom);
        return (across && Shared(ab.Y1, ab.Y2, bb.Y1, bb.Y2) >= HalvesAlign) || (down && Shared(ab.X1, ab.X2, bb.X1, bb.X2) >= HalvesAlign);
    }

    // a is cut on its right (or bottom), b's tile lies further that way, and b is cut on its left (or top).
    private static bool Toward(Piece a, Piece b, Side side) => side == Side.Right
        ? (a.Cut & Side.Right) != 0 && b.Tile.X1 > a.Tile.X1 && b.Tile.X2 > a.Tile.X2 && (b.Cut & Side.Left) != 0
        : (a.Cut & Side.Bottom) != 0 && b.Tile.Y1 > a.Tile.Y1 && b.Tile.Y2 > a.Tile.Y2 && (b.Cut & Side.Top) != 0;

    // What two spans have in common, over the shorter.
    private static float Shared(float a1, float a2, float b1, float b2)
    {
        float shorter = Math.Min(a2 - a1, b2 - b1);
        return shorter <= 0f ? 0f : Math.Max(0f, Math.Min(a2, b2) - Math.Max(a1, b1)) / shorter;
    }

    private static Box Union(Box a, Box b) => new(Math.Min(a.X1, b.X1), Math.Min(a.Y1, b.Y1), Math.Max(a.X2, b.X2), Math.Max(a.Y2, b.Y2));

    /// <summary>The edges of <paramref name="tile"/> inside the frame (not the frame's own) that <paramref name="box"/> reaches, both in frame fractions.</summary>
    internal static Side CutSidesOf(Box tile, Box box)
    {
        float marginX = CutMargin * tile.Width, marginY = CutMargin * tile.Height;
        Side cut = Side.None;
        cut |= tile.X1 > 0f && box.X1 <= tile.X1 + marginX ? Side.Left : Side.None;
        cut |= tile.Y1 > 0f && box.Y1 <= tile.Y1 + marginY ? Side.Top : Side.None;
        cut |= tile.X2 < 1f && box.X2 >= tile.X2 - marginX ? Side.Right : Side.None;
        cut |= tile.Y2 < 1f && box.Y2 >= tile.Y2 - marginY ? Side.Bottom : Side.None;
        return cut;
    }

    // The share of a that lies in b.
    private static float Inside(Box a, Box b)
    {
        float width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        float height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        float area = a.Width * a.Height;
        return width <= 0f || height <= 0f || area <= 0f ? 0f : width * height / area;
    }
}

/// <summary>A box in frame fractions, the tile (or tiles, once fused) that saw it, and the tile's inner edges that cut it.</summary>
internal readonly record struct Piece(Detection Detection, Box Tile)
{
    public TiledDetector.Side Cut { get; } = TiledDetector.CutSidesOf(Tile, Detection.Box);
}

/// <summary>A tile, in pixels of its frame.</summary>
internal readonly record struct Rect(int X, int Y, int Width, int Height)
{
    /// <summary>The tile in fractions of a <paramref name="frameWidth"/> × <paramref name="frameHeight"/> frame.</summary>
    public Box Fraction(int frameWidth, int frameHeight) =>
        new((float)X / frameWidth, (float)Y / frameHeight, (float)(X + Width) / frameWidth, (float)(Y + Height) / frameHeight);
}
