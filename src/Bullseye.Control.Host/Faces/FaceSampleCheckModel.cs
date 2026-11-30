using System.Globalization;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// Whether a listed face may become a person's sample, by the add endpoint's own rule (<see cref="FaceGallery.Check"/>), so
/// the screen never offers an add Bullseye refuses. When it may not, <paramref name="Reason"/> says why: <c>too_small</c> (with
/// <paramref name="SizePx"/>, the face's height, and <paramref name="NeededPx"/>, the least a sample needs on its camera), <c>marked_small</c>,
/// <c>low_quality</c> or <c>no_face</c> (no face of it is kept with its picture and vector); null when it may.
/// </summary>
public sealed record FaceSampleCheckModel(bool Eligible, string? Reason, int? SizePx, int NeededPx)
{
    /// <summary>The verdict as the web contract names it.</summary>
    public static FaceSampleCheckModel Of(EnrolVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return new FaceSampleCheckModel(verdict.Eligible, Code(verdict.Block), verdict.SizePx, verdict.NeededPx);
    }

    /// <summary>Why the add was refused, in plain words; the general words when no verdict is known.</summary>
    public static string Refusal(EnrolVerdict? verdict) => verdict?.Block switch
    {
        EnrolBlock.TooSmall => string.Create(CultureInfo.InvariantCulture,
            $"This face is {verdict.SizePx} pixels high; a sample needs at least {verdict.NeededPx}. Smaller faces can still be recognised."),
        EnrolBlock.MarkedSmall => "This face was marked too small to be a sample.",
        EnrolBlock.LowQuality => "This face is not sharp or frontal enough to be a sample.",
        EnrolBlock.NoFace => "No face of this sighting is kept that can be a sample.",
        _ => string.Create(CultureInfo.InvariantCulture,
            $"This sighting has no face of at least {verdict?.NeededPx ?? FaceEnrolment.LeastSizePx} pixels that is sharp and frontal enough to enrol."),
    };

    private static string? Code(EnrolBlock? block) => block switch
    {
        null => null,
        EnrolBlock.TooSmall => "too_small",
        EnrolBlock.MarkedSmall => "marked_small",
        EnrolBlock.LowQuality => "low_quality",
        _ => "no_face",
    };
}
