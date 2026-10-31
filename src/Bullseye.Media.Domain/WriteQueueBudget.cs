using System.Diagnostics.CodeAnalysis;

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

/// <summary>Why <see cref="WriteQueueBudget"/> did not take a frame.</summary>
public enum WriteQueueRefusal
{
    /// <summary>It was taken.</summary>
    None,

    /// <summary>All the queues together leave no room for it: the disk is too slow.</summary>
    BudgetFull,

    /// <summary>There is room, but the frame's class gives way and already holds its share: the disk is too slow.</summary>
    ClassAtItsShare,

    /// <summary>
    /// The frame is larger than the whole budget, or than its class's share of it, so it would be refused
    /// with every queue empty. The disk is not the cause: the budget is set too small for this stream.
    /// </summary>
    NeverFits,
}

/// <summary>The budget at one instant.</summary>
/// <param name="TotalBytes">The whole budget.</param>
/// <param name="UsedBytes">Reserved and not released, by all streams. Above <paramref name="TotalBytes"/> only after the budget was made smaller than what was queued.</param>
/// <param name="MainBytes">The part of <paramref name="UsedBytes"/> that main streams hold.</param>
/// <param name="SubBytes">The part of <paramref name="UsedBytes"/> that sub streams hold.</param>
/// <param name="Priority">Which class gives way first.</param>
/// <param name="DoubleReleases">How many times a reservation was released again after its first release. Anything but zero is a bug in a caller.</param>
public readonly record struct WriteQueueUsage(long TotalBytes, long UsedBytes, long MainBytes, long SubBytes, WriteQueuePriority Priority, long DoubleReleases);

