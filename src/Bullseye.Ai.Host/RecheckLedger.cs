namespace Bullseye.Ai.Host;

/// <summary>Where the second look's detector time stood when a live frame went into its slot: what <see cref="RecheckLedger.Overlap"/> counts from.</summary>
/// <param name="Total">The second look's detector time so far, in finished inferences (Stopwatch ticks).</param>
/// <param name="RunningSince">When the second-look inference in the detector then began (Stopwatch ticks); 0 when none was.</param>
public readonly record struct RecheckStamp(long Total, long RunningSince);

/// <summary>
/// The second look's time in the detector, as the worker's thread records it and any thread reads it: a running total of its finished inferences, and
/// the start of the one in the detector now. A live frame is stamped with it as it goes into its slot (<see cref="Stamp"/>), and how long a second look
/// held the detector while the frame waited is the difference later (<see cref="Overlap"/>). Monotonic, so a long backlog of live frames credits a frame
/// only with the second look's own time, never with the whole wait.
/// </summary>
public sealed class RecheckLedger
{
    private long _total;
    private long _runningSince;

    // A seqlock over the two: the one writer makes it odd before it writes them and even after.
    private long _version;

    /// <summary>Where it stands now: the total and the running start of one moment, never one from before an inference ended and one from after. Any thread.</summary>
    public RecheckStamp Stamp()
    {
        // Read the version, both fields, the version again: a version that was odd, or changed, means the writer was in between; read again.
        var spin = default(SpinWait);
        while (true)
        {
            long before = Volatile.Read(ref _version);
            if ((before & 1) == 0)
            {
                long total = Volatile.Read(ref _total);
                long running = Volatile.Read(ref _runningSince);
                if (Volatile.Read(ref _version) == before)
                {
                    return new RecheckStamp(total, running);
                }
            }

            spin.SpinOnce();
        }
    }

    /// <summary>A second-look inference begins. The worker's thread.</summary>
    public void Began(long at) => Write(Volatile.Read(ref _total), at);

    /// <summary>It ended. The worker's thread.</summary>
    public void Ended(long at)
    {
        long since = Volatile.Read(ref _runningSince);
        if (since == 0)
        {
            return;
        }

        Write(Volatile.Read(ref _total) + (at - since), 0);
    }

    // The one writer: odd version, both fields, even version.
    private void Write(long total, long runningSince)
    {
        Interlocked.Increment(ref _version);
        Volatile.Write(ref _total, total);
        Volatile.Write(ref _runningSince, runningSince);
        Interlocked.Increment(ref _version);
    }

    /// <summary>
    /// The second look's detector time between <paramref name="offeredAt"/>, when the frame stamped <paramref name="stamp"/> went into its slot, and
    /// <paramref name="now"/>, in Stopwatch ticks: its inferences that ended since, less the part before the stamp of one running then, and the part
    /// after it of one running now. Any thread.
    /// </summary>
    public long Overlap(long offeredAt, RecheckStamp stamp, long now)
    {
        (long total, long running) = Stamp();
        long overlap = total - stamp.Total;
        if (stamp.RunningSince != 0)
        {
            // The inference running at the stamp: if it has ended, its part before the stamp is in the total and not the frame's.
            overlap -= running == stamp.RunningSince ? 0 : offeredAt - stamp.RunningSince;
        }

        if (running != 0 && running != stamp.RunningSince)
        {
            overlap += now - Math.Max(running, offeredAt);
        }
        else if (running != 0)
        {
            overlap += now - offeredAt;
        }

        return Math.Max(0, overlap);
    }
}
