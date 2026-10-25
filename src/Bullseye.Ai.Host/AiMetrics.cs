using System.Diagnostics.Metrics;
using Bullseye.Diagnostics;

namespace Bullseye.Ai.Host;

/// <summary>
/// The AI host's one <see cref="Meter"/>, <c>Bullseye.Ai</c>. Tags, where an instrument has them, are limited to the camera id and
/// the stream role. From this task: the results waiting and dropped, and the process's own CPU and memory.
/// </summary>
public sealed class AiMetrics : IDisposable
{
    public const string MeterName = "Bullseye.Ai";

    private readonly CpuMeter _cpu;

    public AiMetrics(ResultQueue results, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(time);
        _cpu = new CpuMeter(time);
        Meter = new Meter(MeterName);
        Meter.CreateObservableGauge("bullseye.ai.results.queued", () => (long)results.Count, unit: "{result}", description: "Results waiting for the control host.");
        Meter.CreateObservableCounter("bullseye.ai.results.dropped", () => results.Dropped, unit: "{result}", description: "Results dropped past the queue's bounds, oldest first.");
        Meter.CreateObservableGauge("bullseye.ai.process.cpu", ReadCpu, unit: "%", description: "The AI host process's CPU use, in percent of the machine.");
        Meter.CreateObservableGauge("bullseye.ai.process.memory", () => Environment.WorkingSet, unit: "By", description: "The AI host process's working set.");
    }

    public Meter Meter { get; }

    public void Dispose() => Meter.Dispose();

    private IEnumerable<Measurement<double>> ReadCpu()
    {
        if (_cpu.Read().Process is { } percent)
        {
            yield return new Measurement<double>(percent);
        }
    }
}
