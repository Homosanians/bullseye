using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1h D9: unknown faces grouped by likeness at the match threshold, so a person seen many times is named once. Since 
/// two groups join only when alike on average over every pair of their faces (average link), and two groups of several tracks only
/// through two core faces (each alike to faces of at least two other tracks), so a chain of neighbours or one bridge face never makes one
/// group. A group is a computed view, never a person. Vectors are made up; no real face.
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
    public void Faces_alike_to_each_other_at_the_threshold_are_one_group()
    {
        // a, b and c are alike to each other; d to none of them.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t2", Unit(1, 0.3f, 0));
        UnknownFace c = Face("f3", "t3", Unit(1, 0, 0.3f));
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

    private static FaceSplit Split(string[] kept, string[] apart) =>
        new("s1", kept.ToHashSet(StringComparer.Ordinal), apart.ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void The_two_sides_of_a_split_are_never_linked_however_alike()
    {
        // Split off: a, b, c and d are alike, but c and d were split off from a and b: two groups.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t2", Unit(1, 0.1f, 0));
        UnknownFace c = Face("f3", "t3", Unit(1, 0.05f, 0));
        UnknownFace d = Face("f4", "t4", Unit(1, 0.2f, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, b, c, d], threshold: 0.5, [Split(["t1", "t2"], ["t3", "t4"])]);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.Faces.Select(face => face.Id).Order().SequenceEqual(["f1", "f2"]));
        Assert.Contains(groups, group => group.Faces.Select(face => face.Id).Order().SequenceEqual(["f3", "f4"]));
    }

    [Fact]
    public void A_face_seen_later_joins_the_side_it_is_most_alike_and_never_bridges_the_two()
    {
        // e is alike to both sides at the threshold, most alike to d: it joins d, and a stays apart.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace d = Face("f4", "t4", Unit(0, 1, 0));
        UnknownFace e = Face("f5", "t5", Unit(0.6f, 1, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, d, e], threshold: 0.4, [Split(["t1"], ["t4"])]);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.Faces.Select(face => face.Id).Order().SequenceEqual(["f4", "f5"]));
        Assert.Contains(groups, group => group.Faces.Select(face => face.Id).SequenceEqual(["f1"]));
    }

    [Fact]
    public void Without_a_split_a_face_between_two_unlike_faces_joins_the_one_it_is_most_alike()
    {
        // e is alike to a and to d, but a and d are unlike: e joins d, the most alike, and a stays apart, as with the split.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace d = Face("f4", "t4", Unit(0, 1, 0));
        UnknownFace e = Face("f5", "t5", Unit(0.6f, 1, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, d, e], threshold: 0.4);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.Faces.Select(face => face.Id).Order().SequenceEqual(["f4", "f5"]));
    }

    [Fact]
    public void A_named_side_still_holds_its_split_and_the_other_side_never_looks_like_them()
    {
        // t1 was named Person A after t4 was split off from it; e, Person A again, is most alike to t1: it never joins t4.
        UnknownFace named = Face("f1", "t1", Unit(1, 0, 0)) with { NamedAs = "person-a" };
        UnknownFace apart = Face("f4", "t4", Unit(0.6f, 1, 0));
        UnknownFace e = Face("f5", "t5", Unit(1, 0.2f, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([named, apart, e], threshold: 0.4, [Split(["t1"], ["t4"])]);

        UnknownGroup theirs = groups.Single(group => group.Faces.Any(face => face.Id == "f4"));
        Assert.Equal(["f4"], theirs.Faces.Select(face => face.Id));
        Assert.Null(theirs.NamedAs);
        Assert.Contains("person-a", theirs.SplitFrom);
        Assert.Equal("person-a", groups.Single(group => group.Faces.Any(face => face.Id == "f5")).NamedAs);
    }

    [Fact]
    public void A_side_past_the_window_still_holds_its_split()
    {
        UnknownFace apart = Face("f4", "t4", Unit(0.6f, 1, 0));
        UnknownFace e = Face("f5", "t5", Unit(1, 0.2f, 0));
        UnknownFace old = Face("f1", "t1", Unit(1, 0, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([apart, e], threshold: 0.4, [Split(["t1"], ["t4"])], beyond: [old]);

        Assert.Equal(2, groups.Count);
        Assert.DoesNotContain(groups, group => group.Faces.Any(face => face.Id == "f1"));
    }

    [Fact]
    public void A_named_face_still_says_whom_a_split_group_looks_like()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace named = Face("f2", "t2", Unit(1, 0.1f, 0)) with { NamedAs = "person-a" };

        UnknownGroup group = Assert.Single(UnknownGrouping.Group([a, named], threshold: 0.5, [Split(["t9"], ["t1"])]));

        Assert.Equal("person-a", group.NamedAs);
    }

    // ---------- Average link and core faces (one group of 57 mixed sightings) ----------

    [Fact]
    public void A_lone_face_alike_to_two_groups_does_not_merge_them()
    {
        UnknownFace[] first = [.. Enumerable.Range(0, 3).Select(i => Face($"p{i}", $"tp{i}", Unit(1, 0.05f * i, 0, 0)))];
        UnknownFace[] second = [.. Enumerable.Range(0, 3).Select(i => Face($"q{i}", $"tq{i}", Unit(0, 0.05f * i, 1, 0)))];
        UnknownFace bridge = Face("x1", "tx", Unit(1, 0, 1, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([.. first, bridge, .. second], threshold: 0.6);

        Assert.DoesNotContain(groups, group => group.Faces.Any(face => face.Id.StartsWith('p')) && group.Faces.Any(face => face.Id.StartsWith('q')));
    }

    [Fact]
    public void A_chain_of_faces_each_alike_to_the_next_splits_instead_of_making_one_mega_group()
    {
        // Twelve faces 8 degrees apart: each alike to the next, the ends 88 degrees apart. Single link made them one group.
        UnknownFace[] chain = [.. Enumerable.Range(0, 12).Select(i =>
        {
            double angle = i * 8 * Math.PI / 180;
            return Face($"c{i:00}", $"t{i:00}", Unit((float)Math.Cos(angle), (float)Math.Sin(angle), 0));
        })];

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group(chain, threshold: Math.Cos(10 * Math.PI / 180));

        Assert.True(groups.Count >= 3);
        Assert.DoesNotContain(groups, group => group.Faces.Any(face => face.Id == "c00") && group.Faces.Any(face => face.Id == "c11"));
    }

    [Fact]
    public void A_bridge_face_alike_to_two_crops_of_one_track_is_no_core_face_and_never_merges_two_groups()
    {
        // PR 552 review: the core rule counts other tracks, not crops. Axes: 0 shared by every face (cosine 0.45 between any two), 1 the
        // first group's, 2 the second's, 3 the bridge's. The two groups are alike enough on average (0.51 at 0.5) and the only links
        // between them are from x to two crops of one track, ty: x is alike to one other track alone, so it is no core face.
        float s = (float)Math.Sqrt(0.45), r = (float)Math.Sqrt(0.55), h = (float)Math.Sqrt(0.275);
        UnknownFace x = Face("x1", "tx", [s, 0, 0, r]);
        UnknownFace x2 = Face("x2", "tx", [s, r, 0, 0]);
        UnknownFace p = Face("p1", "tp", [s, r, 0, 0]);
        UnknownFace y1 = Face("y1", "ty", [s, 0, h, h]);
        UnknownFace y1b = Face("y3", "ty", [s, 0, h, h]);
        UnknownFace y2 = Face("y2", "ty", [s, 0, r, 0]);
        UnknownFace q = Face("q1", "tq", [s, 0, r, 0]);

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([x, x2, p, y1, y1b, y2, q], threshold: 0.5);

        Assert.Equal(2, groups.Count);
        Assert.Contains(groups, group => group.Faces.Select(face => face.ObjectId).Distinct().Order().SequenceEqual(["tp", "tx"]));
        Assert.Contains(groups, group => group.Faces.Select(face => face.ObjectId).Distinct().Order().SequenceEqual(["tq", "ty"]));
    }

    [Fact]
    public void Two_tracks_seen_at_the_same_moment_on_one_camera_are_never_one_group()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddHours(1);
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0)) with { Seen = now };
        UnknownFace b = Face("f2", "t2", Unit(1, 0.01f, 0)) with { Seen = now.AddMilliseconds(200) };
        UnknownFace later = Face("f3", "t3", Unit(1, 0.02f, 0)) with { Seen = now.AddMinutes(5) };

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, b, later], threshold: 0.5);

        Assert.Equal(2, groups.Count);
        Assert.DoesNotContain(groups, group => group.Faces.Any(face => face.Id == "f1") && group.Faces.Any(face => face.Id == "f2"));
    }

    [Fact]
    public void The_crops_of_one_track_stay_together_under_average_link()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t1", Unit(0.8f, 0.6f, 0));
        UnknownFace c = Face("f3", "t2", Unit(1, 0.1f, 0));

        UnknownGroup group = Assert.Single(UnknownGrouping.Group([a, b, c], threshold: 0.7));

        Assert.Equal(2, group.Tracks);
    }
}
