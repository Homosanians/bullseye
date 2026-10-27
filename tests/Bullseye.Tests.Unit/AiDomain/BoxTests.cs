using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class BoxTests
{
    [Fact]
    public void The_ground_point_is_the_bottom_centre()
    {
        var box = new Box(0.2f, 0.1f, 0.6f, 0.9f);

        (float x, float y) = box.GroundPoint;

        Assert.Equal(0.4f, x, 5);
        Assert.Equal(0.9f, y, 5);
    }

    [Fact]
    public void The_iou_of_disjoint_boxes_is_zero_and_of_one_box_with_itself_one()
    {
        var box = new Box(0.1f, 0.1f, 0.4f, 0.5f);

        Assert.Equal(0f, Box.IoU(box, new Box(0.5f, 0.5f, 0.9f, 0.9f)));
        Assert.Equal(1f, Box.IoU(box, box), 5);
    }

    [Fact]
    public void The_iou_of_half_overlapping_boxes_is_a_third()
    {
        var left = new Box(0f, 0f, 0.2f, 0.2f);
        var right = new Box(0.1f, 0f, 0.3f, 0.2f);

        Assert.Equal(1f / 3f, Box.IoU(left, right), 4);
    }

    [Fact]
    public void The_width_and_height_are_the_sides_in_fractions()
    {
        var box = new Box(0.25f, 0.5f, 0.75f, 1f);

        Assert.Equal(0.5f, box.Width, 5);
        Assert.Equal(0.5f, box.Height, 5);
    }
}
