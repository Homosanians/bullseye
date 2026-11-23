using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 5 (amendment 2026-11-24): the quality gates a person crop passes before it is embedded, kept or matched.</summary>
public sealed class ReidGatesTests
{
    private const int Width = 1920, Height = 1080;

    private static readonly PixelRect Good = new(100, 100, 100, 250);

    [Fact]
    public void A_clear_upright_person_passes()
    {
        Assert.Equal(ReidGate.Passed, ReidGates.Check(Good, 0.9, [], Width, Height));
    }

    [Fact]
    public void Confidence_below_0_6_fails()
    {
        Assert.Equal(ReidGate.Passed, ReidGates.Check(Good, 0.6, [], Width, Height));
        Assert.Equal(ReidGate.LowConfidence, ReidGates.Check(Good, 0.59, [], Width, Height));
    }

    [Fact]
    public void A_crop_under_80_px_high_fails()
    {
        Assert.Equal(ReidGate.Passed, ReidGates.Check(new PixelRect(100, 100, 40, 80), 0.9, [], Width, Height));
        Assert.Equal(ReidGate.TooShort, ReidGates.Check(new PixelRect(100, 100, 40, 79), 0.9, [], Width, Height));
    }

    [Fact]
    public void Overlap_above_0_3_with_another_person_fails()
    {
        var box = new PixelRect(100, 100, 100, 200);

        // A box inside it of 30 % of its area has an IoU of exactly 0.3; one a little larger is over.
        Assert.Equal(ReidGate.Passed, ReidGates.Check(box, 0.9, [new PixelRect(120, 150, 60, 100), new PixelRect(1000, 100, 100, 200)], Width, Height));
        Assert.Equal(ReidGate.Overlapped, ReidGates.Check(box, 0.9, [new PixelRect(120, 150, 61, 100)], Width, Height));
        Assert.Equal(0.3, ReidGates.IoU(box, new PixelRect(120, 150, 60, 100)), 9);
    }

    [Fact]
    public void The_box_itself_among_the_frame_s_person_boxes_is_not_an_overlap()
    {
        var other = new PixelRect(120, 150, 100, 250);

        Assert.Equal(ReidGate.Passed, ReidGates.Check(Good, 0.9, [Good, new PixelRect(1000, 100, 100, 250)], Width, Height));
        Assert.Equal(ReidGate.Overlapped, ReidGates.Check(Good, 0.9, [Good, other], Width, Height));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(1820, 100)]
    [InlineData(100, 830)]
    public void A_crop_touching_the_frame_edge_fails(int x, int y)
    {
        Assert.Equal(ReidGate.AtEdge, ReidGates.Check(new PixelRect(x, y, 100, 250), 0.9, [], Width, Height));
    }

    [Fact]
    public void A_crop_one_pixel_inside_the_frame_passes()
    {
        Assert.Equal(ReidGate.Passed, ReidGates.Check(new PixelRect(1, 1, 100, 250), 0.9, [], Width, Height));
        Assert.Equal(ReidGate.Passed, ReidGates.Check(new PixelRect(1819, 829, 100, 250), 0.9, [], Width, Height));
    }

    [Fact]
    public void Proportions_outside_1_5_to_4_fail()
    {
        Assert.Equal(ReidGate.Passed, ReidGates.Check(new PixelRect(100, 100, 100, 150), 0.9, [], Width, Height));
        Assert.Equal(ReidGate.Passed, ReidGates.Check(new PixelRect(100, 100, 50, 200), 0.9, [], Width, Height));
        Assert.Equal(ReidGate.Proportions, ReidGates.Check(new PixelRect(100, 100, 101, 150), 0.9, [], Width, Height));
        Assert.Equal(ReidGate.Proportions, ReidGates.Check(new PixelRect(100, 100, 49, 200), 0.9, [], Width, Height));
    }
}
