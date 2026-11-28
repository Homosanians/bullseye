using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// Which faces of a group of unknown faces become one person's samples. They must agree with each other at the bar
/// (match threshold plus faces.high_margin) and, when added to someone, with that person's samples too. Made-up unit vectors only.
/// </summary>
public sealed class FaceAgreementTests
{
    private const double Bar = 0.33;

    /// <summary>A made-up face on the plane of axes <paramref name="axis"/> and the next, turned by <paramref name="turn"/>.</summary>
    private static float[] Face(int axis, double turn = 0)
    {
        var vector = new float[8];
        vector[axis] = (float)Math.Cos(turn);
        vector[axis + 1] = (float)Math.Sin(turn);
        return vector;
    }

    private static AgreeingCandidate Candidate(string track, float[] vector, double quality, string model = "arcface") =>
        new(track, vector, model, "1", quality);

    private static GalleryFace Sample(float[] vector, string model = "arcface") => new("person-f", model, "1", vector);

    [Fact]
    public void Faces_added_to_someone_whose_best_is_below_the_bar_to_them_are_all_left_out()
    {
        // The anchor is the face most like Person F's sample, but at 0.315 it is under the bar: nothing is theirs to add.
        AgreeingCandidate[] faces = [Candidate("between", Face(1, 1.25), 0.5), Candidate("two-a", Face(2), 0.8), Candidate("two-b", Face(2, 0.05), 0.75)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1))]);

        Assert.Empty(agreed.Tracks);
        Assert.Equal(["between", "two-a", "two-b"], agreed.LeftOut.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_face_added_to_someone_scores_the_bar_to_them_not_only_to_the_anchor()
    {
        // The face between agrees with the anchor (0.35) but is only 0.31 to Person F's sample: it is left out with person 2's face.
        AgreeingCandidate[] faces = [Candidate("one", Face(1, 0.05), 0.9), Candidate("between", Face(1, 1.26), 0.5), Candidate("two-a", Face(2), 0.8)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1))]);

        Assert.Equal(["one"], agreed.Tracks);
        Assert.Equal(["between", "two-a"], agreed.LeftOut.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_face_more_like_the_faces_left_out_than_like_the_person_is_left_out_too()
    {
        // The face between is 0.41 to Person F's sample, over the bar, but 0.95 to person 2's faces: it is person 2's, not Person F's,
        // and as their sample it would name person 2 as Person F. Nothing is added.
        AgreeingCandidate[] faces = [Candidate("between", Face(1, 1.25), 0.5), Candidate("two-a", Face(2), 0.8), Candidate("two-b", Face(2, 0.05), 0.75)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1, 0.1))]);

        Assert.Empty(agreed.Tracks);
        Assert.Equal(["between", "two-a", "two-b"], agreed.LeftOut.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_gallery_of_two_models_compares_a_face_only_with_its_own_model()
    {
        // Person F has an arcface sample on axis 1 and another model's sample on axis 2: an arcface face on axis 2 is not theirs.
        AgreeingCandidate[] faces = [Candidate("one", Face(1), 0.9), Candidate("two", Face(2), 0.95)];

        Agreement agreed = FaceAgreement.Agree(faces, Bar, 5, [Sample(Face(1)), Sample(Face(2), model: "other")]);

        Assert.Equal(["one"], agreed.Tracks);
        Assert.Equal(["two"], agreed.LeftOut);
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
