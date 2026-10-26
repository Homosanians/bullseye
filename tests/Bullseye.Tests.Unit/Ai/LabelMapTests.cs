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

    [Fact]
    public void A_class_listed_without_a_label_is_dropped()
    {
        var map = new LabelMap([new ClassMapping(4, "airplane", null, null)]);

        Assert.False(map.TryMap(4, out _, out _));
    }

    private static ModelEntry Entry(string name) => BuiltIn().Single(e => e.Name == name);

    /// <summary>The built-in entries as shipped. The model files are not beside the unit tests, so each is refused, with its data kept.</summary>
    internal static IReadOnlyList<ModelEntry> BuiltIn() => ModelRegistry.Load(Path.Combine(AppContext.BaseDirectory, "models"), null, ["yolox", "yolo", "detr", "detr-post"], NullLogger.Instance).Known;
}
