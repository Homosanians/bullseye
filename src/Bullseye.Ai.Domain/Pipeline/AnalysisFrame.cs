using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>One frame as a stage sees it. It allocates nothing and is valid during the call only.</summary>
public readonly ref struct AnalysisFrame
{
    public AnalysisFrame(string cameraId, DecodedFrame frame, ReadOnlySpan<Detection.Detection> detections)
    {
        ArgumentNullException.ThrowIfNull(frame);
        CameraId = cameraId;
        Frame = frame;
        At = frame.At;
        Detections = detections;
    }

    public string CameraId { get; }

    public DateTimeOffset At { get; }

    public DecodedFrame Frame { get; }

    /// <summary>Empty for <see cref="Stage.Frames"/>; the kept detections for <see cref="Stage.Detections"/>; the boxes of the tracks the frame updated for <see cref="Stage.TrackCrops"/>.</summary>
    public ReadOnlySpan<Detection.Detection> Detections { get; }
}
