using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Runs one tier-2 job on the AI host (<c>RunTier2</c>, 1f D5): the queue's dispatcher calls it, one job in flight per module. Kept apart
/// from <see cref="IAiHost"/> so the detector's callers and their test doubles do not grow a member they never use.
/// </summary>
public interface ITier2Runner
{
    /// <summary>The AI host's answer to the job.</summary>
    /// <exception cref="AiHostUnavailableException">The AI host is not wanted, not reachable, or did not answer in time.</exception>
    Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation);
}