/// <summary>
/// The memory every stream's write queue shares (<c>storage.write_queue_budget_bytes</c>).
/// Receiving never waits for the disk: a frame that does not fit is refused here, and its stream
/// drops whole groups of pictures until one fits again. There is no fixed amount per stream.
/// <para>
/// Which stream gives way first: the class that gives way may hold, in its own queued frames, at
/// most 1 - <see cref="ProtectedShare"/> of the budget, rounded down; the protected class may take
/// everything that is free. So when the disk stalls, the class that gives way is refused first, and
/// however many of its streams push, a quarter is left that only the protected class can use.
/// Nothing is kept back for the class that gives way: while the protected class holds all of the
/// budget it gets nothing.
/// With <see cref="WriteQueuePriority.Equal"/> neither class has a share: first come, first served,
/// a frame is refused for its size and the room left, never for its class, and one class can hold
/// the whole budget until its frames are written.
/// </para>
/// <para>
/// The share is counted whether or not any stream of the protected class exists. A recorder with
/// only main streams under <see cref="WriteQueuePriority.ProtectLowQuality"/> would leave a quarter
/// of the budget unused for sub streams that are not there. The budget does not know which streams
/// are recorded; the host does, and must construct and reconfigure the budget with
/// <see cref="PriorityFor"/> of the configured priority, which is <see cref="WriteQueuePriority.Equal"/>
/// when there is nothing to protect.
/// </para>
/// <para>
/// A frame that is taken comes back as a <see cref="WriteQueueReservation"/>, which whoever queued
/// the frame must release once: when the frame is written, when it is abandoned, or when it could
/// not be queued after all. A reservation never released keeps its bytes for good.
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
    private long _givingWayShare;
    private long _usedMain;
    private long _usedSub;
    private long _doubleReleases;
    private WriteQueuePriority _priority;

    /// <param name="totalBytes">The whole budget; more than nothing.</param>
    /// <param name="priority">Which class of stream gives way first; from <see cref="PriorityFor"/>.</param>
    public WriteQueueBudget(long totalBytes, WriteQueuePriority priority)
    {
        Validate(totalBytes, priority);
        _total = totalBytes;
        _givingWayShare = GivingWayShare(totalBytes);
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
                return _usedMain + _usedSub;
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

    /// <summary>How many times a reservation was released again after its first release. Anything but zero is a bug in a caller; the count of bytes is not harmed by it.</summary>
    public long DoubleReleases
    {
        get
        {
            lock (_gate)
            {
                return _doubleReleases;
            }
        }
    }

    /// <summary>The budget when the setting is unset: 1/16 of the machine's memory, at least <see cref="MinimumBytes"/>.</summary>
    public static long DefaultBytes(long totalMemoryBytes) => Math.Max(MinimumBytes, totalMemoryBytes / 16);

    /// <summary>
    /// The smallest budget that can ever take a frame of <paramref name="largestFrameBytes"/> whatever
    /// the priority and the frame's class: the one whose share for the class that gives way holds it.
    /// A budget below this for a stream's largest keyframe refuses that stream for good
    /// (<see cref="WriteQueueRefusal.NeverFits"/>), so a configured budget is checked against it.
    /// </summary>
    public static long SmallestBytesFor(long largestFrameBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(largestFrameBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(largestFrameBytes, GivingWayShare(long.MaxValue));
        return (long)Math.Ceiling(largestFrameBytes / (1 - (decimal)ProtectedShare));
    }

    /// <summary>
    /// The priority to give the budget: the configured one while a stream of the class it protects is
    /// recorded, and <see cref="WriteQueuePriority.Equal"/> when none is, so that no part of the budget
    /// is kept for streams that do not exist.
    /// </summary>
    /// <param name="configured">The setting, <c>storage.slow_disk_priority</c>.</param>
    /// <param name="mainRecorded">Whether any main stream is recorded.</param>
    /// <param name="subRecorded">Whether any sub stream is recorded.</param>
    public static WriteQueuePriority PriorityFor(WriteQueuePriority configured, bool mainRecorded, bool subRecorded) => configured switch
    {
        WriteQueuePriority.ProtectLowQuality => subRecorded ? configured : WriteQueuePriority.Equal,
        WriteQueuePriority.ProtectHighQuality => mainRecorded ? configured : WriteQueuePriority.Equal,
        WriteQueuePriority.Equal => configured,
        _ => throw new ArgumentOutOfRangeException(nameof(configured), configured, "There is no such priority."),
    };

    /// <summary>
    /// What the class of <paramref name="role"/> may hold in all under <paramref name="usage"/>: three quarters of the
    /// budget, rounded down, for the class that gives way; the whole budget otherwise. The rule <see cref="TryReserve(StreamRole, long, out WriteQueueReservation?, out WriteQueueRefusal)"/> applies.
    /// </summary>
    public static long ShareFor(WriteQueueUsage usage, StreamRole role)
    {
        bool givesWay = usage.Priority switch
        {
            WriteQueuePriority.ProtectLowQuality => role == StreamRole.Main,
            WriteQueuePriority.ProtectHighQuality => role == StreamRole.Sub,
            _ => false,
        };
        return givesWay ? GivingWayShare(usage.TotalBytes) : usage.TotalBytes;
    }

    /// <summary>
    /// Takes <paramref name="bytes"/> out of the budget for a frame of a stream, or refuses and takes nothing.
    /// It never waits: a frame larger than the whole budget is refused every time.
    /// </summary>
    /// <param name="role">The class of the frame's stream.</param>
    /// <param name="bytes">The frame's size; more than nothing.</param>
    /// <param name="reservation">What to release once the frame is written or abandoned; null when refused.</param>
    public bool TryReserve(StreamRole role, long bytes, [NotNullWhen(true)] out WriteQueueReservation? reservation) =>
        TryReserve(role, bytes, out reservation, out _);

    /// <inheritdoc cref="TryReserve(StreamRole, long, out WriteQueueReservation?)"/>
    /// <param name="role">The class of the frame's stream.</param>
    /// <param name="bytes">The frame's size; more than nothing.</param>
    /// <param name="reservation">What to release once the frame is written or abandoned; null when refused.</param>
    /// <param name="refusal">Why the frame was refused; <see cref="WriteQueueRefusal.None"/> when it was taken.</param>
    public bool TryReserve(StreamRole role, long bytes, [NotNullWhen(true)] out WriteQueueReservation? reservation, out WriteQueueRefusal refusal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (role is not (StreamRole.Main or StreamRole.Sub))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "There is no such stream.");
        }

        lock (_gate)
        {
            refusal = Refusal(role, bytes);
            if (refusal == WriteQueueRefusal.None)
            {
                if (role == StreamRole.Main)
                {
                    _usedMain += bytes;
                }
                else
                {
                    _usedSub += bytes;
                }
            }
        }

        // Made outside the lock: nothing allocates while holding it. Nobody else can release these bytes meanwhile.
        reservation = refusal == WriteQueueRefusal.None ? new WriteQueueReservation(this, role, bytes) : null;
        return reservation is not null;
    }

    /// <summary>
    /// Takes <paramref name="bytes"/> for an audio frame of a stream, or refuses and takes nothing (D5: audio gives way before
    /// any video, whatever the priority). Audio is taken only while, with it, all the queues hold at most half the budget and
    /// the frame's class at most half of what it may hold. A video frame is refused only when the budget is full or its class is
    /// at its share, so audio of either class is refused well before any video frame is. The bytes count for the class and are
    /// released as a video frame's are.
    /// </summary>
    /// <param name="role">The class of the frame's stream.</param>
    /// <param name="bytes">The frame's size; more than nothing.</param>
    /// <param name="reservation">What to release once the frame is written or abandoned; null when refused.</param>
    public bool TryReserveAudio(StreamRole role, long bytes, [NotNullWhen(true)] out WriteQueueReservation? reservation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (role is not (StreamRole.Main or StreamRole.Sub))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "There is no such stream.");
        }

        bool taken;
        lock (_gate)
        {
            bool givesWay = _priority switch
            {
                WriteQueuePriority.ProtectLowQuality => role == StreamRole.Main,
                WriteQueuePriority.ProtectHighQuality => role == StreamRole.Sub,
                _ => false,
            };
            long held = role == StreamRole.Main ? _usedMain : _usedSub;
            long share = givesWay ? _givingWayShare : _total;

            // Room, never sums: see Refusal.
            taken = bytes <= (_total / 2) - (_usedMain + _usedSub) && bytes <= (share / 2) - held;
            if (taken)
            {
                if (role == StreamRole.Main)
                {
                    _usedMain += bytes;
                }
                else
                {
                    _usedSub += bytes;
                }
            }
        }

        // Made outside the lock, as in TryReserve.
        reservation = taken ? new WriteQueueReservation(this, role, bytes) : null;
        return taken;
    }

    /// <summary>Total, used, used by each class, priority and double releases, all read at the same instant.</summary>
    public WriteQueueUsage Snapshot()
    {
        lock (_gate)
        {
            return new WriteQueueUsage(_total, _usedMain + _usedSub, _usedMain, _usedSub, _priority, _doubleReleases);
        }
    }

    /// <summary>
    /// A changed setting. It applies to the next frame; frames already queued stay counted for their
    /// class, so a budget made smaller refuses everything until the queues have drained below it, and
    /// a class that now gives way is refused until it holds less than its share.
    /// </summary>
    public void Reconfigure(long totalBytes, WriteQueuePriority priority)
    {
        Validate(totalBytes, priority);
        long givingWayShare = GivingWayShare(totalBytes);
        lock (_gate)
        {
            _total = totalBytes;
            _givingWayShare = givingWayShare;
            _priority = priority;
        }
    }

    /// <summary>The first and only giving back of a reservation's bytes. Only <see cref="WriteQueueReservation.Release"/> calls it, once.</summary>
    internal void GiveBack(StreamRole role, long bytes)
    {
        lock (_gate)
        {
            if (role == StreamRole.Main)
            {
                _usedMain -= bytes;
            }
            else
            {
                _usedSub -= bytes;
            }
        }
    }

    internal void CountDoubleRelease()
    {
        lock (_gate)
        {
            _doubleReleases++;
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

    /// <summary>What the class that gives way may hold, rounded down. Decimal, so it is exact for any size.</summary>
    private static long GivingWayShare(long totalBytes) => (long)(totalBytes * (1 - (decimal)ProtectedShare));

    /// <summary>
    /// Call under the lock. Every comparison is "size against room", never "sum against limit": a sum
    /// wraps for a huge size and would let it in. Room is negative while a budget made smaller, or a
    /// class the priority turned against, still holds more than it now may.
    /// </summary>
    private WriteQueueRefusal Refusal(StreamRole role, long bytes)
    {
        bool givesWay = _priority switch
        {
            WriteQueuePriority.ProtectLowQuality => role == StreamRole.Main,
            WriteQueuePriority.ProtectHighQuality => role == StreamRole.Sub,
            _ => false,
        };
        long used = _usedMain + _usedSub;
        long share = givesWay ? _givingWayShare : _total;
        if (bytes > share)
        {
            return WriteQueueRefusal.NeverFits;
        }

        if (bytes > _total - used)
        {
            return WriteQueueRefusal.BudgetFull;
        }

        if (givesWay && bytes > share - (role == StreamRole.Main ? _usedMain : _usedSub))
        {
            return WriteQueueRefusal.ClassAtItsShare;
        }

        return WriteQueueRefusal.None;
    }
}

/// <summary>
/// The bytes one queued frame holds of the <see cref="WriteQueueBudget"/>. It can be made only by
/// the budget, for bytes it really took, and gives them back once: a second
/// <see cref="Release"/> does nothing but count itself, so no mistake in a caller can give back
/// bytes that were not reserved or the same bytes twice.
/// <para>
/// An object and not a struct: a struct could be copied and each copy released. Making that safe
/// without allocating needs a table of slots with generations inside the budget, more to go wrong
/// under the lock than 40 bytes for a frame that already has its data and its queued work on the heap.
/// </para>
/// <para>Threading: safe for any number of threads; exactly one release takes effect.</para>
/// </summary>
public sealed class WriteQueueReservation
{
    private readonly WriteQueueBudget _budget;
    private int _released;

    internal WriteQueueReservation(WriteQueueBudget budget, StreamRole role, long bytes)
    {
        _budget = budget;
        Role = role;
        Bytes = bytes;
    }

    /// <summary>The class of stream the bytes are counted for.</summary>
    public StreamRole Role { get; }

    public long Bytes { get; }

    public bool IsReleased => Volatile.Read(ref _released) != 0;

    /// <summary>
    /// Gives the bytes back to the budget. Call it once, when the frame is written, abandoned or could
    /// not be queued. It never throws and never waits; a second call changes nothing and is counted in
    /// <see cref="WriteQueueBudget.DoubleReleases"/>.
    /// </summary>
    public void Release()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _budget.GiveBack(Role, Bytes);
        }
        else
        {
            _budget.CountDoubleRelease();
        }
    }
}
