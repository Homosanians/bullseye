namespace Bullseye.Ai.Domain.Detection;

/// <summary>Builds a detector for every entry of its families. Registered in the AI host's composition.</summary>
public interface IDetectorFamily
{
    IReadOnlyList<string> Families { get; }

    /// <summary>Whether its entries need a model file. The registry refuses an entry of such a family that names none.</summary>
    bool UsesModelFile => true;

    /// <param name="entry">The registry entry; its family is one of <see cref="Families"/>.</param>
    /// <param name="modelsDirectory">The directory the entry's file is in (the built-in or the user models directory).</param>
    /// <param name="cancellation">Stops a load between devices.</param>
    /// <exception cref="DetectorLoadException">No device could load the entry.</exception>
    IDetector Create(ModelEntry entry, string modelsDirectory, CancellationToken cancellation);
}

/// <summary>Loads the model the setting names, through its family.</summary>
public interface IDetectorFactory
{
    /// <summary>Loads the entry named by detection.model through its family, on the first device of the device order that works.</summary>
    /// <exception cref="DetectorLoadException">The name is not a usable entry, or no device could load it.</exception>
    IDetector Load(string modelName, CancellationToken cancellation);

    /// <summary>
    /// A detector of the entry for a use beside the cameras' (a model's test, an analysis replay on its own model): made like
    /// <see cref="Load"/>, but leaving the cameras' state alone (their refused devices, the load metrics, the loaded gauge). A factory
    /// with no such state needs nothing more than its load.
    /// </summary>
    /// <exception cref="DetectorLoadException">The name is not a usable entry, or no device could load it.</exception>
    IDetector Open(string modelName, CancellationToken cancellation) => Load(modelName, cancellation);

    /// <summary>The devices the last load tried and could not use, each with its reason ("openvino-gpu: …").</summary>
    IReadOnlyList<string> RefusedDevices { get; }

    /// <summary>Built-in and user entries, for the Intelligence page.</summary>
    IReadOnlyList<ModelEntry> Known { get; }

    /// <summary>The registry's default entry, run when <c>detection.model</c> names none; null when it has none.</summary>
    string? DefaultModel => null;

    /// <summary>
    /// Grows each time the registry is read again (a model sent or taken away): a name refused under an older registry may load now,
    /// and is tried again at its next request.
    /// </summary>
    long Generation => 0;
}

/// <summary>A model that could not be loaded. The message says why, and names no path outside the models directory.</summary>
public sealed class DetectorLoadException : Exception
{
    public DetectorLoadException()
    {
    }

    public DetectorLoadException(string message)
        : base(message)
    {
    }

    public DetectorLoadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
