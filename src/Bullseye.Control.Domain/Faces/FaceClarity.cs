namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// The parts of a face's quality as the AI host scored them (<c>FaceQuality</c>), each 0 to 1: its height, its sharpness, how frontal it
/// is and the detector's score. The quality is their product. Null on a face stored before the AI host sent them.
/// </summary>
public sealed record FaceFactors(double Size, double Sharpness, double Frontal, double Detector);

/// <summary>Why a face is too unclear to recognise: its weakest part, or <see cref="LowQuality"/> when the parts are not known.</summary>
public enum FaceUnclear
{
    /// <summary>The quality is under the floor, and the stored face does not say which part is weakest.</summary>
    LowQuality,

    /// <summary>The face is too few pixels high.</summary>
    Small,

    /// <summary>The face is blurred.</summary>
    Blurred,

    /// <summary>The face is turned away.</summary>
    Turned,

    /// <summary>The detector was unsure it is a face at all.</summary>
    Unsure,

    /// <summary>The face is no longer kept: nothing is known of its quality, and it names no one.</summary>
    Gone,
}

/// <summary>
/// Whether a face is clear enough to recognise (names on hats, the backs of heads and things that are not faces). A face
/// under <see cref="LeastQuality"/> never names, suggests, counts as a sighting of a person, joins a group of unknown faces or is offered to
/// identify or add; it is still stored and listed as unclear. Pure.
/// </summary>
public static class FaceClarity
{
    /// <summary>
    /// The least quality a face is recognised at (the AI host's rule score: size, sharpness, pose and the detector's score multiplied, 0 to
    /// 1). Lower than <see cref="FaceEnrolment.LeastQuality"/>: recognition takes faces a sample would not. The reference is the weakest face
    /// still worth a name: 52 px high (size (52 - 24) / 88 = 0.32), half as sharp as the scale (0.5), slightly turned (pose 0.15, so 0.85)
    /// and a detector score of 0.75, which is 0.32 x 0.5 x 0.85 x 0.75 = 0.10. A sharp frontal 64 px face scores about 0.4; a blurred,
    /// turned 40 px one about 0.02. The sharpness scale is from a public set, and night crops of the server's cameras may score lower, so the
    /// floor is kept low. A named constant, not a setting, until the qualities shown on sightings are measured.
    /// </summary>
    public const double LeastQuality = 0.1;

    /// <summary>Whether a face of this quality may be recognised; a quality that is not a number never is.</summary>
    public static bool IsClear(double quality) => quality >= LeastQuality;

    /// <summary>Null when the face is clear; else why not: its weakest factor, or <see cref="FaceUnclear.LowQuality"/> when none is known.</summary>
    public static FaceUnclear? Judge(double quality, FaceFactors? factors)
    {
        if (IsClear(quality))
        {
            return null;
        }

        if (factors is null)
        {
            return FaceUnclear.LowQuality;
        }

        (FaceUnclear Reason, double Value)[] parts =
        [
            (FaceUnclear.Small, factors.Size),
            (FaceUnclear.Blurred, factors.Sharpness),
            (FaceUnclear.Turned, factors.Frontal),
            (FaceUnclear.Unsure, factors.Detector),
        ];
        return parts.MinBy(part => part.Value).Reason;
    }
}
