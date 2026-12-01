using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1h Task 6 (D4, D5 and the 2026-11-24 amendment): matching a track's face crops against the enrolled galleries, and the middle tier.
/// Vectors are synthetic: each synthetic person is one axis, a crop of them a unit vector at a chosen cosine to it. No real face.
/// </summary>
public sealed class FaceMatchingTests
{
    private const double Threshold = 0.28;
    private const string Model = "arcface-mbf-w600k", Version = "1";
    private const int Dim = 8;

    [Fact]
    public void An_enrolled_person_above_threshold_is_named_with_method_face()
    {
        FaceDecision decision = MiddleTier.Decide([Crop("c1", person: 0, cosine: 0.6)], Gallery(("ann", 0), ("bob", 1)), Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(MiddleTier.FaceMethod, decision.Method);
        Assert.Equal(0.6, decision.Confidence, 6);
        Assert.Equal(["c1"], decision.Crops);
    }

    [Fact]
    public void A_face_below_threshold_stays_unknown()
    {
        FaceDecision decision = MiddleTier.Decide([Crop("c1", person: 0, cosine: Threshold - MiddleTier.SuggestMargin - 0.01)], Gallery(("ann", 0)), Threshold);

        Assert.Equal(FaceOutcome.Unknown, decision.Outcome);
        Assert.Null(decision.IdentityId);
        Assert.Null(decision.Method);
        Assert.Empty(decision.Crops);
    }

    [Fact]
    public void Small_crops_never_name_or_suggest_alone_or_in_agreement()
    {
        // Below faces.min_size (the owner's 80, against false matches): small crops only link a track, whatever they score.
        FaceCrop one = Crop("c1", person: 0, cosine: 0.9) with { Small = true, Body = 0.8, BodyLinked = true, Job = "j1" };
        FaceCrop two = Crop("c2", person: 0, cosine: 0.8) with { Small = true, Body = 0.75, BodyLinked = true, Job = "j1" };
        FaceCrop near = Crop("c3", person: 0, cosine: Threshold - 0.02) with { Small = true, Body = 0.8, BodyLinked = true, Job = "j1" };

        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide([one], Gallery(("ann", 0)), Threshold).Outcome);
        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide([one, two], Gallery(("ann", 0)), Threshold).Outcome);
        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide([near], Gallery(("ann", 0)), Threshold).Outcome);
    }

    [Fact]
    public void Small_crops_add_no_certainty_to_a_name()
    {
        FaceCrop large = Crop("big", person: 0, cosine: 0.4) with { Body = 0.8, BodyLinked = true, Job = "j1" };
        FaceCrop small = Crop("small", person: 0, cosine: 0.9) with { Small = true, Body = 0.8, BodyLinked = true, Job = "j1" };

        FaceDecision decision = MiddleTier.Decide([large, small], Gallery(("ann", 0)), Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal(MiddleTier.FaceMethod, decision.Method);
        Assert.Equal(0.4, decision.Confidence, 6);
        Assert.Equal(["big"], decision.Crops);
    }

    [Fact]
    public void The_middle_tier_method_needs_two_large_crops_body_linked_in_one_job()
    {
        FaceCrop one = Crop("c1", person: 0, cosine: 0.4) with { Body = 0.8, BodyLinked = true, Job = "j1" };
        FaceCrop two = Crop("c2", person: 0, cosine: 0.35) with { Body = 0.75, BodyLinked = true, Job = "j1" };

        FaceDecision named = MiddleTier.Decide([one, two], Gallery(("ann", 0)), Threshold);
        Assert.Equal(FaceOutcome.Named, named.Outcome);
        Assert.Equal(MiddleTier.CropsAndBodyMethod, named.Method);
        Assert.Equal(0.4, named.Confidence, 6);
        Assert.Equal(["c1", "c2"], named.Crops);

        // Crops of two jobs were never linked to each other: no agreement across jobs.
        FaceDecision apart = MiddleTier.Decide([one, two with { Job = "j2" }], Gallery(("ann", 0)), Threshold);
        Assert.Equal(MiddleTier.FaceMethod, apart.Method);
        Assert.Equal(["c1"], apart.Crops);

        // Unlinked crops (a tracker switch) do not agree either.
        Assert.Equal(MiddleTier.FaceMethod, MiddleTier.Decide([one, two with { BodyLinked = false }], Gallery(("ann", 0)), Threshold).Method);
    }

    [Fact]
    public void A_suggestion_needs_a_large_face_at_the_threshold_less_five_points()
    {
        // The documented rule: "Might be" only from a face of at least faces.min_size at or above the threshold minus 5 points.
        Assert.Equal(0.05, MiddleTier.SuggestMargin);
        FaceDecision at = MiddleTier.Decide([Crop("c1", person: 0, cosine: Threshold - 0.05 + 1e-6)], Gallery(("ann", 0)), Threshold);
        FaceDecision under = MiddleTier.Decide([Crop("c1", person: 0, cosine: Threshold - 0.05 - 1e-3)], Gallery(("ann", 0)), Threshold);

        Assert.Equal(FaceOutcome.Suggested, at.Outcome);
        Assert.Equal(FaceOutcome.Unknown, under.Outcome);
    }

    [Fact]
    public void Body_links_never_name_and_never_lift_a_face_to_a_suggestion()
    {
        // Body re-ID only says crops belong to one track: many linked crops under the suggestion level stay unknown, and linked crops
        // under the threshold stay a suggestion, never a name.
        FaceCrop[] under = [.. Enumerable.Range(0, 5).Select(n =>
            Crop($"u{n}", person: 0, cosine: Threshold - 0.06) with { Body = 0.95, BodyLinked = true, Job = "j1" })];
        FaceCrop[] near = [.. Enumerable.Range(0, 5).Select(n =>
            Crop($"n{n}", person: 0, cosine: Threshold - 0.02) with { Body = 0.95, BodyLinked = true, Job = "j1" })];

        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide(under, Gallery(("ann", 0)), Threshold).Outcome);
        FaceDecision suggested = MiddleTier.Decide(near, Gallery(("ann", 0)), Threshold);
        Assert.Equal(FaceOutcome.Suggested, suggested.Outcome);
        Assert.Equal(Threshold - 0.02, suggested.Confidence, 6);
    }

    [Fact]
    public void A_middle_tier_near_miss_is_a_suggestion()
    {
        FaceDecision decision = MiddleTier.Decide([Crop("c1", person: 0, cosine: Threshold - 0.02)], Gallery(("ann", 0)), Threshold);

        Assert.Equal(FaceOutcome.Suggested, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(MiddleTier.FaceMethod, decision.Method);
        Assert.Equal(Threshold - 0.02, decision.Confidence, 6);
    }

    [Fact]
    public void The_best_gallery_member_scores_a_person_and_no_mean_vector_is_formed()
    {
        // Two samples of one person, along two axes; the crop lies on the second. A mean of the samples would score it 0.707 * 0.6; the
        // best member scores it 0.6.
        GalleryFace[] gallery = [Sample("ann", 0), Sample("ann", 1)];
        FaceCrop crop = Crop("c1", person: 1, cosine: 0.6);

        IReadOnlyList<IdentityScore> scores = FaceMatcher.Scores(crop, gallery);

        IdentityScore ann = Assert.Single(scores);
        Assert.Equal(0.6, ann.Score, 6);

        // A track's crops are scored apart, the best one leading: a sharp crop's score is not dragged down by a soft one. Two usable
        // crops and only one agreeing: the track's vote names no one, and the best crop still suggests its person.
        FaceDecision decision = MiddleTier.Decide([Crop("soft", person: 0, cosine: 0.1), crop], gallery, Threshold);
        Assert.Equal(FaceOutcome.Suggested, decision.Outcome);
        Assert.Equal(0.6, decision.Confidence, 6);
        Assert.Equal(["c1"], decision.Crops);
    }

    // ---------- The track's vote ----------

    [Fact]
    public void Two_agreeing_crops_name_the_person()
    {
        FaceDecision decision = MiddleTier.Decide(
            [Crop("c1", person: 0, cosine: 0.40), Crop("c2", person: 0, cosine: 0.35), Crop("c3", person: 0, cosine: 0.2)],
            Gallery(("ann", 0), ("bob", 1)), Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(0.40, decision.Confidence, 6);
        Assert.Equal(["c1"], decision.Crops);
    }

    [Fact]
    public void One_lucky_crop_among_disagreeing_ones_names_no_one()
    {
        // One crop looks like Ann; three of the track look like no one enrolled, or a little like Bob. The lucky crop may only suggest.
        FaceCrop lucky = Crop("lucky", person: 0, cosine: 0.45);
        FaceCrop[] others = [.. Enumerable.Range(0, 3).Select(n => Crop($"o{n}", person: 1, cosine: 0.2))];

        FaceDecision decision = MiddleTier.Decide([.. others, lucky], Gallery(("ann", 0), ("bob", 1)), Threshold);

        Assert.Equal(FaceOutcome.Suggested, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(["lucky"], decision.Crops);
    }

    [Fact]
    public void Two_crops_over_the_threshold_still_name_no_one_when_the_rest_of_the_track_outweighs_them()
    {
        // Two soft crops just over the threshold against a sharp one far under it: weighted by quality, the track does not agree.
        FaceCrop[] crops =
        [
            Crop("s1", person: 0, cosine: 0.31) with { Quality = 0.15 },
            Crop("s2", person: 0, cosine: 0.31) with { Quality = 0.15 },
            Crop("sharp", person: 0, cosine: 0.05) with { Quality = 0.8 },
        ];

        Assert.NotEqual(FaceOutcome.Named, MiddleTier.Decide(crops, Gallery(("ann", 0)), Threshold).Outcome);
        Assert.Equal(FaceOutcome.Named, MiddleTier.Decide(crops[..2], Gallery(("ann", 0)), Threshold).Outcome);
    }

    [Fact]
    public void A_single_usable_crop_still_names_when_it_is_clear()
    {
        // The track's only usable crop: a small one and an unclear one beside it are not usable, so they neither agree nor disagree.
        FaceCrop clear = Crop("clear", person: 0, cosine: 0.5);
        FaceCrop small = Crop("small", person: 1, cosine: 0.9) with { Small = true };
        FaceCrop unclear = Crop("unclear", person: 1, cosine: 0.9) with { Quality = 0.01 };

        FaceDecision decision = MiddleTier.Decide([small, unclear, clear], Gallery(("ann", 0), ("bob", 1)), Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(["clear"], decision.Crops);

        // At the threshold itself, as before: ties count.
        Assert.Equal(FaceOutcome.Named, MiddleTier.Decide([Crop("at", person: 0, cosine: Threshold)], Gallery(("ann", 0)), Threshold).Outcome);
    }

    [Fact]
    public void Two_people_each_with_two_agreeing_crops_are_settled_by_the_weighted_vote()
    {
        // Ann's two crops are sharper and nearer than Bob's: Ann leads the vote. Each crop counts against the other person, so both
        // sums are low, and the name rests on the leader's best crop.
        FaceCrop[] crops =
        [
            Crop("a1", person: 0, cosine: 0.7) with { Quality = 0.8 },
            Crop("a2", person: 0, cosine: 0.65) with { Quality = 0.8 },
            Crop("b1", person: 1, cosine: 0.3) with { Quality = 0.2 },
            Crop("b2", person: 1, cosine: 0.3) with { Quality = 0.2 },
        ];

        FaceDecision decision = MiddleTier.Decide(crops, Gallery(("ann", 0), ("bob", 1)), Threshold);

        Assert.Equal(FaceOutcome.Named, decision.Outcome);
        Assert.Equal("ann", decision.IdentityId);
        Assert.Equal(0.7, decision.Confidence, 6);
    }

    [Fact]
    public void Vectors_of_another_model_are_never_compared()
    {
        FaceCrop crop = Crop("c1", person: 0, cosine: 0.9) with { Model = "arcface-r50-w600k" };

        Assert.Empty(FaceMatcher.Scores(crop, Gallery(("ann", 0))));
        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide([crop], Gallery(("ann", 0)), Threshold).Outcome);
    }

    [Fact]
    public void An_empty_gallery_names_no_one()
    {
        Assert.Equal(FaceOutcome.Unknown, MiddleTier.Decide([Crop("c1", person: 0, cosine: 1)], [], Threshold).Outcome);
    }

    private static GalleryFace[] Gallery(params (string Identity, int Axis)[] people) => [.. people.Select(each => Sample(each.Identity, each.Axis))];

    private static GalleryFace Sample(string identity, int axis)
    {
        float[] vector = new float[Dim];
        vector[axis] = 1;
        return new GalleryFace(identity, Model, Version, vector);
    }

    /// <summary>A unit vector at <paramref name="cosine"/> to the axis of <paramref name="person"/>, the rest on the last axis.</summary>
    private static FaceCrop Crop(string id, int person, double cosine)
    {
        float[] vector = new float[Dim];
        vector[person] = (float)cosine;
        vector[Dim - 1] = (float)Math.Sqrt(1 - (cosine * cosine));
        return new FaceCrop(id, vector, Model, Version, Quality: 0.5);
    }
}
