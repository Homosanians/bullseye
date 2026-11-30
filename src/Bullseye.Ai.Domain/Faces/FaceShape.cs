namespace Bullseye.Ai.Domain.Faces;

/// <summary>Why a detection is not taken for a face.</summary>
public enum FaceShapeFault
{
    /// <summary>It is taken for a face.</summary>
    None,

    /// <summary>The detector's score is under <see cref="FaceShape.LeastDetectorScore"/>.</summary>
    Unsure,

    /// <summary>The five landmarks are collapsed into a point.</summary>
    Collapsed,

    /// <summary>The eyes are too close or too far apart for the box.</summary>
    EyesOutOfProportion,

    /// <summary>The nose is not below the eyes.</summary>
    NoseNotBelowEyes,

    /// <summary>The mouth is not below the nose, or the mouth's corners are crossed.</summary>
    MouthNotBelowNose,
}

/// <summary>Placeholder: filled in by the change that follows its tests.</summary>
public static class FaceShape
{
    /// <summary>The least detector score a face is taken at.</summary>
    public const double LeastDetectorScore = 0.6;

    /// <summary>The least eye distance, as a share of the box's width.</summary>
    public const double LeastEyeShare = 0.15;

    /// <summary>The most eye distance, as a share of the box's width.</summary>
    public const double MostEyeShare = 0.9;

    /// <summary>Whether a detection is taken for a face, and why not.</summary>
    public static FaceShapeFault Judge(FaceBox face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return FaceShapeFault.None;
    }
}
