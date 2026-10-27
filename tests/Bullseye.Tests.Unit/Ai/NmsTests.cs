using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

public class NmsTests
{
    [Fact]
    public void Of_two_boxes_of_one_class_over_the_iou_the_higher_stays()
    {
        var boxes = new List<RawDetection> { new(0, 0, 10, 10, 0.5f, 1), new(1, 0, 11, 10, 0.8f, 1) };

        Nms.Apply(boxes);

        Assert.Equal(0.8f, Assert.Single(boxes).Score);
    }

    [Fact]
    public void Boxes_of_two_classes_never_suppress_each_other()
    {
        var boxes = new List<RawDetection> { new(0, 0, 10, 10, 0.5f, 1), new(0, 0, 10, 10, 0.8f, 2) };

        Nms.Apply(boxes);

        Assert.Equal([0.8f, 0.5f], boxes.Select(b => b.Score));
    }

    [Fact]
    public void Boxes_that_overlap_less_than_the_iou_both_stay()
    {
        // Overlap 5 x 10 over a union of 150: an IoU of a third.
        var boxes = new List<RawDetection> { new(0, 0, 10, 10, 0.5f, 1), new(5, 0, 15, 10, 0.8f, 1) };

        Nms.Apply(boxes);

        Assert.Equal(2, boxes.Count);
    }

    [Fact]
    public void A_suppressed_box_suppresses_nothing()
    {
        // B overlaps A and C; A beats B; C overlaps only B, so C stays.
        var boxes = new List<RawDetection>
        {
            new(0, 0, 10, 10, 0.9f, 0),
            new(2, 0, 12, 10, 0.8f, 0),
            new(8, 0, 18, 10, 0.7f, 0),
        };

        Nms.Apply(boxes);

        Assert.Equal([0.9f, 0.7f], boxes.Select(b => b.Score));
    }
}
