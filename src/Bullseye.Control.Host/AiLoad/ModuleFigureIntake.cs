using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// One kept figure of a module: its value (a counter's running total, a gauge's value), when it came, and the monotonic stamp it came at
/// (<see cref="TimeProvider.GetTimestamp"/>; 0 when not known), which the 10 s gap is measured on, so a wall clock stepped back never
/// stops the figures.
/// </summary>
public readonly record struct KeptFigure(double Value, long AtUnixMs, long Stamp = 0);

/// <summary>
/// A module's own figures as they come back with its job results (AI load, 2026-11-15), checked against its manifest: only ids it
/// declares, finite numbers no larger than 1e15 either way, a counter never below zero, and one value per figure each <see cref="MinGap"/> (later ones are dropped,
/// so a module cannot flood the box). The latest kept value of each is what the sampler reads. Thread-safe.
/// </summary>
public sealed class ModuleFigureIntake(ModuleRegistry registry, TimeProvider time, ILogger<ModuleFigureIntake> log)
{
    /// <summary>The least time between two kept values of one figure: the sampler's interval.</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(10);

    /// <summary>The largest figure kept, either way: a module's figure is a rate, a time, a share, a size or a count, never past this.</summary>
    public const double MaxMagnitude = 1e15;

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Module, string Id), KeptFigure> _kept = [];
    private readonly Dictionary<(string Module, string Id), Func<double>> _watched = [];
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
        long stamp = time.GetTimestamp();
        int kept = 0, dropped = 0;
        lock (_gate)
        {
            foreach (ModuleFigure figure in figures)
            {
                ModuleMetric? declared = manifest?.Metrics.FirstOrDefault(metric => string.Equals(metric.Id, figure.Id, StringComparison.Ordinal));
                if (declared is null || !double.IsFinite(figure.Value) || Math.Abs(figure.Value) > MaxMagnitude || (declared.Counter && figure.Value < 0)
                    || (_kept.TryGetValue((module, figure.Id), out KeptFigure last) && time.GetElapsedTime(last.Stamp, stamp) < MinGap))
                {
                    dropped++;
                    continue;
                }

                _kept[(module, figure.Id)] = new KeptFigure(figure.Value, now, stamp);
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

    /// <summary>
    /// A figure the control host keeps itself (an index's rows, a count it makes), read when the sampler reads it rather than sent with
    /// job results; only an id the module's manifest declares. Returns whether it is watched.
    /// </summary>
    public bool Watch(string module, string id, Func<double> read)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(read);
        if (registry.Find(module)?.Metrics.Any(metric => string.Equals(metric.Id, id, StringComparison.Ordinal)) != true)
        {
            return false;
        }

        lock (_gate)
        {
            _watched[(module, id)] = read;
        }

        return true;
    }

    /// <summary>The latest kept value of the module's figure, if any came; a watched figure's value now.</summary>
    public KeptFigure? Latest(string module, string id)
    {
        Func<double>? read;
        lock (_gate)
        {
            if (!_watched.TryGetValue((module, id), out read))
            {
                return _kept.TryGetValue((module, id), out KeptFigure figure) ? figure : null;
            }
        }

        double value = read();
        return double.IsFinite(value) && Math.Abs(value) <= MaxMagnitude
            ? new KeptFigure(value, time.GetUtcNow().ToUnixTimeMilliseconds(), time.GetTimestamp())
            : null;
    }
}
