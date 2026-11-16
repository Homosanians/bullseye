using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1g Task 11: the control host's share of a box under a camera's privacy masks, which decides what a mask drawn later removes. It is the
/// worker's measure (<see cref="MaskFrame.Covered"/>, D17's skip), so both hosts call the same box masked.
/// </summary>
public sealed class MaskCoverTests
{
    private static readonly IReadOnlyList<ZonePoint> LeftHalf = [new(0, 0), new(0.5, 0), new(0.5, 1), new(0, 1)];

    private static readonly IReadOnlyList<ZonePoint> Triangle = [new(0.1, 0.1), new(0.9, 0.2), new(0.3, 0.8)];

    [Fact]
    public void The_share_is_the_workers_on_any_box_and_mask()
    {
        var random = new Random(11);
        IReadOnlyList<IReadOnlyList<ZonePoint>>[] masks = [[LeftHalf], [Triangle], [LeftHalf, Triangle]];
        for (int i = 0; i < 200; i++)
        {
            float x1 = (float)random.NextDouble() * 0.8f, y1 = (float)random.NextDouble() * 0.8f;
            float x2 = x1 + 0.01f + ((float)random.NextDouble() * 0.19f), y2 = y1 + 0.01f + ((float)random.NextDouble() * 0.19f);
            IReadOnlyList<IReadOnlyList<ZonePoint>> set = masks[i % masks.Length];
            IReadOnlyList<(float X, float Y)[]> polygons = MaskFrame.Polygons(set.Select(mask => (IReadOnlyList<float>)[.. mask.SelectMany(p => new[] { (float)p.X, (float)p.Y })]));

            Assert.Equal(MaskFrame.Covered(new Box(x1, y1, x2, y2), polygons), MaskCover.Share((x1, y1, x2, y2), set), 6);
        }

        Assert.Equal(MaskFrame.SkipShare, MaskCover.SkipShare);
    }

