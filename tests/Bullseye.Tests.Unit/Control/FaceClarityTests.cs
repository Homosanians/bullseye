using Bullseye.Ai.Domain.Faces;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The recognition floor (names on hats, the backs of heads and things that are not faces): a face under
/// <see cref="FaceClarity.LeastQuality"/> never names, suggests or joins a group of unknown faces. Vectors are made up; no real face.
/// </summary>
public sealed class FaceClarityTests
{
    private const string Model = "arcface", Version = "1";
    private const int Dim = 4;
    private const double Threshold = 0.28;

    [Fact]
    public void The_floor_is_inclusive_and_under_the_sample_floor()
    {
        Assert.True(FaceClarity.IsClear(FaceClarity.LeastQuality));
        Assert.False(FaceClarity.IsClear(FaceClarity.LeastQuality - 0.0001));
        Assert.False(FaceClarity.IsClear(double.NaN));
        Assert.True(FaceClarity.LeastQuality < FaceEnrolment.LeastQuality);
    }

    [Fact]
    public void The_floor_is_the_score_of_its_reference_face()
    {
        // 52 px high, half as sharp as the scale, slightly turned, a detector score of 0.75: just clear.
        double reference = FaceQuality.Score(52, FaceQuality.SharpnessScale / 2, 0.15, 0.75);
        Assert.InRange(reference, FaceClarity.LeastQuality, FaceClarity.LeastQuality + 0.01);

        // A sharp frontal 64 px face is clear; a blurred, turned 40 px one is not.
        Assert.True(FaceClarity.IsClear(FaceQuality.Score(64, FaceQuality.SharpnessScale, 0.05, 0.9)));
        Assert.False(FaceClarity.IsClear(FaceQuality.Score(40, FaceQuality.SharpnessScale * 0.3, 0.4, 0.7)));
    }

    [Fact]
    public void An_unclear_face_says_its_weakest_part_and_a_clear_one_nothing()
    {
        Assert.Null(FaceClarity.Judge(0.5, new FaceFactors(0.9, 0.9, 0.9, 0.9)));
        Assert.Equal(FaceUnclear.Turned, FaceClarity.Judge(0.05, new FaceFactors(0.6, 0.5, 0.2, 0.8)));
        Assert.Equal(FaceUnclear.Unsure, FaceClarity.Judge(0.05, new FaceFactors(0.6, 0.5, 0.7, 0.3)));
        Assert.Equal(FaceUnclear.LowQuality, FaceClarity.Judge(0.05, null));
    }

    // ---------- Naming ----------

