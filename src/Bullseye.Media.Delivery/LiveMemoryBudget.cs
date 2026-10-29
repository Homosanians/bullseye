using System.Collections.Concurrent;

namespace Bullseye.Media.Delivery;

/// <summary>
/// The memory every live viewer of a process shares for the frames it has been offered and has not
/// taken yet, across all streams. A viewer's own cap (<c>maxViewerBytes</c> of its hub) bounds one
/// viewer; this bounds them all together, so that a wall of tiles on a link that went dead cannot pin
/// a gigabyte. A frame is charged when it is offered to a viewer and given back when the viewer takes
/// it or is disposed. Live view gives way before recording: the recording's write queues have a budget
/// of their own (<c>WriteQueueBudget</c>) that this never touches.
/// <para>
/// When a frame does not fit, the viewer that holds the most is ended as too slow, on whichever stream
/// it watches, and connects again at the live edge: a viewer that keeps up is not ended for the backlog
/// of one that does not. What the ended viewer held is given back at once (its session sends none of it); viewers are
/// ended so, the largest first, until the frame fits, so the budget is never passed. Only when the viewer offered the
/// frame holds at least as much as every other is it the one ended.
/// </para>
/// <para>
/// The analysis feed's subscriptions (<see cref="LiveSubscriptionKind.Feed"/>, Phase 1d) share the budget and give way first:
/// while a feed holds anything, no viewer is ended for memory, and a frame offered to a feed ends only a feed, never a viewer.
/// </para>
/// <para>
/// A frame shared by several viewers is charged once per viewer, so this counts what viewers hold as
/// if none shared: more than the real memory, never less. Safe from any thread; a charge that fits takes
/// no lock, and one that does not looks once through the viewers that hold anything.
/// </para>
/// </summary>
public sealed class LiveMemoryBudget
{
    /// <summary>256 MiB: about 30 viewers at their full cap, far more viewers that keep up.</summary>
    public const long DefaultBytes = 256L * 1024 * 1024;

    private readonly ConcurrentDictionary<LiveSubscription, byte> _viewers = new();
    private readonly ConcurrentDictionary<AudioHub, byte> _audio = new();
    private long _used;
    private long _refusals;
    private long _ended;

    public LiveMemoryBudget(long totalBytes = DefaultBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalBytes);
        TotalBytes = totalBytes;
    }

    public long TotalBytes { get; }

    /// <summary>The bytes charged now.</summary>
    public long UsedBytes => Interlocked.Read(ref _used);

    /// <summary>How many frames did not fit.</summary>
    public long Refusals => Interlocked.Read(ref _refusals);

    /// <summary>How many viewers were ended for it, on every stream.</summary>
    public long ViewersEnded => Interlocked.Read(ref _ended);

    internal void Register(LiveSubscription viewer) => _viewers.TryAdd(viewer, 0);

    internal void Unregister(LiveSubscription viewer) => _viewers.TryRemove(viewer, out _);

    internal void Register(AudioHub hub) => _audio.TryAdd(hub, 0);

    internal void Unregister(AudioHub hub) => _audio.TryRemove(hub, out _);

    /// <summary>
    /// Charges <paramref name="bytes"/> offered to <paramref name="viewer"/>. When they do not fit, the viewer that holds
    /// more than this one is ended and the bytes are charged all the same; false, and nothing charged, when none does.
    /// </summary>
    internal bool TryCharge(LiveSubscription viewer, long bytes)
    {
        bool refused = false;
        bool audioAsked = false;
        while (true)
        {
            long used = Interlocked.Read(ref _used);
            if (used + bytes <= TotalBytes)
            {
                if (Interlocked.CompareExchange(ref _used, used + bytes, used) == used)
                {
                    return true;
                }

                continue;
            }

            if (!refused)
            {
                refused = true;
                Interlocked.Increment(ref _refusals);
            }

            // Video always wins: the audio the hubs keep for listeners to come is given back before any subscriber is ended.
            if (!audioAsked)
            {
                audioAsked = true;
                if (GiveBackAudio())
                {
                    continue;
                }
            }

            // Subscribers are ended, the largest first, until the frame fits: each gives back what it held at once, and
            // none is ended twice (an ended one is passed over), so this ends at most every other subscriber.
            LiveSubscription? largest = NextToEnd(viewer);
            Interlocked.Increment(ref _ended);
            if (largest is null)
            {
                return false;
            }

            largest.EndForMemory();
        }
    }

    /// <summary>
    /// Who gives way for a frame offered to <paramref name="than"/>, or null when it is <paramref name="than"/> itself. The
    /// analysis feed gives way before any viewer (Phase 1d, D3): a feed that holds anything is ended before a viewer is,
    /// and a frame offered to a feed never ends a viewer, only a feed that holds more than this one. Among viewers, the
    /// one that holds the most, when it holds more than <paramref name="than"/>.
    /// </summary>
    private LiveSubscription? NextToEnd(LiveSubscription than)
    {
        bool forFeed = than.Kind == LiveSubscriptionKind.Feed;
        LiveSubscription? feed = Largest(than, LiveSubscriptionKind.Feed, forFeed ? than.WaitingBytes : 0);
        return feed ?? (forFeed ? null : Largest(than, LiveSubscriptionKind.Viewer, than.WaitingBytes));
    }

    /// <summary>The subscriber of <paramref name="kind"/> that has not ended and holds more than <paramref name="above"/>, the most of them; null when none does.</summary>
    private LiveSubscription? Largest(LiveSubscription than, LiveSubscriptionKind kind, long above)
    {
        LiveSubscription? largest = null;
        long most = above;
        foreach (LiveSubscription other in _viewers.Keys)
        {
            long holds = other.WaitingBytes;
            if (other != than && other.Kind == kind && other.End == LiveEnd.None && holds > most)
            {
                (largest, most) = (other, holds);
            }
        }

        return largest;
    }

    internal void Release(long bytes) => Interlocked.Add(ref _used, -bytes);

    /// <summary>
    /// Charges <paramref name="bytes"/> an audio hub holds (Phase 1e, D10) when they fit, and ends nobody when they do not:
    /// audio gives way to live video, so the hub keeps less audio instead. Not counted in <see cref="Refusals"/>, which is
    /// the viewers'. Given back with <see cref="Release"/>.
    /// </summary>
    /// <summary>Has every audio hub give back what it keeps; true when any gave back something.</summary>
    private bool GiveBackAudio()
    {
        bool gave = false;
        foreach (AudioHub hub in _audio.Keys)
        {
            gave |= hub.GiveBack() > 0;
        }

        return gave;
    }

    internal bool TryReserve(long bytes)
    {
        while (true)
        {
            long used = Interlocked.Read(ref _used);
            if (used + bytes > TotalBytes)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _used, used + bytes, used) == used)
            {
                return true;
            }
        }
    }
}
