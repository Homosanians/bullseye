namespace Bullseye.Ai.Domain.Tier2;

/// <summary>
/// A text model of a module as the worker runs it (1g D11): it turns a search sentence into a vector comparable with the module's
/// image vectors. The tier-2 pool loads it on the first sentence and unloads it after the same idle time as a module's models.
/// </summary>
public interface ITextEmbedFamily
{
    /// <summary>The module it belongs to: a sentence is refused while that module is on for no camera.</summary>
    string ModuleId { get; }

    /// <summary>The model's name, as the control host asks for it.</summary>
    string Model { get; }

    /// <summary>Loads it. Throws when it cannot be loaded (<see cref="Detection.DetectorLoadException"/> when it is not installed).</summary>
    ITextEmbedModel Load(CancellationToken cancellation);
}

/// <summary>A loaded text model. Disposing it unloads it. One call at a time.</summary>
public interface ITextEmbedModel : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    /// <summary>What it runs on: "openvino-gpu", "openvino-cpu", "cpu" or "fake".</summary>
    string Device { get; }

    /// <summary>The sentence's vector. The pool makes it unit length. A throw drops the model; it is loaded afresh next time.</summary>
    float[] Embed(string text, CancellationToken cancellation);
}
