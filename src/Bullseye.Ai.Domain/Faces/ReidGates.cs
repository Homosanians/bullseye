using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>Why a person crop was kept out of body re-ID, or <see cref="Passed"/>.</summary>
public enum ReidGate
{
    Passed,

    /// <summary>The detector's confidence is below <see cref="ReidGates.MinConfidence"/>.</summary>
    LowConfidence,

    /// <summary>The box is less than <see cref="ReidGates.MinHeight"/> px high.</summary>
    TooShort,

    /// <summary>Its IoU with another person's box is above <see cref="ReidGates.MaxOverlap"/>: the crop holds part of someone else.</summary>
    Overlapped,

    /// <summary>The box touches the frame's edge: the person is cut off.</summary>
    AtEdge,

    /// <summary>Its height over its width is outside <see cref="ReidGates.MinAspect"/> to <see cref="ReidGates.MaxAspect"/>: not a whole upright person.</summary>
    Proportions,
}

/// <summary>
/// The quality gates of body re-ID (1h Task 5, amendment 2026-11-24): a crop that fails one enters neither a track's gallery nor
/// matching. Every bound is inclusive: a crop at exactly the bound passes. Starting points, named constants and not settings
///; a blur check is optional and not here. Pure.
/// </summary>
public static class ReidGates
{
    /// <summary>The least detector confidence.</summary>
    public const double MinConfidence = 0.6;

    /// <summary>The least box height, in the frame's pixels.</summary>
    public const int MinHeight = 80;

    /// <summary>The most IoU with any other person's box.</summary>
    public const double MaxOverlap = 0.3;

    /// <summary>The least height over width.</summary>
    public const double MinAspect = 1.5;

    /// <summary>The most height over width.</summary>
    public const double MaxAspect = 4;

    /// <summary>The first gate the crop fails, or <see cref="ReidGate.Passed"/>.</summary>
    /// <param name="box">The person's box in the frame's pixels.</param>
    /// <param name="confidence">The detector's confidence for it.</param>
    /// <param name="others">
    /// The frame's person boxes. A box equal to <paramref name="box"/> is taken as the box itself and skipped, so the whole list may be
    /// passed; two people in exactly the same box are not told apart.
    /// </param>
    public static ReidGate Check(PixelRect box, double confidence, IReadOnlyList<PixelRect> others, int frameWidth, int frameHeight)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (confidence < MinConfidence)
        {
            return ReidGate.LowConfidence;
        }

        if (box.Height < MinHeight)
        {
            return ReidGate.TooShort;
        }

        if (box.X <= 0 || box.Y <= 0 || box.Right >= frameWidth || box.Bottom >= frameHeight)
        {
            return ReidGate.AtEdge;
        }

        double aspect = box.Width <= 0 ? double.PositiveInfinity : (double)box.Height / box.Width;
        if (aspect < MinAspect || aspect > MaxAspect)
        {
            return ReidGate.Proportions;
        }

        foreach (PixelRect other in others)
        {
            // The frame's person boxes may include this one: the box itself is not another person.
            if (other != box && IoU(box, other) > MaxOverlap)
            {
                return ReidGate.Overlapped;
            }
        }

        return ReidGate.Passed;
    }

    /// <summary>The intersection over union of two boxes; 0 when they do not overlap or have no area.</summary>
    public static double IoU(PixelRect a, PixelRect b)
    {
        long width = Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X));
        long height = Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));
        long intersection = width * height;
        long union = ((long)a.Width * a.Height) + ((long)b.Width * b.Height) - intersection;
        return union <= 0 ? 0 : (double)intersection / union;
    }
}
