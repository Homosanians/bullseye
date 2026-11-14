using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>One kept figure of a module: its value (a counter's running total, a gauge's value) and when it came.</summary>
public readonly record struct KeptFigure(double Value, long AtUnixMs);

/// <summary>
/// A module's own figures as they come back with its job results (AI load, 2026-11-15), checked against its manifest: only ids it
/// declares, finite numbers, a counter never below zero, and one value per figure each <see cref="MinGap"/> (later ones are dropped,
/// so a module cannot flood the box). The latest kept value of each is what the sampler reads. Thread-safe.
/// </summary>
public sealed class ModuleFigureIntake(ModuleRegistry registry, TimeProvider time, ILogger<ModuleFigureIntake> log)
{
    /// <summary>The least time between two kept values of one figure: the sampler's interval.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Module, string Id), KeptFigure> _kept = [];
    private readonly HashSet<string> _toldDropped = new(StringComparer.Ordinal);
    private long _dropped;

    /// <summary>Every figure dropped since the start.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Takes a job's figures for <paramref name="module"/>; returns how many were kept.</summary>
    public int Take(string module, IEnumerable<ModuleFigure> figures)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(figures);
        ModuleManifest? manifest = registry.Find(module);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        int kept = 0, dropped = 0;
        lock (_gate)
        {
            foreach (ModuleFigure figure in figures)
            {
                ModuleMetric? declared = manifest?.Metrics.FirstOrDefault(metric => string.Equals(metric.Id, figure.Id, StringComparison.Ordinal));
                if (declared is null || !double.IsFinite(figure.Value) || (declared.Counter && figure.Value < 0)
                    || (_kept.TryGetValue((module, figure.Id), out KeptFigure last) && now - last.AtUnixMs < (long)MinGap.TotalMilliseconds))
                {
                    dropped++;
                    continue;
                }

                _kept[(module, figure.Id)] = new KeptFigure(figure.Value, now);
                kept++;
            }

            if (dropped > 0)
            {
                Interlocked.Add(ref _dropped, dropped);
                if (_toldDropped.Add(module))
                {
                    AiLoadLog.FiguresDropped(log, module.Length > 32 ? module[..32] : module, dropped);
                }
            }
        }

        return kept;
    }

    /// <summary>The latest kept value of the module's figure, if any came.</summary>
    public KeptFigure? Latest(string module, string id)
    {
        lock (_gate)
        {
            return _kept.TryGetValue((module, id), out KeptFigure figure) ? figure : null;
        }
    }
}
