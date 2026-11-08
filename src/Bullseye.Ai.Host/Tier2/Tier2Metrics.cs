using System.Diagnostics.Metrics;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// The tier-2 executor's instruments on the AI host's meter (1f Task 7), per module: jobs by state, the seconds inside the models and in
/// the whole job, and model loads and unloads. Tags: <c>module</c>, and <c>state</c> on jobs.
/// </summary>
public sealed class Tier2Metrics
{
    private readonly Counter<long> _jobs;
    private readonly Counter<double> _modelSeconds;
    private readonly Counter<double> _wallSeconds;
    private readonly Counter<long> _loads;
    private readonly Counter<long> _unloads;

    public Tier2Metrics(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _jobs = meter.CreateCounter<long>("bullseye.ai.tier2.jobs", unit: "{job}", description: "Tier-2 jobs answered, by module and state.");
        _modelSeconds = meter.CreateCounter<double>("bullseye.ai.tier2.accelerator", unit: "s", description: "Seconds of tier-2 jobs spent inside the module's models.");
        _wallSeconds = meter.CreateCounter<double>("bullseye.ai.tier2.wall", unit: "s", description: "Seconds of whole tier-2 jobs, reading and decoding included.");
        _loads = meter.CreateCounter<long>("bullseye.ai.tier2.loads", unit: "{load}", description: "Tier-2 model loads, by module.");
        _unloads = meter.CreateCounter<long>("bullseye.ai.tier2.unloads", unit: "{unload}", description: "Tier-2 model unloads, by module.");
    }

    public void Job(string module, string state, double acceleratorSeconds, double wallSeconds)
    {
        var tag = new KeyValuePair<string, object?>("module", module);
        _jobs.Add(1, tag, new KeyValuePair<string, object?>("state", state));
        _modelSeconds.Add(acceleratorSeconds, tag);
        _wallSeconds.Add(wallSeconds, tag);
    }

    public void Loaded(string module) => _loads.Add(1, new KeyValuePair<string, object?>("module", module));

    public void Unloaded(string module) => _unloads.Add(1, new KeyValuePair<string, object?>("module", module));
}
