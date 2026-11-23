using Bullseye.Ai.Domain.Faces;
using static Bullseye.Tests.Unit.Ai.ReidVectors;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 5 (amendment 2026-11-24): a person track's bounded gallery of body vectors.</summary>
public sealed class ReidGalleryTests
{
    [Fact]
    public void The_first_vector_is_admitted_and_kept_as_an_anchor()
    {
        var gallery = new ReidGallery();

        Assert.True(gallery.Admit(Vec((0, 1))));

        Assert.Equal(1, gallery.Count);
        Assert.Equal(1, gallery.AnchorCount);
    }

    [Fact]
    public void A_vector_at_or_above_the_admission_cosine_is_not_admitted()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));

        Assert.False(gallery.Admit(At(0, 0.93, 1)));
        Assert.False(gallery.Admit(Vec((0, 1))));
        Assert.True(gallery.Admit(At(0, 0.91, 2)));
        Assert.Equal(2, gallery.Count);
    }

    [Fact]
    public void A_cosine_of_exactly_0_92_is_not_admitted_and_one_just_below_is()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));

        // (23, 4, 4, 8) / 25 has a cosine of 23/25 = 0.92 to axis 0 (in float, 0.92000002).
        float[] exactly = Vec((0, 23), (1, 4), (2, 4), (3, 8));
        Assert.Equal(0.92, Cosine(exactly, Vec((0, 1))), 6);
        Assert.False(gallery.Admit(exactly));
        Assert.True(gallery.Admit(At(0, 0.9199, 4)));
    }

    [Fact]
    public void A_vector_with_nan_is_refused()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));
        float[] nan = Vec((1, 1));
        nan[2] = float.NaN;

        Assert.Throws<ArgumentException>(() => gallery.Admit(nan));
        Assert.Throws<ArgumentException>(() => gallery.Score(nan));
        Assert.Equal(1, gallery.Count);
    }

    [Fact]
    public void The_first_two_admitted_vectors_are_the_anchors()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));
        gallery.Admit(At(0, 0.95, 1));
        gallery.Admit(Vec((2, 1)));
        gallery.Admit(Vec((3, 1)));

        Assert.Equal(3, gallery.Count);
        Assert.Equal(ReidGallery.Anchors, gallery.AnchorCount);
        Assert.Equal(1, Cosine(gallery.Vectors[0], Vec((0, 1))), 5);
        Assert.Equal(1, Cosine(gallery.Vectors[1], Vec((2, 1))), 5);
    }

    [Fact]
    public void A_full_gallery_evicts_its_most_redundant_vector_and_never_an_anchor()
    {
        var gallery = new ReidGallery();
        float[] anchor = Vec((0, 1));
        float[] nearAnchor = At(0, 0.91, 16);
        float[] pairOld = Vec((8, 1));
        float[] pairNew = At(8, 0.9, 9);
        gallery.Admit(anchor);
        gallery.Admit(Vec((1, 1)));
        for (int axis = 2; axis <= 7; axis++)
        {
            gallery.Admit(Vec((axis, 1)));
        }

        gallery.Admit(pairOld);
        gallery.Admit(pairNew);
        Assert.True(gallery.Admit(nearAnchor));
        for (int axis = 10; axis <= 14; axis++)
        {
            gallery.Admit(Vec((axis, 1)));
        }

        Assert.Equal(ReidGallery.Capacity, gallery.Count);

        // The anchor and its near twin are the most alike pair (0.91), but the anchor stays: the twin goes.
        Assert.True(gallery.Admit(Vec((15, 1))));
        Assert.Equal(ReidGallery.Capacity, gallery.Count);
        Assert.Contains(gallery.Vectors, vector => Cosine(vector, anchor) > 0.9999);
        Assert.DoesNotContain(gallery.Vectors, vector => Cosine(vector, nearAnchor) > 0.9999);
        Assert.Contains(gallery.Vectors, vector => Cosine(vector, Vec((15, 1))) > 0.9999);

        // Then the pair at 0.9: equally redundant, so the older one goes.
        Assert.True(gallery.Admit(Vec((17, 1))));
        Assert.DoesNotContain(gallery.Vectors, vector => Cosine(vector, pairOld) > 0.9999);
        Assert.Contains(gallery.Vectors, vector => Cosine(vector, pairNew) > 0.9999);
        Assert.Equal(ReidGallery.Anchors, gallery.AnchorCount);
    }

    [Fact]
    public void Up_to_three_vectors_a_frame_scores_its_best_cosine()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));
        gallery.Admit(Vec((1, 1)));
        gallery.Admit(Vec((2, 1)));

        double? score = gallery.Score(Vec((0, 1), (1, 1)));

        Assert.Equal(1 / Math.Sqrt(2), score!.Value, 5);
    }

    [Fact]
    public void Above_three_vectors_a_frame_scores_the_mean_of_its_best_three_cosines()
    {
        var gallery = new ReidGallery();
        for (int axis = 0; axis < 4; axis++)
        {
            gallery.Admit(Vec((axis, 1)));
        }

        double? score = gallery.Score(Vec((0, 3), (1, 2), (2, 1), (3, 1)));

        Assert.Equal((3 + 2 + 1) / 3.0 / Math.Sqrt(15), score!.Value, 5);
    }

    [Fact]
    public void An_empty_gallery_scores_nothing()
    {
        Assert.Null(new ReidGallery().Score(Vec((0, 1))));
    }

    [Fact]
    public void Vectors_are_normalised_and_kept_apart_never_averaged()
    {
        var gallery = new ReidGallery();
        gallery.Admit([.. Vec((0, 1)).Select(value => value * 5)]);
        gallery.Admit(Vec((1, 1)));

        Assert.Equal(2, gallery.Vectors.Count);
        Assert.Equal(1, Cosine(gallery.Vectors[0], gallery.Vectors[0]), 5);
        Assert.Equal(1, gallery.Score(Vec((0, 1)))!.Value, 5);
        Assert.DoesNotContain(typeof(ReidGallery).GetMethods(), method => method.ReturnType == typeof(float[]));
    }

    [Fact]
    public void A_zero_vector_or_another_length_is_refused()
    {
        var gallery = new ReidGallery();
        gallery.Admit(Vec((0, 1)));

        Assert.Throws<ArgumentException>(() => gallery.Admit(new float[Dim]));
        Assert.Throws<ArgumentException>(() => gallery.Admit(new float[] { 1, 0 }));
        Assert.Throws<ArgumentException>(() => gallery.Score(new float[] { 1, 0 }));
    }
}
