using System.Diagnostics.Metrics;

namespace Bullseye.Ai.Inference;

/// <summary>
/// The detector's instruments on the AI host's one meter (<c>Bullseye.Ai</c>): <c>bullseye.ai.inference.duration</c> (ms, tagged
/// camera), <c>bullseye.ai.model.loaded</c> (0 or 1) and <c>bullseye.ai.model.load_duration</c> (ms). <see cref="IDetector"/>
/// is handed frames without their camera, so the camera's worker (Task 10a) records each inference here with its camera.
/// </summary>
public sealed class DetectorMetrics
{
    private readonly Histogram<double> _inference;
    private readonly Histogram<double> _load;
    private int _live;

    public DetectorMetrics(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _inference = meter.CreateHistogram<double>("bullseye.ai.inference.duration", unit: "ms", description: "The time of one detector inference, pre- and post-processing included.");
        _load = meter.CreateHistogram<double>("bullseye.ai.model.load_duration", unit: "ms", description: "The time to load a model and answer its warm-up inference.");
        meter.CreateObservableGauge("bullseye.ai.model.loaded", () => Volatile.Read(ref _live) > 0 ? 1 : 0, unit: "{model}", description: "1 while a detector model is loaded, else 0.");
    }

    /// <summary>One inference of <paramref name="camera"/>'s frame.</summary>
    public void RecordInference(string camera, TimeSpan elapsed) =>
        _inference.Record(elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("camera", camera));

    internal void RecordLoad(TimeSpan elapsed) => _load.Record(elapsed.TotalMilliseconds);

    internal void Loaded() => Interlocked.Increment(ref _live);

    internal void Unloaded() => Interlocked.Decrement(ref _live);
}
