using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ai;

public class LabelMapTests
{
    public static TheoryData<string> ShippedModels => [.. BuiltIn().Select(e => e.Name)];

    [Theory]
    [MemberData(nameof(ShippedModels))]
    public void Car_truck_bus_motorcycle_and_bicycle_are_vehicle_with_their_class_as_sub_label(string model)
    {
        var map = new LabelMap(Entry(model).Classes);

        // COCO's 80 classes, as YOLO and the DETR deploy exports number them.
        foreach ((int index, string name) in (ReadOnlySpan<(int, string)>)[(1, "bicycle"), (2, "car"), (3, "motorcycle"), (5, "bus"), (7, "truck")])
        {
            Assert.True(map.TryMap(index, out string label, out string? sub));
            Assert.Equal("vehicle", label);
            Assert.Equal(name, sub);
        }

        Assert.True(map.TryMap(0, out string person, out string? none));
        Assert.Equal("person", person);
        Assert.Null(none);
        foreach ((int index, string name) in (ReadOnlySpan<(int, string)>)[(14, "bird"), (15, "cat"), (16, "dog")])
        {
            Assert.True(map.TryMap(index, out string label, out string? sub));
            Assert.Equal("animal", label);
            Assert.Equal(name, sub);
        }
    }

    [Theory]
    [MemberData(nameof(ShippedModels))]
    public void Unmapped_classes_are_dropped(string model)
    {
        var map = new LabelMap(Entry(model).Classes);

        // Bench (13), backpack (24), handbag (26), book (73): the spike's own frame had them.
        Assert.False(map.TryMap(13, out _, out _));
        Assert.False(map.TryMap(24, out _, out _));
        Assert.False(map.TryMap(26, out _, out _));
        Assert.False(map.TryMap(73, out _, out _));

        var dropped = new List<Detection>();
        map.MapInto([new RawDetection(0, 0, 10, 10, 0.9f, 13), new RawDetection(0, 0, 10, 10, 0.9f, 0)], Letterbox.For(10, 10, 10, 10, ModelEntry.StretchResize), dropped);
        Assert.Equal("person", Assert.Single(dropped).Label);
    }

    [Theory]
    [MemberData(nameof(ShippedModels))]
    public void A_car_and_a_truck_on_one_object_are_one_vehicle(string model)
    {
        var map = new LabelMap(Entry(model).Classes);
        var found = new List<Detection>();

        // Class-wise NMS keeps both (two classes); both map to vehicle.
        map.MapInto([new RawDetection(100, 100, 300, 200, 0.65f, 7), new RawDetection(102, 101, 301, 202, 0.7f, 2)], Letterbox.For(640, 640, 640, 640, ModelEntry.StretchResize), found);

        Detection vehicle = Assert.Single(found);
        Assert.Equal("car", vehicle.SubLabel);
        Assert.Equal(0.7f, vehicle.Score);
    }

    [Fact]
    public void Two_boxes_of_one_class_are_left_as_the_decoder_left_them()
    {
        var map = new LabelMap([new ClassMapping(0, "person", "person", null)]);
        var found = new List<Detection>();

        map.MapInto([new RawDetection(100, 100, 200, 300, 0.9f, 0), new RawDetection(105, 100, 205, 300, 0.8f, 0)], Letterbox.For(640, 640, 640, 640, ModelEntry.StretchResize), found);

        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void A_box_wholly_in_the_padding_is_dropped()
    {
        var map = new LabelMap([new ClassMapping(0, "person", "person", null)]);
        var found = new List<Detection>();

        // 640 x 360 letterboxed into 640 x 640: rows 0-139 are padding.
        map.MapInto([new RawDetection(100, 10, 200, 120, 0.9f, 0), new RawDetection(100, 200, 200, 300, 0.9f, 0)], Letterbox.For(640, 360, 640, 640, ModelEntry.LetterboxResize), found);

        Detection kept = Assert.Single(found);
        Assert.True(kept.Box.Height > 0f);
    }

    [Fact]
    public void A_class_listed_without_a_label_is_dropped()
    {
        var map = new LabelMap([new ClassMapping(4, "airplane", null, null)]);

        Assert.False(map.TryMap(4, out _, out _));
    }

    private static ModelEntry Entry(string name) => BuiltIn().Single(e => e.Name == name);

    /// <summary>The built-in entries as shipped. The model files are not beside the unit tests, so each is refused, with its data kept.</summary>
    internal static IReadOnlyList<ModelEntry> BuiltIn() => ModelRegistry.Load(Path.Combine(AppContext.BaseDirectory, "models"), null, [new OnnxDetectorFamily(new DetectorOptions(), NullLogger.Instance)], NullLogger.Instance).Known;
}
