namespace Bullseye.Control.Domain.Tier2;

/// <summary>A queued job the scheduler may take: what it needs to order it.</summary>
public sealed record Tier2Candidate(string Id, string CameraId, string Module, string Klass, DateTimeOffset Enqueued);

/// <summary>
/// Which job runs next (1f D5, D6b). Pure. By class first (<see cref="Tier2Classes.InOrder"/>): a higher class always goes before a lower one;
/// within one class the module that used the least in the rolling hour goes first, so no module starves another (D6b); then the oldest. A module
/// with a job in flight is passed over (one job in flight per module per worker). Nothing is held for a quota: the hourly cap and the overnight
/// budget were removed, and background work is paced by the live load on the AI host.
/// </summary>
public static class Tier2Scheduler
{
    /// <param name="ready">Jobs whose not-before has come.</param>
    /// <param name="busyModules">Modules with a job in flight.</param>
    /// <param name="moduleUse">What a module used in the rolling hour (<see cref="Tier2Usage.ModuleUsedInHour"/>).</param>
    public static Tier2Candidate? Next(IEnumerable<Tier2Candidate> ready, IReadOnlySet<string> busyModules, Func<string, TimeSpan> moduleUse)
    {
        ArgumentNullException.ThrowIfNull(ready);
        ArgumentNullException.ThrowIfNull(busyModules);
        ArgumentNullException.ThrowIfNull(moduleUse);
        var use = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        return ready
            .Where(job => !busyModules.Contains(job.Module))
            .OrderBy(job => Tier2Classes.Rank(job.Klass))
            .ThenBy(job => use.TryGetValue(job.Module, out TimeSpan used) ? used : use[job.Module] = moduleUse(job.Module))
            .ThenBy(job => job.Enqueued)
            .ThenBy(job => job.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}