    [Fact]
    public void A_track_touches_a_mask_when_any_box_overlaps_it_at_all()
    {
        IReadOnlyList<ZonePoint> sliver = [new(0.59, 0.5), new(0.7, 0.5), new(0.7, 0.55)];

        // A corner of the polygon in the box, an edge across it, the box inside the polygon, and clear of both.
        Assert.True(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.4f, 0.3f, 0.6f, 0.7f)), [sliver]));
        Assert.True(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.4f, 0.3f, 0.6f, 0.7f)), [[new(0.5, 0), new(0.52, 0), new(0.52, 1), new(0.5, 1)]]));
        Assert.True(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.1f, 0.3f, 0.2f, 0.4f)), [LeftHalf]));
        Assert.True(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.8f, 0.3f, 0.9f, 0.4f), (500, 0.45f, 0.3f, 0.55f, 0.4f)), [LeftHalf]));
        Assert.False(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.75f, 0.3f, 0.9f, 0.7f)), [LeftHalf, sliver]));
        Assert.False(MaskCover.Touches(null, [LeftHalf]));
        Assert.False(MaskCover.Touches(SmartSearchDirectionTests.Boxes((0, 0.1f, 0.3f, 0.2f, 0.4f)), []));
    }

    /// <summary>A 4:3 sub stream on a 16:9 main: the sub may be the whole field squeezed or its centred crop (share 0.75).</summary>
    private static readonly PictureSizes FourThreeOnWide = new(640, 480, 1920, 1080);

    private static IReadOnlyList<ZonePoint> Band(double from, double to) => [new(from, 0), new(to, 0), new(to, 1), new(from, 1)];

    [Fact]
    public void The_box_is_mapped_as_the_worker_maps_it()
    {
        var random = new Random(7);
        PictureSizes[] sizes = [FourThreeOnWide, new(640, 360, 1920, 1080), new(1280, 720, 1440, 1080), new(0, 0, 1920, 1080)];
        for (int i = 0; i < 200; i++)
        {
            float x1 = (float)random.NextDouble() * 0.8f, y1 = (float)random.NextDouble() * 0.8f;
            float x2 = x1 + 0.01f + ((float)random.NextDouble() * 0.19f), y2 = y1 + 0.01f + ((float)random.NextDouble() * 0.19f);
            PictureSizes size = sizes[i % sizes.Length];
            Box worker = CutOut.Map(new Box(x1, y1, x2, y2), size.SubWidth, size.SubHeight, size.MainWidth, size.MainHeight);

            Assert.Equal((worker.X1, worker.Y1, worker.X2, worker.Y2), MaskCover.Map((x1, y1, x2, y2), size));
        }
    }

    [Fact]
    public void Where_the_aspects_differ_a_mask_touching_only_the_crop_reading_of_the_box_counts()
    {
        // The box 0.90 to 1.00 is embedded as 0.80 to 1.00 (its crop reading); a mask at 0.82 to 0.88 lies in that and not in the box.
        byte[] edge = SmartSearchDirectionTests.Boxes((0, 0.9f, 0.3f, 1f, 0.7f));
        Assert.True(MaskCover.Touches(edge, [Band(0.82, 0.88)], FourThreeOnWide));
        Assert.False(MaskCover.Touches(edge, [Band(0.82, 0.88)], new PictureSizes(640, 360, 1920, 1080)));
    }

    [Fact]
    public void Where_the_aspects_differ_a_mask_is_laid_both_ways_as_the_worker_lays_it()
    {
        // The box 0.15 to 0.20 is embedded as 0.15 to 0.275. A mask drawn at 0.00 to 0.05 is laid as drawn and as 0.125 to 0.1625.
        byte[] box = SmartSearchDirectionTests.Boxes((0, 0.15f, 0.3f, 0.2f, 0.7f));
        Assert.True(MaskCover.Touches(box, [Band(0.0, 0.05)], FourThreeOnWide));
        Assert.False(MaskCover.Touches(box, [Band(0.0, 0.05)], new PictureSizes(640, 360, 1920, 1080)));
    }

    [Fact]
    public void A_mask_within_a_pixel_of_the_box_counts()
    {
        // The fill blackens every pixel an edge passes through: half a pixel of a 1920 px picture apart is touching.
        byte[] box = SmartSearchDirectionTests.Boxes((0, 0.5f, 0.3f, 0.6f, 0.7f));
        Assert.True(MaskCover.Touches(box, [Band(0.4, 0.5 - (0.5 / 1920))], new PictureSizes(640, 360, 1920, 1080)));
        Assert.False(MaskCover.Touches(box, [Band(0.4, 0.5 - (3.0 / 1920))], new PictureSizes(640, 360, 1920, 1080)));
    }

    [Fact]
    public void The_best_frames_box_decides_and_a_track_without_a_best_frame_is_masked_only_when_every_box_is()
    {
        DateTimeOffset start = DateTimeOffset.UnixEpoch.AddDays(20000);
        byte[] path = SmartSearchDirectionTests.Boxes((0, 0.1f, 0.4f, 0.3f, 0.6f), (2000, 0.7f, 0.4f, 0.9f, 0.6f));

        Assert.True(MaskCover.Masked(path, start, start.AddMilliseconds(100), [LeftHalf]));
        Assert.False(MaskCover.Masked(path, start, start.AddMilliseconds(1900), [LeftHalf]));
        Assert.False(MaskCover.Masked(path, start, null, [LeftHalf]));
        Assert.True(MaskCover.Masked(SmartSearchDirectionTests.Boxes((0, 0.1f, 0.4f, 0.3f, 0.6f)), start, null, [LeftHalf]));

        // No path, or no masks: nothing tells it is under one.
        Assert.False(MaskCover.Masked(null, start, start, [LeftHalf]));
        Assert.False(MaskCover.Masked(path, start, start, []));
    }
}
