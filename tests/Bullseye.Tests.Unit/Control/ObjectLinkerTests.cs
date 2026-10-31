using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public sealed class ObjectLinkerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 31, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Our_person_and_a_camera_person_overlapping_two_seconds_link_with_their_temporal_iou()
    {
        var ours = new LinkCandidate("ours", "person", T0, T0.AddSeconds(4));
        var theirs = new LinkCandidate("theirs", "person", T0.AddSeconds(2), T0.AddSeconds(6));

        (string id, double score) = Assert.Single(ObjectLinker.Links(ours, [theirs]));

        Assert.Equal("theirs", id);

        // Two seconds shared of six covered.
        Assert.Equal(2.0 / 6.0, score, 6);
    }

    [Fact]
    public void A_person_and_a_vehicle_never_link()
    {
        var ours = new LinkCandidate("ours", "person", T0, T0.AddSeconds(10));
        var theirs = new LinkCandidate("theirs", "vehicle", T0, T0.AddSeconds(10));

        Assert.Empty(ObjectLinker.Links(ours, [theirs]));
        Assert.True(ObjectLinker.LabelsMatch("vehicle", "car"));
        Assert.True(ObjectLinker.LabelsMatch("person", "person"));
        Assert.False(ObjectLinker.LabelsMatch("person", "vehicle"));
    }

    [Fact]
    public void Objects_three_seconds_apart_do_not_link()
    {
        var ours = new LinkCandidate("ours", "person", T0, T0.AddSeconds(1));
        var theirs = new LinkCandidate("theirs", "person", T0.AddSeconds(4), T0.AddSeconds(5));
        var near = new LinkCandidate("near", "person", T0.AddSeconds(2), T0.AddSeconds(3));

        // Three seconds between the end of one and the start of the other: no overlap, and the starts are four seconds apart.
        Assert.Empty(ObjectLinker.Links(ours, [theirs]));

        // Starting within two seconds links even without an overlap, with a score of zero.
        (string id, double score) = Assert.Single(ObjectLinker.Links(ours, [near]));
        Assert.Equal(("near", 0.0), (id, score));
    }
}
