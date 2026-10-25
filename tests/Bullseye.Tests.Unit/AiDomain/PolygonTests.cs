using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class PolygonTests
{
    // A "U" shape open at the top: the notch is the square x 0.4..0.6, y 0.0..0.6.
    private static Polygon UShape() => new(
    [
        (0.1f, 0.1f), (0.4f, 0.1f), (0.4f, 0.6f), (0.6f, 0.6f), (0.6f, 0.1f), (0.9f, 0.1f), (0.9f, 0.9f), (0.1f, 0.9f),
    ]);

    [Fact]
    public void A_point_inside_a_concave_polygon_is_inside()
    {
        Assert.True(UShape().Contains(0.2f, 0.5f));
        Assert.True(UShape().Contains(0.5f, 0.8f));
    }

    [Fact]
    public void A_point_in_the_notch_of_a_concave_polygon_is_outside()
    {
        Assert.False(UShape().Contains(0.5f, 0.3f));
        Assert.False(UShape().Contains(0.95f, 0.5f));
    }

    [Fact]
    public void A_point_on_an_edge_is_inside()
    {
        var square = new Polygon([(0.2f, 0.2f), (0.8f, 0.2f), (0.8f, 0.8f), (0.2f, 0.8f)]);

        Assert.True(square.Contains(0.5f, 0.2f));
        Assert.True(square.Contains(0.8f, 0.5f));
        Assert.True(square.Contains(0.2f, 0.2f));
    }

    [Fact]
    public void A_polygon_with_fewer_than_three_or_more_than_thirty_two_points_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Polygon([(0f, 0f), (1f, 1f)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Polygon([.. Enumerable.Range(0, 33).Select(i => (i / 40f, (i % 2) * 0.5f))]));
        Assert.NotNull(new Polygon([.. Enumerable.Range(0, 32).Select(i => (i / 40f, (i % 2) * 0.5f))]));
    }

    [Fact]
    public void A_point_outside_the_picture_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Polygon([(0f, 0f), (1.5f, 0f), (1f, 1f)]));
    }
}
