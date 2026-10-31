namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>What a stage of the AI host takes (D14): every decoded frame, a frame's detections, or the tracks a frame updated.</summary>
public enum Stage
{
    Frames,
    Detections,
    TrackCrops,
}

/// <summary>The internal shape of the AI host's stages (D14). Not a plugin API in 1d.</summary>
public interface IFrameProcessor
{
    string Name { get; }

    Stage Consumes { get; }

    void OnFrame(in AnalysisFrame frame);
}
