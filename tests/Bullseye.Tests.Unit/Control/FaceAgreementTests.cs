using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// And the PR 532 reviews: which faces of a group of unknown faces become one person's samples. Naming: the group's
/// best face anchors and the others must agree with every face kept at the bar (match threshold plus faces.high_margin). Adding to
/// someone: a face is eligible when it scores the match threshold to one of their samples (the matcher's own rule), the most alike
/// anchors, and the others agree within the group at the bar. Made-up unit vectors only.
/// </summary>
public sealed class FaceAgreementTests
{
    private const double Threshold = 0.28;
    private const double Bar = 0.33;

    /// <summary>A made-up face on the plane of axes <paramref name="axis"/> and the next, turned by <paramref name="turn"/>.</summary>
    private static float[] Face(int axis, double turn = 0)
    {
        var vector = new float[8];
        vector[axis] = (float)Math.Cos(turn);
        vector[axis + 1] = (float)Math.Sin(turn);
        return vector;
    }

    /// <summary>A face on axis 1's plane whose cosine to <c>Face(1)</c> is <paramref name="score"/>.</summary>
    private static float[] Scoring(double score) => Face(1, Math.Acos(score));

    private static AgreeingCandidate Candidate(string track, float[] vector, double quality, string model = "arcface") =>
        new(track, vector, model, "1", quality);

    private static GalleryFace Sample(float[] vector, string model = "arcface") => new("person-f", model, "1", vector);

    [Fact]
    public void Two_faces_of_one_visit_at_0_54_and_0_315_to_the_person_are_both_added()
    {
        // The smallest same-person case: one visit, two faces close to each other, one scoring 0.54 and one 0.315 to the gallery.
        AgreeingCandidate[] faces = [Candidate("f1", Scoring(0.54), 0.8), Candidate("f2", Scoring(0.315), 0.7)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1))], Threshold);

        Assert.Equal(["f1", "f2"], agreed.Tracks);
        Assert.Empty(agreed.LeftOut);
        Assert.False(agreed.Incomparable);
    }

    [Fact]
    public void A_group_of_the_same_person_scoring_0_29_to_0_41_is_added()
    {
        // Unknown faces scored under the match threshold when they were seen; added to the person they are, they still enrol.
        AgreeingCandidate[] faces = [Candidate("a", Scoring(0.29), 0.9), Candidate("b", Scoring(0.33), 0.8), Candidate("c", Scoring(0.37), 0.7),
            Candidate("d", Scoring(0.41), 0.6)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1))], Threshold);

        Assert.Equal(["a", "b", "c", "d"], agreed.Tracks.Order(StringComparer.Ordinal));
        Assert.Empty(agreed.LeftOut);
    }

    [Fact]
    public void Faces_under_the_match_threshold_to_the_person_are_never_added_even_through_a_face_between()
    {
        // Person 2's faces score 0.1 at most to Person F's sample: never eligible, though the face between (0.41 to Person F, 0.95 to
        // person 2) is. The face between itself is added: alike enough to both, only a person's eye tells (next PR: per-face checks).
        AgreeingCandidate[] faces = [Candidate("between", Face(1, 1.25), 0.5), Candidate("two-a", Face(2), 0.8), Candidate("two-b", Face(2, 0.05), 0.75)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1, 0.1))], Threshold);

        Assert.Equal(["between"], agreed.Tracks);
        Assert.Equal(["two-a", "two-b"], agreed.LeftOut.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Faces_added_to_someone_must_agree_with_the_most_alike_face_within_the_group()
    {
        // Both score the threshold to Person F, but they are 0.2 alike to each other: the one most like Person F is kept.
        AgreeingCandidate[] faces = [Candidate("near", Face(1, 0.2), 0.6), Candidate("far", Face(1, -1.17), 0.9)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1))], Threshold);

        Assert.Equal(["near"], agreed.Tracks);
        Assert.Equal(["far"], agreed.LeftOut);
    }

    [Fact]
    public void A_person_whose_samples_are_all_of_another_model_is_incomparable_and_nothing_is_added()
    {
        AgreeingCandidate[] faces = [Candidate("one", Face(1), 0.9)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1), model: "other")], Threshold);

        Assert.True(agreed.Incomparable);
        Assert.Empty(agreed.Tracks);
    }

    [Fact]
    public void A_gallery_of_two_models_compares_a_face_only_with_its_own_model()
    {
        // Person F has an arcface sample on axis 1 and another model's sample on axis 2: an arcface face on axis 2 is not theirs.
        AgreeingCandidate[] faces = [Candidate("one", Face(1), 0.9), Candidate("two", Face(2), 0.95)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1)), Sample(Face(2), model: "other")], Threshold);

        Assert.Equal(["one"], agreed.Tracks);
        Assert.Equal(["two"], agreed.LeftOut);
    }

    [Fact]
    public void A_face_exactly_at_the_threshold_and_the_bar_counts()
    {
        // Ties count, as the matcher's own rule (a score at the threshold names).
        AgreeingCandidate[] faces = [Candidate("anchor", Face(1), 0.9), Candidate("tie", Scoring(Bar), 0.8)];
        double tie = FaceMatcher.Cosine(Scoring(Bar), Face(1));

        Agreement agreed = FaceAgreement.Agree(faces, tie, 5, [Sample(Face(1))], tie);

        Assert.Equal(["anchor", "tie"], agreed.Tracks);
    }

    [Fact]
    public void At_most_five_agreeing_faces_are_kept_and_the_rest_are_not_counted_as_left_out()
    {
        AgreeingCandidate[] faces = [.. Enumerable.Range(0, 7).Select(n => Candidate($"t{n}", Face(1, n * 0.01), 0.9 - (n * 0.01)))];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5);

        Assert.Equal(["t0", "t1", "t2", "t3", "t4"], agreed.Tracks);
        Assert.Empty(agreed.LeftOut);
    }

    [Fact]
    public void Without_a_person_the_group_s_best_face_anchors_and_faces_that_disagree_with_it_are_left_out()
    {
        AgreeingCandidate[] faces = [Candidate("one-a", Face(1), 0.95), Candidate("one-b", Face(1, 0.1), 0.85), Candidate("between", Face(1, 1.25), 0.5),
            Candidate("two", Face(2), 0.8)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5);

        Assert.Equal(["one-a", "one-b"], agreed.Tracks);
        Assert.Equal(["between", "two"], agreed.LeftOut.Order(StringComparer.Ordinal));
    }
}
