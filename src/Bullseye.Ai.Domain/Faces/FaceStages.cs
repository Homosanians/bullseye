using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>A face the detector found: its box and its five landmarks (eyes, nose, mouth corners) in the frame's own pixels, and its score.</summary>
public sealed record FaceBox(PixelRect Rect, double Score, IReadOnlyList<FacePoint> Landmarks);

/// <summary>A loaded face detector. One call at a time; disposing it unloads it.</summary>
public interface IFaceDetector : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    string Device { get; }

    /// <summary>
    /// Whether it takes a canvas of any size (the insightface packs), so an uploaded photo's faces can be counted again on a larger one
    /// (<see cref="Detect(DecodedFrame, PixelRect, int, CancellationToken)"/>); a model exported at one size takes that size only.
    /// </summary>
    bool TakesAnySize => true;

    /// <summary>The faces in <paramref name="region"/> of the frame, in the frame's pixels, best first.</summary>
    IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, CancellationToken cancellation);

    /// <summary>
    /// The same on a canvas of up to <paramref name="maxSide"/> (a multiple of <see cref="FaceCanvas.Multiple"/>) instead of the model's
    /// own input: an uploaded photo's faces counted again on a larger one (1h Q6). A model exported at one size, or a detector that has
    /// no other, uses its own.
    /// </summary>
    IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, int maxSide, CancellationToken cancellation) => Detect(frame, region, cancellation);
}

/// <summary>Models that can count the faces of a whole picture on a larger canvas than their own (an uploaded photo, 1h Q6).</summary>
public interface IFacePhotoCount
{
    /// <summary>How many faces the detector finds in the whole frame on a canvas of up to <paramref name="maxSide"/>, whatever their size.</summary>
    int CountFaces(Tier2Frame frame, int maxSide, CancellationToken cancellation);
}

/// <summary>A loaded face embedder. One call at a time; disposing it unloads it.</summary>
public interface IFaceEmbedder : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    string Device { get; }

    /// <summary>The vector of an aligned crop (<see cref="FaceAlign.Size"/> squared, packed BGR), of any length; the family makes it unit length.</summary>
    float[] Embed(ReadOnlySpan<byte> aligned, CancellationToken cancellation);
}

/// <summary>
/// The faces module's models, loaded together: the detector and the embedder; and the body re-ID model's loader, run only at the first
/// job of a camera with the middle tier on (1h Task 6).
/// </summary>
public sealed record FaceStages(IFaceDetector Detector, IFaceEmbedder Embedder)
{
    /// <summary>
    /// Loads the body re-ID model; returns null when none was sent (the middle tier then checks no crop). Throws when one was sent but does
    /// not load (the job fails "model"). Null: no body re-ID at all.
    /// </summary>
    public Func<CancellationToken, IBodyEmbedder?>? Body { get; init; }
}

/// <summary>
/// The face detector's square canvas for a region (the spike's <c>ADAPT</c>): the region's longer side rounded up to a multiple of 32, at
/// most the model's input; the region placed at its top left, scaled down when larger and never up. Pure.
/// </summary>
public static class FaceCanvas
{
    /// <summary>The detector's strides all divide this.</summary>
    public const int Multiple = 32;

    /// <summary>The canvas side and the scale the region is drawn at, never above 1.</summary>
    public static (int Side, float Scale) For(int width, int height, int maxSide)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSide, Multiple);
        int longer = Math.Max(width, height);
        int side = Math.Min(maxSide, Multiple * (int)Math.Ceiling(longer / (double)Multiple));
        return (side, Math.Min(1f, (float)side / longer));
    }
}
