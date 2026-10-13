namespace Bullseye.Media.Domain;

/// <summary>Which stream keeps its write queue when a slow disk exhausts the shared budget (<c>storage.slow_disk_priority</c>).</summary>
public enum WriteQueuePriority
{
    /// <summary>Main streams give way first, so the sub stream's record stays whole. The default.</summary>
    ProtectLowQuality,

    /// <summary>Sub streams give way first.</summary>
    ProtectHighQuality,

    /// <summary>Neither is preferred.</summary>
    Equal,
}

/// <summary>
/// The memory every stream's write queue shares (<c>storage.write_queue_budget_bytes</c>).
/// Receiving never waits for the disk: a frame that does not fit is refused here, and its stream
/// drops whole groups of pictures until one fits again. There is no fixed amount per stream.
/// <para>
/// Which stream gives way first: the class that gives way is refused whenever its frame would
/// bring all the queues together above 1 - <see cref="ProtectedShare"/> of the budget, rounded
/// down; the protected class may fill all of it. So when the disk stalls, the stream that gives
/// way is refused first and the protected one still has room, however many streams of the other
/// class push. The limit is on all queues together, not on one class's own: the class that gives
/// way stops at three quarters even when no protected stream exists, and gets nothing while the
/// protected class alone holds three quarters or more.
/// With <see cref="WriteQueuePriority.Equal"/> both may fill all of it, first come first served:
/// a frame is refused for its size and the room left, never for its class.
/// </para>
/// <para>
/// The budget counts bytes, not frames: it cannot tell whose bytes are given back. Whoever
/// reserves must release exactly what it reserved, exactly once, whether the frame was written,
/// abandoned or never queued. Releasing more than is reserved in all is caught here; releasing
/// twice while other frames are queued is not, and would let the queues outgrow the budget.
/// </para>
/// <para>
/// Threading: safe for any number of threads. Every member is one short step under one lock,
/// a few additions and comparisons with no waiting, allocation, logging or I/O inside, so a
/// receive thread is answered at once: it never waits for room, and nothing that takes time
/// may ever be done while holding that lock.
/// </para>
/// </summary>
public sealed class WriteQueueBudget
{
    /// <summary>The share of the budget only the protected class may use.</summary>
    public const double ProtectedShare = 0.25;

    /// <summary>The least the budget is when it is taken from the machine's memory.</summary>
    public const long MinimumBytes = 64L * 1024 * 1024;

    private readonly Lock _gate = new();
    private long _total;
    private long _givingWayCeiling;
    private long _used;
    private WriteQueuePriority _priority;

    /// <param name="totalBytes">The whole budget; more than nothing.</param>
    /// <param name="priority">Which class of stream gives way first.</param>
    public WriteQueueBudget(long totalBytes, WriteQueuePriority priority)
    {
        Validate(totalBytes, priority);
        _total = totalBytes;
        _givingWayCeiling = GivingWayCeiling(totalBytes);
        _priority = priority;
    }

    public long TotalBytes
    {
        get
        {
            lock (_gate)
            {
                return _total;
            }
        }
    }

    /// <summary>Bytes reserved and not released. Above <see cref="TotalBytes"/> only after the budget was made smaller than what was queued.</summary>
    public long UsedBytes
    {
        get
        {
            lock (_gate)
            {
                return _used;
            }
        }
    }

    public WriteQueuePriority Priority
    {
        get
        {
            lock (_gate)
            {
                return _priority;
            }
        }
    }

    /// <summary>The budget when the setting is unset: 1/16 of the machine's memory, at least <see cref="MinimumBytes"/>.</summary>
    public static long DefaultBytes(long totalMemoryBytes) => Math.Max(MinimumBytes, totalMemoryBytes / 16);

    /// <summary>
    /// Takes <paramref name="bytes"/> out of the budget for a frame of a stream, or refuses and takes nothing.
    /// It never waits: a frame larger than the whole budget is refused every time.
    /// </summary>
    public bool TryReserve(StreamRole role, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (role is not (StreamRole.Main or StreamRole.Sub))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "There is no such stream.");
        }

        lock (_gate)
        {
            long ceiling = GivesWay(role) ? _givingWayCeiling : _total;

            // Not "_used + bytes > ceiling": that sum wraps for a huge size and would let it in.
            // The room is negative while a budget made smaller is still overfull.
            if (bytes > ceiling - _used)
            {
                return false;
            }

            _used += bytes;
            return true;
        }
    }

    /// <summary>Gives back what a written or abandoned frame had reserved. Call it once for each reservation, with the same size.</summary>
    /// <exception cref="InvalidOperationException">More is released than is reserved: a bug in the caller. Nothing is changed.</exception>
    public void Release(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        long used;
        lock (_gate)
        {
            used = _used;
            if (bytes <= used)
            {
                _used = used - bytes;
                return;
            }
        }

        throw new InvalidOperationException($"{bytes} bytes were released and only {used} are reserved.");
    }

    /// <summary>
    /// A changed setting. It applies to the next frame; frames already queued stay counted, so a
    /// budget made smaller refuses everything until the queue has drained below it.
    /// </summary>
    public void Reconfigure(long totalBytes, WriteQueuePriority priority)
    {
        Validate(totalBytes, priority);
        long givingWayCeiling = GivingWayCeiling(totalBytes);
        lock (_gate)
        {
            _total = totalBytes;
            _givingWayCeiling = givingWayCeiling;
            _priority = priority;
        }
    }

    private static void Validate(long totalBytes, WriteQueuePriority priority)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalBytes);
        if (priority is not (WriteQueuePriority.ProtectLowQuality or WriteQueuePriority.ProtectHighQuality or WriteQueuePriority.Equal))
        {
            throw new ArgumentOutOfRangeException(nameof(priority), priority, "There is no such priority.");
        }
    }

    /// <summary>What the class that gives way may fill the queues to, rounded down. Decimal, so it is exact for any size.</summary>
    private static long GivingWayCeiling(long totalBytes) => (long)(totalBytes * (1 - (decimal)ProtectedShare));

    private bool GivesWay(StreamRole role) => _priority switch
    {
        WriteQueuePriority.ProtectLowQuality => role == StreamRole.Main,
        WriteQueuePriority.ProtectHighQuality => role == StreamRole.Sub,
        _ => false,
    };
}
