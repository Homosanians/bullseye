namespace Bullseye.Control.Domain.Tier2;

/// <summary>A queued job the scheduler may take: what it needs to order it and to ask the budget.</summary>
public sealed record Tier2Candidate(string Id, string CameraId, string Module, string Klass, DateTimeOffset Enqueued);

/// <summary>The job to run next and the budget it spends; or none.</summary>
public readonly record struct Tier2Pick(Tier2Candidate Job, Tier2Allowance PaidFrom);

/// <summary>
/// Which job runs next (1f D5, D6b, Q3). Pure. By class first (<see cref="Tier2Classes.InOrder"/>); within one class the module that
/// used the least of the shared cap in the rolling hour goes first, so no module starves another (D6b); then the oldest. A module with
/// a job in flight is passed over (one job in flight per module per worker), and so is a job its budget holds.
/// </summary>
public static class Tier2Scheduler
{
    /// <param name="ready">Jobs whose not-before has come, queued or held.</param>
    /// <param name="busyModules">Modules with a job in flight.</param>
    /// <param name="allow">The budget's word on a job now (<see cref="Tier2Budget.Allow"/>).</param>
    /// <param name="moduleUse">What a module used of the cap in the rolling hour (<see cref="Tier2Budget.ModuleUsedInHour"/>).</param>
    public static Tier2Pick? Next(
        IEnumerable<Tier2Candidate> ready, IReadOnlySet<string> busyModules, Func<Tier2Candidate, Tier2Allowance> allow, Func<string, TimeSpan> moduleUse)
    {
        ArgumentNullException.ThrowIfNull(ready);
        ArgumentNullException.ThrowIfNull(busyModules);
        ArgumentNullException.ThrowIfNull(allow);
        ArgumentNullException.ThrowIfNull(moduleUse);
        var use = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        IEnumerable<Tier2Candidate> ordered = ready
            .Where(job => !busyModules.Contains(job.Module))
            .OrderBy(job => Tier2Classes.Rank(job.Klass))
            .ThenBy(job => use.TryGetValue(job.Module, out TimeSpan used) ? used : use[job.Module] = moduleUse(job.Module))
            .ThenBy(job => job.Enqueued)
            .ThenBy(job => job.Id, StringComparer.Ordinal);
        foreach (Tier2Candidate job in ordered)
        {
            Tier2Allowance paid = allow(job);
            if (paid != Tier2Allowance.Held)
            {
                return new Tier2Pick(job, paid);
            }
        }

        return null;
    }
}
