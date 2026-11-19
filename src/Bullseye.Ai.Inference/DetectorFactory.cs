using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Inference;

/// <summary>
/// Loads the entry <c>detection.model</c> names through the family that serves it (D2). A model switch is a setting plus a
/// file: the caller disposes the old detector and loads the new name. Families are registered in the AI host's composition;
/// the <c>colorblob</c> fake is one of them in e2e builds only.
/// </summary>
public sealed class DetectorFactory : IDetectorFactory
{
    private ModelRegistry _registry;
    private readonly Dictionary<string, IDetectorFamily> _families;
    private readonly DetectorMetrics? _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private IReadOnlyList<string> _refused = [];
    private long _generation;

    /// <exception cref="ArgumentException">Two families claim one family name.</exception>
    public DetectorFactory(ModelRegistry registry, IEnumerable<IDetectorFamily> families, DetectorMetrics? metrics, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(families);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _metrics = metrics;
        _time = time;
        _logger = logger;
        _families = new Dictionary<string, IDetectorFamily>(StringComparer.Ordinal);
        foreach (IDetectorFamily family in families)
        {
            foreach (string name in family.Families)
            {
                if (!_families.TryAdd(name, family))
                {
                    throw new ArgumentException($"Two detector families claim '{name}'.", nameof(families));
                }
            }
        }
    }

    public IReadOnlyList<string> RefusedDevices => _refused;

    public IReadOnlyList<ModelEntry> Known => Registry.Known;

    public string? DefaultModel => Registry.Default;

    /// <summary>The registry, with its refusals, for the Intelligence page.</summary>
    public ModelRegistry Registry => Volatile.Read(ref _registry);

    /// <summary>
    /// Takes a registry read again after the control host sent or took away a model (1d Task 18b). A detector already loaded keeps
    /// running; the next load reads the new one.
    /// </summary>
    public void Reload(ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Volatile.Write(ref _registry, registry);
        Interlocked.Increment(ref _generation);
    }

    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>
    /// A detector of the entry for a one-off use (a model's test on a picture, 1d Task 18b): made by its family like
    /// <see cref="Load"/>, but it leaves the cameras' state alone: no refused devices, no load metrics, no loaded gauge.
    /// </summary>
    /// <exception cref="DetectorLoadException">No usable entry of that name, no family for it, or the family could not load it.</exception>
    public IDetector Open(string modelName, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(modelName);
        ModelRegistry registry = Registry;
        if (!registry.TryGet(modelName, out RegisteredModel model))
        {
            throw new DetectorLoadException(registry.RefusalOf(modelName) is { } refusal
                ? $"The model {modelName} is refused: {refusal.Reason}"
                : $"No model entry is named {modelName}.");
        }

        return _families.TryGetValue(model.Entry.Family, out IDetectorFamily? family)
            ? family.Create(model.Entry, model.Directory, cancellation)
            : throw new DetectorLoadException($"No detector family '{model.Entry.Family}' is registered.");
    }

    public IDetector Load(string modelName, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(modelName);
        ModelRegistry registry = Registry;
        if (!registry.TryGet(modelName, out RegisteredModel model))
        {
            string reason = registry.RefusalOf(modelName) is { } refusal
                ? $"The model {modelName} is refused: {refusal.Reason}"
                : $"No model entry is named {modelName}.";
            InferenceLog.LoadFailed(_logger, modelName, reason);
            throw new DetectorLoadException(reason);
        }

        if (!_families.TryGetValue(model.Entry.Family, out IDetectorFamily? family))
        {
            string reason = $"No detector family '{model.Entry.Family}' is registered.";
            InferenceLog.LoadFailed(_logger, modelName, reason);
            throw new DetectorLoadException(reason);
        }

        // A failed load leaves no earlier load's list behind; its reasons are in the exception.
        _refused = [];
        long started = _time.GetTimestamp();
        IDetector detector;
        try
        {
            detector = family.Create(model.Entry, model.Directory, cancellation);
        }
        catch (DetectorLoadException error)
        {
            InferenceLog.LoadFailed(_logger, modelName, error.Message);
            throw;
        }

        TimeSpan elapsed = _time.GetElapsedTime(started);
        _refused = detector is IDeviceReport report ? report.RefusedDevices : [];
        _metrics?.RecordLoad(elapsed);
        _metrics?.Loaded();
        InferenceLog.ModelLoaded(_logger, detector.Model, detector.ModelVersion, detector.Family, detector.Device, (long)elapsed.TotalMilliseconds);
        return new LoadedDetector(detector, _metrics);
    }

    /// <summary>The loaded detector as handed out: unloading it clears <c>bullseye.ai.model.loaded</c>.</summary>
    private sealed class LoadedDetector(IDetector inner, DetectorMetrics? metrics) : IDetector, IDeviceReport
    {
        private bool _disposed;

        public string Model => inner.Model;

        public string ModelVersion => inner.ModelVersion;

        public string Family => inner.Family;

        public string Device => inner.Device;

        public int InputWidth => inner.InputWidth;

        public int InputHeight => inner.InputHeight;

        public IReadOnlyList<string> RefusedDevices => inner is IDeviceReport report ? report.RefusedDevices : [];

        public IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor) => inner.Detect(frame, floor);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            inner.Dispose();
            metrics?.Unloaded();
        }
    }
}
