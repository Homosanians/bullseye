using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Tier2;

/// <summary>
/// One tier-2 module's models as the AI host runs them (1f Task 7): the plate family (Task 11), faces later, a fake in tests and e2e.
/// The executor owns when its models load and unload, one job at a time; the family owns what they are and how they run.
/// </summary>
public interface ITier2Family
{
    /// <summary>The module it serves: its manifest id. The core never names one.</summary>
    string ModuleId { get; }

    /// <summary>The square input of the model the cut-out is fitted to, in pixels.</summary>
    int InputSize { get; }

    /// <summary>The largest cut-out side it is handed, 0 for none (<see cref="CutOut.Around"/>).</summary>
    int MaxCutOutSide => 0;

    /// <summary>Loads its models. Throws when they cannot be loaded; the job fails and counts against the module.</summary>
    ITier2Models Load(CancellationToken cancellation);
}

/// <summary>A family's loaded models. Disposing them unloads them. One call at a time.</summary>
public interface ITier2Models : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    /// <summary>What they run on: "openvino-gpu", "openvino-cpu", "cpu" or "fake".</summary>
    string Device { get; }

    /// <summary>What it finds in one frame's cut-out. A throw fails the job, and the models are loaded afresh for the next one.</summary>
    IReadOnlyList<Tier2Finding> Run(Tier2Frame frame, CancellationToken cancellation);
}

/// <summary>A full-resolution main-stream frame and where in it to look.</summary>
/// <param name="Frame">The frame, valid only during the call.</param>
/// <param name="Area">The cut-out (<see cref="CutOut.Around"/>).</param>
/// <param name="At">The moment on the sub stream's timeline the frame stands for.</param>
public sealed record Tier2Frame(DecodedFrame Frame, CutOutArea Area, DateTimeOffset At);

/// <summary>One thing a family found.</summary>
/// <param name="Kind">The enrichment's kind: <c>plate</c>, <c>face</c>.</param>
/// <param name="ValueJson">Its value as the module defines it.</param>
/// <param name="Crop">Where in the frame it is, for its picture; empty for none.</param>
public sealed record Tier2Finding(string Kind, string ValueJson, double Confidence, PixelRect Crop);
