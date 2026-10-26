using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Detection;

/// <summary>
/// A loaded model on one device (D2). One instance serves every camera, one call at a time; it is not thread-safe.
/// Disposing it unloads the model.
/// </summary>
public interface IDetector : IDisposable
{
    /// <summary>The registry entry's name, recorded on every object, best frame and wrong-detection mark.</summary>
    string Model { get; }

    string ModelVersion { get; }

    string Family { get; }

    /// <summary>What loaded: "openvino-gpu", "openvino-cpu", "cpu" or "fake".</summary>
    string Device { get; }

    int InputWidth { get; }

    int InputHeight { get; }

    /// <summary>
    /// Detections in fractions of the frame, mapped by the entry's label map, at or above <paramref name="floor"/>
    /// (the tracker's low threshold, 0.1; D13). detection.min_score is applied later, to tracks.
    /// </summary>
    IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor);
}
