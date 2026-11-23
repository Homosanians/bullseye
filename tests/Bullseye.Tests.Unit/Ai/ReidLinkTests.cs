using Bullseye.Ai.Domain.Faces;
using static Bullseye.Tests.Unit.Ai.ReidVectors;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 5 (amendment 2026-11-24): the link rule, a score at or above T and a margin of 0.1 over the next live track.</summary>
public sealed class ReidLinkTests
{
    private const double T = 0.67;

    // Person A along axis 0; person B along a direction at cosine 0.3 to A (two people in different clothes, as the spike saw).
    private static readonly float[] PersonA = Vec((0, 1));
    private static readonly float[] PersonB = Vec((0, 0.3), (1, Math.Sqrt(0.91)));

    // xUnit makes a new instance for each test, so each test hands out its own axes from 30 up, whatever ran before it.
    // Axes 0 and 1 are the people's, 20 to 22 the margin test's.
    private int _nextAxis = 30;

    /// <summary>A crop of a person: cosine <paramref name="c"/> to the person's direction, the rest on an axis no other crop of the test uses.</summary>
    private float[] Crop(float[] person, double c = 0.88)
    {
        int own = _nextAxis++;
        var vector = new float[Dim];
        for (int i = 0; i < Dim; i++)
        {
            vector[i] = (float)(c * person[i]);
        }

        vector[own] += (float)Math.Sqrt(1 - (c * c));
        return vector;
    }

    private ReidGallery GalleryOf(float[] person, int crops = 5)
    {
        var gallery = new ReidGallery();
        for (int i = 0; i < crops; i++)
        {
            gallery.Admit(Crop(person));
        }

        return gallery;
    }

    [Fact]
    public void The_osnet_model_has_a_threshold_and_an_unknown_model_has_none()
    {
        Assert.Equal(T, BodyReid.ThresholdOf(BodyReid.OsnetX025)!.Value, 9);
        Assert.Null(BodyReid.ThresholdOf("some-other-reid"));
    }

    [Fact]
    public void A_crop_from_another_person_in_a_switched_track_scores_low()
    {
        ReidGallery a = GalleryOf(PersonA);

        ReidLinkResult result = ReidLink.Decide(Crop(PersonB), [new ReidTrack("a", a)], T);

        Assert.Null(result.Track);
        Assert.True(result.Score < T);
    }

    [Fact]
    public void The_same_person_alone_in_the_scene_links_with_no_margin_to_beat()
    {
        ReidLinkResult result = ReidLink.Decide(Crop(PersonA), [new ReidTrack("a", GalleryOf(PersonA))], T);

        Assert.Equal("a", result.Track);
        Assert.Null(result.Margin);
        Assert.True(result.Score >= T);
    }

    [Fact]
    public void A_score_below_T_never_links_however_far_ahead()
    {
        // A crop at cosine 0.75 to A scores about 0.66 against A's crops (0.75 x 0.88), and nothing against B.
        ReidLinkResult result = ReidLink.Decide(Crop(PersonA, 0.75), [new ReidTrack("a", GalleryOf(PersonA)), new ReidTrack("b", GalleryOf(PersonB))], T);

        Assert.Null(result.Track);
        Assert.True(result.Margin > 0.1);
    }

    [Fact]
    public void A_margin_under_0_1_over_the_next_live_track_does_not_link()
    {
        var near = new ReidGallery();
        near.Admit(Vec((0, 0.85), (20, Math.Sqrt(1 - (0.85 * 0.85)))));
        var nearer = new ReidGallery();
        nearer.Admit(Vec((0, 0.78), (21, Math.Sqrt(1 - (0.78 * 0.78)))));
        var farther = new ReidGallery();
        farther.Admit(Vec((0, 0.74), (22, Math.Sqrt(1 - (0.74 * 0.74)))));

        ReidLinkResult close = ReidLink.Decide(PersonA, [new ReidTrack("near", near), new ReidTrack("other", nearer)], T);
        ReidLinkResult clear = ReidLink.Decide(PersonA, [new ReidTrack("near", near), new ReidTrack("other", farther)], T);

        Assert.Null(close.Track);
        Assert.Equal(0.07, close.Margin!.Value, 5);
        Assert.Equal("near", clear.Track);
        Assert.Equal(0.11, clear.Margin!.Value, 5);
    }

    [Fact]
    public void A_track_with_an_empty_gallery_is_passed_over()
    {
        ReidLinkResult result = ReidLink.Decide(Crop(PersonA), [new ReidTrack("a", GalleryOf(PersonA)), new ReidTrack("new", new ReidGallery())], T);

        Assert.Equal("a", result.Track);
        Assert.Null(result.Margin);
    }

    [Fact]
    public void In_a_two_person_scene_neither_person_is_linked_to_the_other()
    {
        var tracks = new[] { new ReidTrack("a", GalleryOf(PersonA, 2)), new ReidTrack("b", GalleryOf(PersonB, 2)) };
        var seen = new List<(string Person, string? Track)>();

        // The two walk past each other: their crops come in turn, each linked to a track and then admitted to that track only.
        for (int i = 0; i < 20; i++)
        {
            (string person, float[] crop) = i % 2 == 0 ? ("a", Crop(PersonA)) : ("b", Crop(PersonB));
            ReidLinkResult result = ReidLink.Decide(crop, tracks, T);
            seen.Add((person, result.Track));
            if (result.Track is { } linked)
            {
                tracks.Single(track => track.Id == linked).Gallery.Admit(crop);
            }
        }

        Assert.All(seen, pair => Assert.Equal(pair.Person, pair.Track));
        Assert.All(tracks[0].Gallery.Vectors, vector => Assert.True(Cosine(vector, PersonA) > 0.8));
        Assert.All(tracks[1].Gallery.Vectors, vector => Assert.True(Cosine(vector, PersonB) > 0.8));

        // A look-alike between the two scores at or above T against both, but by no margin: linked to neither.
        float[] between = Vec((0, 1 + 0.3), (1, Math.Sqrt(0.91)));
        ReidLinkResult alike = ReidLink.Decide(between, tracks, T);
        Assert.Null(alike.Track);
        Assert.True(alike.Score >= T);
        Assert.True(alike.Margin < 0.1);
    }

    [Fact]
    public void A_score_of_exactly_T_links_and_a_margin_of_exactly_0_1_links()
    {
        // As doubles: 0.8 - 0.7 is the nearest double at or above 0.1, 0.79 - 0.7 is below it.
        Assert.Equal("a", ReidLink.Decide([("a", T)], T).Track);
        Assert.Null(ReidLink.Decide([("a", Math.BitDecrement(T))], T).Track);
        Assert.Equal("a", ReidLink.Decide([("a", 0.8), ("b", 0.7)], T).Track);
        Assert.Null(ReidLink.Decide([("a", 0.79), ("b", 0.7)], T).Track);
    }

    [Fact]
    public void A_crop_vector_with_nan_is_refused()
    {
        float[] crop = Crop(PersonA);
        crop[3] = float.NaN;

        Assert.Throws<ArgumentException>(() => ReidLink.Decide(crop, [new ReidTrack("a", GalleryOf(PersonA))], T));
    }
}
