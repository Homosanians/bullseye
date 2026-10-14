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
/// of one that does not. What the ended viewer held is given back at once (its session sends none of it), and the
/// frame goes through. Only when the viewer offered the frame holds the most itself is it the one ended.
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

    /// <summary>
    /// Charges <paramref name="bytes"/> offered to <paramref name="viewer"/>. When they do not fit, the viewer that holds
    /// more than this one is ended and the bytes are charged all the same; false, and nothing charged, when none does.
    /// </summary>
    internal bool TryCharge(LiveSubscription viewer, long bytes)
    {
        while (true)
        {
            long used = Interlocked.Read(ref _used);
            if (used + bytes > TotalBytes)
            {
                break;
            }

            if (Interlocked.CompareExchange(ref _used, used + bytes, used) == used)
            {
                return true;
            }
        }

        Interlocked.Increment(ref _refusals);
        LiveSubscription? largest = null;
        long most = viewer.WaitingBytes;
        foreach (LiveSubscription other in _viewers.Keys)
        {
            long holds = other.WaitingBytes;
            if (other != viewer && other.End == LiveEnd.None && holds > most)
            {
                (largest, most) = (other, holds);
            }
        }

        Interlocked.Increment(ref _ended);
        if (largest is null)
        {
            return false;
        }

        largest.EndForMemory();
        Interlocked.Add(ref _used, bytes);
        return true;
    }

    internal void Release(long bytes) => Interlocked.Add(ref _used, -bytes);
}