    [Fact]
    public void A_good_frontal_face_is_still_named()
    {
        FaceDecision decision = MiddleTier.Decide([Crop("c1", 0, cosine: 0.9, quality: 0.6)], [Sample("ann", 0)], Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
    }

    [Fact]
    public void A_face_under_the_floor_names_and_suggests_no_one_however_alike()
    {
        FaceDecision named = MiddleTier.Decide([Crop("c1", 0, cosine: 0.99, quality: 0.05)], [Sample("ann", 0)], Threshold);
        FaceDecision near = MiddleTier.Decide([Crop("c1", 0, cosine: Threshold - 0.02, quality: 0.05)], [Sample("ann", 0)], Threshold);

        Assert.Equal(FaceDecision.Unknown, named);
        Assert.Equal(FaceDecision.Unknown, near);
    }

    [Fact]
    public void The_floor_holds_at_its_boundary()
    {
        FaceDecision at = MiddleTier.Decide([Crop("c1", 0, 0.9, FaceClarity.LeastQuality)], [Sample("ann", 0)], Threshold);
        FaceDecision under = MiddleTier.Decide([Crop("c1", 0, 0.9, FaceClarity.LeastQuality - 0.0001)], [Sample("ann", 0)], Threshold);

        Assert.Equal(FaceOutcome.Named, at.Outcome);
        Assert.Equal(FaceOutcome.Unknown, under.Outcome);
    }

    [Fact]
    public void A_clear_crop_names_the_track_and_an_unclear_better_match_beside_it_is_not_what_it_rests_on()
    {
        FaceCrop junk = Crop("junk", 1, cosine: 0.99, quality: 0.02);
        FaceCrop clear = Crop("clear", 0, cosine: 0.8, quality: 0.5);

        FaceDecision decision = MiddleTier.Decide([junk, clear], [Sample("ann", 0), Sample("bea", 1)], Threshold);

        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(["clear"], decision.Crops);
    }

    // ---------- Grouping ----------

    [Fact]
    public void Faces_under_the_floor_form_no_group()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0), quality: 0.05);
        UnknownFace b = Face("f2", "t2", Unit(1, 0.05f, 0), quality: 0.04);

        Assert.Empty(UnknownGrouping.Group([a, b], threshold: 0.5));
    }

    [Fact]
    public void A_named_face_under_the_floor_never_says_whom_a_group_looks_like()
    {
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace junk = Face("f2", "t2", Unit(1, 0.05f, 0), quality: 0.05) with { NamedAs = "person-a" };

        UnknownGroup group = Assert.Single(UnknownGrouping.Group([a, junk], threshold: 0.5));

        Assert.Null(group.NamedAs);
        Assert.Empty(group.Linked);
    }

    [Fact]
    public void A_chain_of_faces_alike_only_to_their_neighbours_is_not_one_group()
    {
        // a ~ b and b ~ c, but a and c are unlike: never one group.
        UnknownFace a = Face("f1", "t1", Unit(1, 0, 0));
        UnknownFace b = Face("f2", "t2", Unit(1, 1, 0));
        UnknownFace c = Face("f3", "t3", Unit(0, 1, 0));

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([a, b, c], threshold: 0.6);

        Assert.Equal(2, groups.Count);
        Assert.DoesNotContain(groups, group => group.Faces.Any(face => face.Id == "f1") && group.Faces.Any(face => face.Id == "f3"));
    }

    [Fact]
    public void Two_clearly_different_people_are_two_groups()
    {
        UnknownFace[] first = [.. Enumerable.Range(0, 4).Select(i => Face($"a{i}", $"ta{i}", Unit(1, 0.05f * i, 0)))];
        UnknownFace[] second = [.. Enumerable.Range(0, 4).Select(i => Face($"b{i}", $"tb{i}", Unit(0, 0.05f * i, 1)))];

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group([.. first, .. second], threshold: 0.5);

        Assert.Equal(2, groups.Count);
        Assert.All(groups, group => Assert.Equal(4, group.Tracks));
    }

    [Fact]
    public void One_person_seen_many_times_stays_one_group()
    {
        UnknownFace[] seen = [.. Enumerable.Range(0, 40).Select(i => Face($"f{i:00}", $"t{i:00}", Unit(1, 0.3f * (float)Math.Sin(i), 0.3f * (float)Math.Cos(i))))];

        UnknownGroup group = Assert.Single(UnknownGrouping.Group(seen, threshold: 0.5));

        Assert.Equal(40, group.Tracks);
    }

    [Fact]
    public void Six_hundred_faces_are_grouped_quickly()
    {
        var random = new Random(7);
        UnknownFace[] faces = [.. Enumerable.Range(0, 600).Select(i =>
        {
            float[] vector = [.. Enumerable.Range(0, 64).Select(_ => (float)(random.NextDouble() - 0.5))];
            vector[i % 20] += 4;
            return Face($"f{i:000}", $"t{i:000}", Unit(vector));
        })];
        var clock = System.Diagnostics.Stopwatch.StartNew();

        IReadOnlyList<UnknownGroup> groups = UnknownGrouping.Group(faces, threshold: 0.5);

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.Equal(600, groups.Sum(group => group.Faces.Count));
    }

    private static UnknownFace Face(string id, string track, float[] vector, double quality = 0.8) =>
        new(id, track, "gate", DateTimeOffset.UnixEpoch.AddMinutes(id.Length + id[^1]), quality, vector, Model, Version);

    private static float[] Unit(params float[] values)
    {
        double length = Math.Sqrt(values.Sum(value => (double)value * value));
        return [.. values.Select(value => (float)(value / length))];
    }

    private static GalleryFace Sample(string identity, int axis)
    {
        float[] vector = new float[Dim];
        vector[axis] = 1;
        return new GalleryFace(identity, Model, Version, vector);
    }

    /// <summary>A unit vector at <paramref name="cosine"/> to <paramref name="axis"/>, the rest on the last axis.</summary>
    private static FaceCrop Crop(string id, int axis, double cosine, double quality)
    {
        float[] vector = new float[Dim];
        vector[axis] = (float)cosine;
        vector[Dim - 1] = (float)Math.Sqrt(1 - (cosine * cosine));
        return new FaceCrop(id, vector, Model, Version, quality);
    }
}
