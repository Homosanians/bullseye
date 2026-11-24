using Bullseye.Control.Domain.Faces;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1h Task 7: which face of a sighting may become an enrolment sample. Only a face of at least 80 px (the owner's floor, whatever
/// <c>faces.min_size</c> says) that passes quality; the best of them.
/// </summary>
public sealed class FaceEnrolmentTests
{
    [Fact]
    public void A_face_under_80_px_is_never_a_sample_even_when_min_size_is_lower()
    {
        Assert.Null(FaceEnrolment.Best([new EnrolCandidate("c", 79, Small: false, Quality: 0.9)], minSize: 40));
        Assert.Equal(80, FaceEnrolment.LeastSize(40));
    }

    [Fact]
    public void A_face_under_the_cameras_min_size_is_never_a_sample()
    {
        Assert.Null(FaceEnrolment.Best([new EnrolCandidate("c", 100, Small: false, Quality: 0.9)], minSize: 120));
    }

    [Fact]
    public void A_face_marked_small_is_never_a_sample()
    {
        Assert.Null(FaceEnrolment.Best([new EnrolCandidate("c", 200, Small: true, Quality: 0.9)], minSize: 80));
    }

    [Fact]
    public void A_face_below_the_quality_floor_is_never_a_sample()
    {
        Assert.Null(FaceEnrolment.Best([new EnrolCandidate("c", 120, Small: false, Quality: FaceEnrolment.LeastQuality - 0.01)], minSize: 80));
    }

    [Fact]
    public void The_best_eligible_face_is_the_sample()
    {
        EnrolCandidate? best = FaceEnrolment.Best(
        [
            new EnrolCandidate("small", 60, Small: true, Quality: 0.99),
            new EnrolCandidate("fair", 90, Small: false, Quality: 0.5),
            new EnrolCandidate("good", 110, Small: false, Quality: 0.7),
        ], minSize: 80);

        Assert.Equal("good", best?.Id);
    }
}
