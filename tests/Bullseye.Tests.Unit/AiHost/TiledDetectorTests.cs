using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host.Replay;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>Q1: the replay's "Main stream at full size" runs the detector on the whole frame and on 2×2 overlapping tiles.</summary>
public class TiledDetectorTests
{
    private const float Iou = 0.45f;

    private static readonly Box Whole = new(0f, 0f, 1f, 1f);

    [Fact]
    public void The_tiles_are_the_whole_frame_then_a_two_by_two_grid_overlapping_by_a_fifth_of_a_tile()
    {
        IReadOnlyList<Rect> tiles = TiledDetector.Tiles(2560, 1440);

        Assert.Equal(new Rect(0, 0, 2560, 1440), tiles[0]);
        // 2560 / 1.8 = 1422 wide, 1440 / 1.8 = 800 high; the second column and row end at the frame's edge.
        Assert.Equal([new Rect(0, 0, 1422, 800), new Rect(1138, 0, 1422, 800), new Rect(0, 640, 1422, 800), new Rect(1138, 640, 1422, 800)], tiles.Skip(1));
        Assert.Equal(1422 - 1138, (int)Math.Round(1422 * TiledDetector.Overlap));
    }

    [Fact]
    public void A_small_object_found_only_on_a_tile_is_kept_in_frame_fractions()
    {
        IReadOnlyList<Rect> tiles = TiledDetector.Tiles(2560, 1440);
        Box bottomRight = tiles[4].Fraction(2560, 1440);
        var person = new Detection(new Box(0.5f, 0.5f, 0.55f, 0.6f), 0.7f, "person", null);

        IReadOnlyList<Detection> merged = TiledDetector.Merge([(Whole, []), (bottomRight, [person])], Iou);

        Detection kept = Assert.Single(merged);
        float x0 = 1138f / 2560, y0 = 640f / 1440, w = 1422f / 2560, h = 800f / 1440;
        Assert.Equal(x0 + (0.5f * w), kept.Box.X1, 4);
        Assert.Equal(y0 + (0.5f * h), kept.Box.Y1, 4);
        Assert.Equal(x0 + (0.55f * w), kept.Box.X2, 4);
        Assert.Equal(y0 + (0.6f * h), kept.Box.Y2, 4);
        Assert.Equal(("person", 0.7f), (kept.Label, kept.Score));
    }

    [Fact]
    public void An_object_on_two_tiles_is_merged_once()
    {
        // In the band the top two tiles share: each sees it whole, the higher score stays.
        Box left = new(0f, 0f, 0.5f, 0.5f), right = new(0.4f, 0f, 0.9f, 0.5f);
        var onLeft = new Detection(new Box(0.84f, 0.4f, 0.96f, 0.6f), 0.6f, "person", null);
        var onRight = new Detection(new Box(0.04f, 0.4f, 0.16f, 0.6f), 0.8f, "person", null);
        var car = new Detection(new Box(0.04f, 0.4f, 0.16f, 0.6f), 0.5f, "vehicle", null);

        IReadOnlyList<Detection> merged = TiledDetector.Merge([(Whole, []), (left, [onLeft]), (right, [onRight, car])], Iou);

        Assert.Equal(2, merged.Count);
        Assert.Equal(0.8f, Assert.Single(merged, d => d.Label == "person").Score);
        Assert.Single(merged, d => d.Label == "vehicle");
    }

    [Fact]
    public void The_part_of_an_object_a_tile_cuts_goes_when_another_saw_it_whole()
    {
        // The whole frame sees the car whole; the top left tile cuts it at its right edge, with a higher score.
        Box topLeft = new(0f, 0f, 0.55f, 0.55f);
        var whole = new Detection(new Box(0.45f, 0.2f, 0.85f, 0.3f), 0.5f, "vehicle", null);
        var cut = new Detection(new Box(0.82f, 0.36f, 1f, 0.55f), 0.9f, "vehicle", null);

        IReadOnlyList<Detection> merged = TiledDetector.Merge([(Whole, [whole]), (topLeft, [cut])], Iou);

        Assert.Equal(whole, Assert.Single(merged));
    }

    [Fact]
    public void A_box_at_the_frames_own_edge_is_not_cut()
    {
        Box topLeft = new(0f, 0f, 0.55f, 0.55f);
        var atEdge = new Detection(new Box(0f, 0f, 0.1f, 0.2f), 0.9f, "person", null);
        var larger = new Detection(new Box(0f, 0f, 0.2f, 0.3f), 0.5f, "person", null);

        IReadOnlyList<Detection> merged = TiledDetector.Merge([(Whole, [larger]), (topLeft, [atEdge])], Iou);

        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public async Task Each_tile_is_its_own_frame_cut_from_the_picture_at_its_time()
    {
        const int width = 40, height = 20;
        byte[] bgr = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bgr[((y * width) + x) * 3] = (byte)x;
                bgr[(((y * width) + x) * 3) + 1] = (byte)y;
            }
        }

        var at = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var frame = new DecodedFrame(at, width, height, bgr, new GreyPlane(160, 90, new byte[160 * 90]));
        var seen = new List<(int Width, int Height, byte X, byte Y, DateTimeOffset At)>();
        var detector = new TiledDetector();

