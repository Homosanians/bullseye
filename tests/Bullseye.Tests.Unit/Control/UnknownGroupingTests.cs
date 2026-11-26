using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1h D9: unknown faces grouped by likeness, single-link at the match threshold, so a person seen many times is named once. A group is
/// a computed view, never a person. Vectors are made up; no real face.
/// </summary>
public sealed class UnknownGroupingTests
{
    private static UnknownFace Face(string id, string track, float[] vector, double quality = 0.8, string model = "arcface") =>
        new(id, track, "gate", DateTimeOffset.UnixEpoch.AddMinutes(id[^1]), quality, vector, model, "1");

    private static float[] Unit(params float[] values)
    {
        double length = Math.Sqrt(values.Sum(value => (double)value * value));
        return [.. values.Select(value => (float)(value / length))];
    }

    [Fact]
    public void Faces_alike_at_the_threshold_are_one_group_by_single_link()
    {
        // a and b alike, b and c alike, a and c not: one group of three tracks.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t2", Unit(1, 1, 0));
        UnknownFace c = Face("f3", "t3", Unit(0, 1, 0));
        UnknownFace d = Face("f4", "t4", Unit(0, 0, 1));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, b, c, d], threshold: 0.6);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.Tracks == 3);
        Assert.Contains(groups, group => group.Tracks == 1 && group.Faces.Single().Id == "f4");
    }

    [Fact]
    public void The_crops_of_one_track_are_one_group_counted_once()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t1", Unit(0, 1, 0));

        UnknownGroup group = Assert.Single(UnknownGrouping.Group([a, b], threshold: 0.9));

        Assert.Equal(1, group.Tracks);
        Assert.Equal(2, group.Faces.Count);
    }

    [Fact]
    public void Vectors_of_another_model_are_never_linked()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t2", Unit(1, 0, 0), model: "other");

        Assert.Equal(2, UnknownGrouping.Group([a, b], threshold: 0.5).Count);
    }

    [Fact]
    public void A_group_is_known_by_its_best_face()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0), quality: 0.5);
        UnknownFace b = Face("f2", "t2", Unit(1, 0.1f, 0), quality: 0.9);

        UnknownGroup group = Assert.Single(UnknownGrouping.Group([a, b], threshold: 0.5));

        Assert.Equal("f2", group.Id);
        Assert.Equal("f2", group.Best.Id);
    }
}
