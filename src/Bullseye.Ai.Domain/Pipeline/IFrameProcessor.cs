namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>What a stage of the AI host takes: every decoded frame, a frame's detections, or the tracks a frame updated.</summary>
public enum Stage
{
    Frames,
    Detections,
    TrackCrops,
}

/// <summary>The internal shape of the AI host's stages. Not a plugin API.</summary>
public interface IFrameProcessor
{
    string Name { get; }

    Stage Consumes { get; }

    void OnFrame(in AnalysisFrame frame);
}
