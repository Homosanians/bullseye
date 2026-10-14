namespace Bullseye.Media.Delivery;

/// <summary>
/// The memory every live viewer of a process shares for the frames it has been offered and has not
/// taken yet, across all streams. A viewer's own cap (<c>maxViewerBytes</c> of its hub) bounds one
/// viewer; this bounds them all together, so that a wall of tiles on a link that went dead cannot pin
/// a gigabyte. A frame is charged when it is offered to a viewer and given back when the viewer takes
/// it or is disposed; a frame that does not fit ends that viewer as too slow, and it connects again at
/// the live edge. Live view gives way before recording: the recording's write queues have a budget of
/// their own (<c>WriteQueueBudget</c>) that this never touches.
/// <para>
/// A frame shared by several viewers is charged once per viewer, so this counts what viewers hold as
/// if none shared: more than the real memory, never less. Wait-free and safe from any thread.
/// </para>
/// </summary>
public sealed class LiveMemoryBudget
{
    /// <summary>256 MiB: about 30 viewers at their full cap, far more viewers that keep up.</summary>
    public const long DefaultBytes = 256L * 1024 * 1024;

    private long _used;
    private long _refusals;

    public LiveMemoryBudget(long totalBytes = DefaultBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalBytes);
        TotalBytes = totalBytes;
    }

    public long TotalBytes { get; }

    /// <summary>The bytes charged now.</summary>
    public long UsedBytes => Interlocked.Read(ref _used);

    /// <summary>How many frames did not fit, each of which ended a viewer.</summary>
    public long Refusals => Interlocked.Read(ref _refusals);

    /// <summary>Charges <paramref name="bytes"/> when they fit; false, and nothing charged, when they do not.</summary>
    internal bool TryCharge(long bytes)
    {
        while (true)
        {
            long used = Interlocked.Read(ref _used);
            if (used + bytes > TotalBytes)
            {
                Interlocked.Increment(ref _refusals);
                return false;
            }

            if (Interlocked.CompareExchange(ref _used, used + bytes, used) == used)
            {
                return true;
            }
        }
    }

    internal void Release(long bytes) => Interlocked.Add(ref _used, -bytes);
}
