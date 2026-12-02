using Bullseye.Control.Domain.Modules;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// Which tracks get a module's tier-2 jobs, and their windows: a confirmed track of one of the labels its manifest names
/// (<see cref="ModuleTier2.Labels"/>), never a weak one (it never passed the camera's threshold). The first pass reads
/// [start - <see cref="FirstPassBefore"/>, confirmation + <see cref="FirstPassAfter"/>]; the second, at the end, the track's best moments.
/// </summary>
public static class Tier2Tracks
{
    /// <summary>What a module's read is made from: the recorded main stream.</summary>
    public const string Source = "recorded";

    /// <summary>What a value made from the track itself is made from (its paths, as a direction): no job's answer.</summary>
    public const string TrackSource = "track";

    /// <summary>How far before the track's start the first pass reads.</summary>
    public static readonly TimeSpan FirstPassBefore = TimeSpan.FromMilliseconds(500);

    /// <summary>How far past the confirmation the first pass reads.</summary>
    public static readonly TimeSpan FirstPassAfter = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far after the earliest second-pass moment another may lie to be read in its job, for a module that pools its frames: one farther
    /// (a car parked for long) stays a job of its own, so no job's read grant spans a long stay.
    /// </summary>
    public static readonly TimeSpan PooledSpan = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether a read of a track settles it, so its second pass is not queued: a module's read made from the footage (not from the track
    /// itself) at or above <paramref name="least"/>, that fitted (<see cref="ModuleTier2.Unfitted"/>), and for a module that pools its
    /// frames a consensus read. The enqueuer's rule, and what the faces measurement counts as a skipped second pass.
    /// </summary>
    public static bool Settles(ModuleTier2 tier2, double least, string source, double? confidence, string value)
    {
        ArgumentNullException.ThrowIfNull(tier2);
        return source == Source && confidence >= least && !tier2.Unfitted(value) && !tier2.Unsure(value) && (tier2.ConsensusKey is null || tier2.ConsensusOf(value) > 0);
    }

    /// <summary>True for a track the module reads: one of its labels, and not weak.</summary>
    public static bool Wanted(ModuleTier2 tier2, string? label, bool weak)
    {
        ArgumentNullException.ThrowIfNull(tier2);
        return !weak && label is not null && tier2.Labels.Contains(label, StringComparer.Ordinal);
    }
}
