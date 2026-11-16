using Bullseye.Control.Domain.Modules;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// Which tracks get a module's tier-2 jobs, and their windows (1f D8): a confirmed track of one of the labels its manifest names
/// (<see cref="ModuleTier2.Labels"/>), never a weak one (F7: it never passed the camera's threshold). The first pass reads
/// [start - <see cref="FirstPassBefore"/>, confirmation + <see cref="FirstPassAfter"/>]; the second, at the end, the track's best moments.
/// </summary>
public static class Tier2Tracks
{
    /// <summary>What a module's read is made from: the recorded main stream.</summary>
    public const string Source = "recorded";

    /// <summary>What a value made from the track itself is made from (its paths, as a direction): no job's answer.</summary>
    public const string TrackSource = "track";

    /// <summary>How far before the track's start the first pass reads (D8).</summary>
    public static readonly TimeSpan FirstPassBefore = TimeSpan.FromMilliseconds(500);

    /// <summary>How far past the confirmation the first pass reads (D8).</summary>
    public static readonly TimeSpan FirstPassAfter = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far apart the first window's frames are replayed for a module that pools them (<see cref="ModuleTier2.ConsensusKey"/>): the AI
    /// host's scan step (its <c>Tier2Limits.ScanStep</c>), so the second pass pools the frames the first one read.
    /// </summary>
    public static readonly TimeSpan PooledStep = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The most of the first window's frames the second pass replays: a first window a late confirmation made long is replayed at this
    /// many moments spread over it, so the job stays bounded. Each moment is decoded from its keyframe; with the module's
    /// <see cref="ModuleTier2.Moments"/> (at most 5) a job reads at most 13 moments, a few kilobytes of payload and of pooled reads.
    /// </summary>
    public const int PooledFirstMoments = 8;

    /// <summary>
    /// How far from the first window a second-pass moment may lie to join its pool: one farther (a car parked for long) stays a job of its
    /// own, so no job's read grant spans a long stay.
    /// </summary>
    public static readonly TimeSpan PooledSpan = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The first window's frames as moments: every <see cref="PooledStep"/> from <paramref name="from"/> to <paramref name="to"/>, both
    /// ends in; when that is more than <see cref="PooledFirstMoments"/>, that many of them spread evenly, both ends in.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> Replay(DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from)
        {
            return [];
        }

        long steps = (to - from).Ticks / PooledStep.Ticks;
        if (steps + 1 <= PooledFirstMoments)
        {
            return [.. Enumerable.Range(0, (int)steps + 1).Select(i => from + (PooledStep * i))];
        }

        return [.. Enumerable.Range(0, PooledFirstMoments)
            .Select(i => from + (PooledStep * Math.Round(i * (double)steps / (PooledFirstMoments - 1))))];
    }

    /// <summary>True for a track the module reads: one of its labels, and not weak.</summary>
    public static bool Wanted(ModuleTier2 tier2, string? label, bool weak)
    {
        ArgumentNullException.ThrowIfNull(tier2);
        return !weak && label is not null && tier2.Labels.Contains(label, StringComparer.Ordinal);
    }
}
