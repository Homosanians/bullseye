using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class SizeFilterTests
{
    // The zone is the lower half of the picture.
    private static ZoneSpec FarZone(float? minimum) =>
        new("far", "alert", new Polygon([(0f, 0.5f), (1f, 0.5f), (1f, 1f), (0f, 1f)]), ["person"], minimum);

    private static Detection Person(float y1, float y2) => new(new Box(0.4f, y1, 0.5f, y2), 0.9f, "person", null);

    [Fact]
    public void A_box_under_the_camera_minimum_height_is_dropped()
    {
        var filter = new SizeFilter(0.05f, []);

        Assert.False(filter.Keep(Person(0.10f, 0.13f)));
        Assert.True(filter.Keep(Person(0.10f, 0.20f)));
        Assert.Equal(1, filter.Dropped);
    }

    [Fact]
    public void A_zone_minimum_replaces_the_camera_one_for_ground_points_inside_it()
    {
        var filter = new SizeFilter(0.05f, [FarZone(0.01f)]);

        // Height 0.03 with its ground point in the zone: kept by the zone's 0.01.
        Assert.True(filter.Keep(Person(0.62f, 0.65f)));

        // The same height with its ground point outside the zone: dropped by the camera's 0.05.
        Assert.False(filter.Keep(Person(0.10f, 0.13f)));
        Assert.Equal(1, filter.Dropped);
    }

    [Fact]
    public void A_zone_may_also_raise_the_minimum_above_the_camera_one()
    {
        var filter = new SizeFilter(0.01f, [FarZone(0.2f)]);

        Assert.False(filter.Keep(Person(0.6f, 0.7f)));
    }

    [Fact]
    public void Where_zones_overlap_the_smallest_minimum_height_wins()
    {
        var filter = new SizeFilter(0.5f, [FarZone(0.2f), FarZone(0.02f), FarZone(0.1f)]);

        Assert.True(filter.Keep(Person(0.62f, 0.65f)));
        Assert.Equal(0, filter.Dropped);
    }

    [Fact]
    public void A_minimum_of_zero_keeps_everything()
    {
        var filter = new SizeFilter(0f, []);

        Assert.True(filter.Keep(Person(0.5f, 0.5f)));
        Assert.True(filter.Keep(Person(0.1f, 0.1001f)));
        Assert.Equal(0, filter.Dropped);
    }
}
