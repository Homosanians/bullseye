namespace Bullseye.Ai.Domain.Faces;

/// <summary>Why a detection is not taken for a face.</summary>
public enum FaceShapeFault
{
    /// <summary>It is taken for a face.</summary>
    None,

    /// <summary>The detector is unsure.</summary>
    Unsure,

    /// <summary>The landmarks are collapsed or spread past the box.</summary>
    OutOfProportion,

    /// <summary>The landmarks do not fit the alignment template.</summary>
    Misfit,

    /// <summary>The face is turned too far.</summary>
    Turned,
}

/// <summary>Placeholder: filled in by the change that follows its tests.</summary>
public static class FaceShape
{
    /// <summary>The least detector score a face is taken at.</summary>
    public const double LeastDetectorScore = 0.6;

    /// <summary>The most mean fit error, in template pixels.</summary>
    public const double MostFitError = 9.0;

    /// <summary>The most yaw.</summary>
    public const double MostYaw = 0.8;

    /// <summary>The least fill.</summary>
    public const double LeastFill = 0.5;

    /// <summary>The most fill.</summary>
    public const double MostFill = 2.0;

    /// <summary>Whether a detection is taken for a face, and why not.</summary>
    public static FaceShapeFault Judge(FaceBox face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return FaceShapeFault.None;
    }

    /// <summary>The mean fit error.</summary>
    public static double FitError(IReadOnlyList<FacePoint> landmarks, Similarity fit) => 0;

    /// <summary>The yaw.</summary>
    public static double Yaw(IReadOnlyList<FacePoint> landmarks) => 0;
}
