namespace Bullseye.Ai.Host;

/// <summary>Where a module's background work stood when a live frame went into its slot: what <see cref="ModuleWorkLedger.Overlap"/> counts from.</summary>
/// <param name="Done">The time of the pieces finished so far (Stopwatch ticks, added over pieces running at once).</param>
/// <param name="Running">The pieces computing then.</param>
/// <param name="StartsOfRunning">Their start times added up (Stopwatch ticks).</param>
public readonly record struct ModuleWorkStamp(long Done, int Running, long StartsOfRunning)
{
    /// <summary>The compute time up to <paramref name="at"/> as this stamp knew it: the done pieces, and the running ones up to then.</summary>
    public long At(long at) => Done + (Running * at) - StartsOfRunning;
}

/// <summary>
/// A module's background tier-2 work (catch-up, re-index) computing, as compute time that any thread reads: the pieces done, and those computing now.
/// A live frame is stamped with it as it goes into its slot (<see cref="Stamp"/>); when the frame is replaced unread, the skip is the background work's
/// only when that work computed for half the frame's wait or more (<see cref="Caused"/>), as for the second look (<see cref="InferenceWorker.CausedByRecheck"/>).
/// The box's own skips, with no background work in the way, never slow the background pace (PR 551 review). Kept apart from
/// <see cref="RecheckLedger"/>: which skips get a second look stays the second look's own business.
/// </summary>
public sealed class ModuleWorkLedger
{
    private readonly Lock _gate = new();
    private long _done;
    private int _running;
    private long _startsOfRunning;

    /// <summary>A piece begins computing now; returns its start, for <see cref="Ended(long)"/>.</summary>
    public long Began()
    {
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        Began(at);
        return at;
    }

    /// <summary>A piece begun at <paramref name="began"/> ends now.</summary>
    public void Ended(long began) => Ended(began, System.Diagnostics.Stopwatch.GetTimestamp());

    /// <summary>A piece begins at <paramref name="at"/> (Stopwatch ticks).</summary>
    internal void Began(long at)
    {
        lock (_gate)
        {
            _running++;
            _startsOfRunning += at;
        }
    }

    /// <summary>A piece begun at <paramref name="began"/> ends at <paramref name="at"/>.</summary>
    internal void Ended(long began, long at)
    {
        lock (_gate)
        {
            _running--;
            _startsOfRunning -= began;
            _done += Math.Max(0, at - began);
        }
    }

    /// <summary>Where it stands now.</summary>
    public ModuleWorkStamp Stamp()
    {
        lock (_gate)
        {
            return new ModuleWorkStamp(_done, _running, _startsOfRunning);
        }
    }

    /// <summary>The background compute time between <paramref name="offeredAt"/>, when the frame stamped <paramref name="stamp"/> went in, and <paramref name="now"/>.</summary>
    internal long Overlap(long offeredAt, ModuleWorkStamp stamp, long now) => Math.Max(0, Stamp().At(now) - stamp.At(offeredAt));

    /// <summary>Whether a frame replaced at <paramref name="now"/> is a skip background work caused: it computed for half the frame's wait or more.</summary>
    public bool Caused(long offeredAt, ModuleWorkStamp stamp, long now)
    {
        long overlap = Overlap(offeredAt, stamp, now);
        return overlap > 0 && overlap * 2 >= now - offeredAt;
    }
}
