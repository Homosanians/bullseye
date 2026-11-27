using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Faces;

/// <summary>Enrolling a person from an uploaded photo (1h Q6).</summary>
public static class FacePhotos
{
    /// <summary>The largest request taken: the largest picture's BGR rows (<see cref="ModelLimits.MaxTestPixels"/>) and the form around them.</summary>
    public const long MaxRequestBytes = ((long)ModelLimits.MaxTestPixels * 3) + (64 * 1024);
}
