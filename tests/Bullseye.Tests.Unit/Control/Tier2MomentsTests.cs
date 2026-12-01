using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The second pass's moments: where the track's box was largest while wholly inside the picture.</summary>
public sealed class Tier2MomentsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 11, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_largest_boxes_inside_the_picture_come_first()
    {
        byte[] path = PathCodec.WriteBoxes([
            (0, new Box(0.45f, 0.10f, 0.55f, 0.20f)),
            (1000, new Box(0.40f, 0.20f, 0.60f, 0.40f)),
            (2000, new Box(0.30f, 0.30f, 0.70f, 0.80f)),
            (3000, new Box(0.20f, 0.40f, 0.80f, 1.00f)),
            (4000, new Box(0.35f, 0.25f, 0.65f, 0.60f)),
        ]);

        IReadOnlyList<DateTimeOffset> moments = Tier2Moments.Largest(path, Start, 3);

        // The nearest box is cut by the bottom edge: its plate may be out of the picture.
        Assert.Equal([Start.AddSeconds(2), Start.AddSeconds(4), Start.AddSeconds(1)], moments);
    }

    [Fact]
    public void A_box_cut_at_the_bottom_is_a_moment_where_the_module_allows_it_and_top_and_side_cuts_never_are()
    {
        // A person nearest the camera is cut at the feet, the head whole; a cut at the top or a side may cut the head itself.
        byte[] path = PathCodec.WriteBoxes([
            (0, new Box(0.40f, 0.30f, 0.60f, 0.70f)),
            (1000, new Box(0.30f, 0.20f, 0.70f, 1.00f)),
            (2000, new Box(0.30f, 0.00f, 0.70f, 0.70f)),
            (3000, new Box(0.00f, 0.20f, 0.45f, 0.90f)),
            (4000, new Box(0.55f, 0.20f, 1.00f, 0.90f)),
            (5000, new Box(0.00f, 0.30f, 0.40f, 1.00f)),
        ]);

        Assert.Equal([Start.AddSeconds(1), Start], Tier2Moments.Largest(path, Start, 5, bottomCut: true));
        Assert.Equal([Start], Tier2Moments.Largest(path, Start, 5));
    }

    [Fact]
    public void Faces_read_the_near_moment_and_always_run_the_second_pass_while_plates_keep_today_s_rule()
    {
        var registry = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin();
        Bullseye.Control.Domain.Modules.ModuleTier2 faces = registry.Find("faces")!.Tier2!;
        Bullseye.Control.Domain.Modules.ModuleTier2 plates = registry.Find("plates")!.Tier2!;

        Assert.True(faces.BottomCutMoments);
        Assert.True(faces.AlwaysSecondPass);
        Assert.False(plates.BottomCutMoments);
        Assert.False(plates.AlwaysSecondPass);
    }

    [Fact]
    public void Two_moments_are_never_closer_than_the_spacing()
    {
        byte[] path = PathCodec.WriteBoxes([
            (2000, new Box(0.30f, 0.30f, 0.70f, 0.80f)),
            (2200, new Box(0.30f, 0.30f, 0.70f, 0.79f)),
            (2400, new Box(0.30f, 0.30f, 0.70f, 0.78f)),
            (3000, new Box(0.30f, 0.30f, 0.70f, 0.70f)),
        ]);

        IReadOnlyList<DateTimeOffset> moments = Tier2Moments.Largest(path, Start, 3);

        Assert.Equal([Start.AddSeconds(2), Start.AddMilliseconds(3000)], moments);
        Assert.Equal(TimeSpan.FromMilliseconds(500), Tier2Moments.Spacing);
    }

    [Fact]
    public void Moments_keep_clear_of_the_window_the_first_pass_read()
    {
        // A leaving car: largest at its start, where the first pass read [-0.5 s, 1.5 s] and fell short.
        byte[] path = PathCodec.WriteBoxes([
            (0, new Box(0.20f, 0.30f, 0.80f, 0.95f)),
            (1500, new Box(0.25f, 0.30f, 0.75f, 0.90f)),
            (1900, new Box(0.30f, 0.30f, 0.70f, 0.85f)),
            (2600, new Box(0.35f, 0.30f, 0.65f, 0.80f)),
            (4000, new Box(0.40f, 0.30f, 0.60f, 0.70f)),
        ]);

        IReadOnlyList<DateTimeOffset> moments = Tier2Moments.Largest(path, Start, 3, (Start.AddMilliseconds(-500), Start.AddMilliseconds(1500)));

        // 0 and 1.5 s lie in it, 1.9 s within one scan step of its end.
        Assert.Equal([Start.AddMilliseconds(2600), Start.AddSeconds(4)], moments);
    }

    [Fact]
    public void A_path_with_no_box_inside_the_picture_gives_none()
    {
        byte[] cut = PathCodec.WriteBoxes([(0, new Box(0f, 0.2f, 0.5f, 0.6f)), (500, new Box(0.5f, 0.2f, 1f, 0.6f))]);

        Assert.Empty(Tier2Moments.Largest(cut, Start, 3));
        Assert.Empty(Tier2Moments.Largest(null, Start, 3));
        Assert.Empty(Tier2Moments.Largest([1, 2, 3], Start, 3));
        Assert.Empty(Tier2Moments.Largest([9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], Start, 3));
    }

    [Fact]
    public void The_path_reads_as_the_tracker_wrote_it()
    {
        var written = new (int Ms, Box Box)[] { (0, new Box(0.1f, 0.2f, 0.3f, 0.4f)), (700, new Box(0.5f, 0.25f, 0.75f, 1f)) };

        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> read = Tier2Moments.Boxes(PathCodec.WriteBoxes(written));

        Assert.Equal(2, read.Count);
        for (int i = 0; i < written.Length; i++)
        {
            (int ms, Box box) = written[i];
            Assert.Equal(ms, read[i].Ms);
            Assert.Equal(box.X1, read[i].X1, 4);
            Assert.Equal(box.Y1, read[i].Y1, 4);
            Assert.Equal(box.X2, read[i].X2, 4);
            Assert.Equal(box.Y2, read[i].Y2, 4);
        }
    }
}
