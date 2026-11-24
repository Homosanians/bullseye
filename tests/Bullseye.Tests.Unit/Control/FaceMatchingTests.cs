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
    public void The_middle_tier_names_only_with_two_agreeing_crops()
    {
        // Small faces (below faces.min_size) never name alone: one body-linked small crop above the threshold is a suggestion.
        FaceCrop one = Crop("c1", person: 0, cosine: 0.4) with { Small = true, Body = 0.8, BodyLinked = true };
        FaceDecision alone = MiddleTier.Decide([one], Gallery(("ann", 0)), Threshold);
        Assert.Equal(FaceOutcome.Suggested, alone.Outcome);

        // Two body-linked crops agreeing on one person name them, with the middle tier's method and the best crop's score.
        FaceCrop two = Crop("c2", person: 0, cosine: 0.35) with { Small = true, Body = 0.75, BodyLinked = true };
        FaceDecision named = MiddleTier.Decide([one, two], Gallery(("ann", 0)), Threshold);
        Assert.Equal(FaceOutcome.Named, named.Outcome);
        Assert.Equal("ann", named.IdentityId);
        Assert.Equal(MiddleTier.CropsAndBodyMethod, named.Method);
        Assert.Equal(0.4, named.Confidence, 6);
        Assert.Equal(["c1", "c2"], named.Crops);

        // Two crops that body re-ID did not link to the track (a tracker switch) do not agree for it.
        FaceDecision unlinked = MiddleTier.Decide([one, two with { BodyLinked = false }], Gallery(("ann", 0)), Threshold);
        Assert.Equal(FaceOutcome.Suggested, unlinked.Outcome);

        // Two linked crops naming two different people agree on no one.
        FaceDecision split = MiddleTier.Decide([one, Crop("c3", person: 1, cosine: 0.4) with { Small = true, Body = 0.8, BodyLinked = true }],
            Gallery(("ann", 0), ("bob", 1)), Threshold);
        Assert.Equal(FaceOutcome.Suggested, split.Outcome);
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

        // A track's crops are scored apart, the best one leading: a sharp crop is not dragged down by a soft one.
        FaceDecision decision = MiddleTier.Decide([Crop("soft", person: 0, cosine: 0.1), crop], gallery, Threshold);
        Assert.Equal(0.6, decision.Confidence, 6);
        Assert.Equal(["c1"], decision.Crops);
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