        (IReadOnlyList<Detection> found, DetectorIdentity model) = await detector.DetectAsync(
            frame,
            tile =>
            {
                ReadOnlySpan<byte> first = tile.Bgr.Span;
                seen.Add((tile.Width, tile.Height, first[0], first[1], tile.At));
                return Task.FromResult<(IReadOnlyList<Detection>, DetectorIdentity)>(([], new DetectorIdentity("m", "1")));
            },
            Iou);

        Assert.Empty(found);
        Assert.Equal(new DetectorIdentity("m", "1"), model);
        Assert.Equal([(40, 20, (byte)0, (byte)0, at), (22, 11, (byte)0, (byte)0, at), (22, 11, (byte)18, (byte)0, at), (22, 11, (byte)0, (byte)9, at), (22, 11, (byte)18, (byte)9, at)], seen);
    }

    [Fact]
    public void A_small_object_a_tile_cuts_beside_a_larger_one_of_its_label_stays()
    {
        // A child at the top left tile's right edge, half of it in front of an adult the whole frame saw.
        Box topLeft = new(0f, 0f, 0.55f, 0.55f);
        var adult = new Detection(new Box(0.40f, 0.1f, 0.52f, 0.5f), 0.8f, "person", null);
        var child = new Detection(OnTile(topLeft, new Box(0.48f, 0.3f, 0.55f, 0.45f)), 0.6f, "person", null);

        IReadOnlyList<Detection> merged = TiledDetector.Merge([(Whole, [adult]), (topLeft, [child])], Iou);

        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public void The_two_halves_of_an_object_larger_than_a_tile_become_one_box()
    {
        // The whole frame missed a bus; the top two tiles each saw the half on their side, cut where the other tile goes on.
        IReadOnlyList<Rect> tiles = TiledDetector.Tiles(1800, 1000);
        Box left = tiles[1].Fraction(1800, 1000), right = tiles[2].Fraction(1800, 1000);
        var bus = new Box(0.3f, 0.1f, 0.7f, 0.4f);

        IReadOnlyList<Detection> merged = TiledDetector.Merge(
            [(Whole, []), (left, [new Detection(OnTile(left, bus), 0.5f, "vehicle", null)]), (right, [new Detection(OnTile(right, bus), 0.7f, "vehicle", null)])], Iou);

        Detection one = Assert.Single(merged);
        Assert.Equal(0.7f, one.Score);
        Assert.Equal(bus.X1, one.Box.X1, 3);
        Assert.Equal(bus.X2, one.Box.X2, 3);
        Assert.Equal(bus.Y1, one.Box.Y1, 3);
        Assert.Equal(bus.Y2, one.Box.Y2, 3);
    }

    [Fact]
    public void The_four_quarters_of_an_object_over_the_middle_become_one_box()
    {
        IReadOnlyList<Rect> tiles = TiledDetector.Tiles(1800, 1000);
        var truck = new Box(0.3f, 0.3f, 0.7f, 0.7f);
        var found = new List<(Box Tile, IReadOnlyList<Detection> Found)> { (Whole, []) };
        foreach (Rect tile in tiles.Skip(1))
        {
            Box fraction = tile.Fraction(1800, 1000);
            found.Add((fraction, [new Detection(OnTile(fraction, truck), 0.6f, "vehicle", null)]));
        }

        Detection one = Assert.Single(TiledDetector.Merge(found, Iou));
        Assert.Equal(truck.X1, one.Box.X1, 3);
        Assert.Equal(truck.Y2, one.Box.Y2, 3);
    }

    [Fact]
    public void Two_cut_objects_that_do_not_line_up_across_the_cut_stay_two()
    {
        // A person cut by the left tile's right edge, and another, lower, cut by the right tile's left edge: they touch, but do not
        // share the band's height.
        IReadOnlyList<Rect> tiles = TiledDetector.Tiles(1800, 1000);
        Box left = tiles[1].Fraction(1800, 1000), right = tiles[2].Fraction(1800, 1000);
        var high = new Box(0.40f, 0.05f, 0.5556f, 0.2f);
        var low = new Box(0.4444f, 0.18f, 0.6f, 0.5f);

        IReadOnlyList<Detection> merged = TiledDetector.Merge(
            [(Whole, []), (left, [new Detection(OnTile(left, high), 0.6f, "person", null)]), (right, [new Detection(OnTile(right, low), 0.6f, "person", null)])], Iou);

        Assert.Equal(2, merged.Count);
    }

    // What a tile sees of a box in frame fractions, in fractions of the tile: cut at its edges.
    private static Box OnTile(Box tile, Box box) => new(
        Math.Clamp((box.X1 - tile.X1) / tile.Width, 0f, 1f),
        Math.Clamp((box.Y1 - tile.Y1) / tile.Height, 0f, 1f),
        Math.Clamp((box.X2 - tile.X1) / tile.Width, 0f, 1f),
        Math.Clamp((box.Y2 - tile.Y1) / tile.Height, 0f, 1f));

    [Fact]
    public void Main_full_never_runs_for_live()
    {
        // The tiles are a diagnostic: the type is internal, and only the replay job names it.
        Assert.False(typeof(TiledDetector).IsPublic);
        string[] naming = [.. Directory.EnumerateFiles(SolutionFiles.File("src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains(nameof(TiledDetector), StringComparison.Ordinal))
            .Select(Path.GetFileName)!];

        Assert.Equal(["ReplayJob.cs", "TiledDetector.cs"], naming.Order(StringComparer.Ordinal));
    }
}
