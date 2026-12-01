using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>Which background work a <see cref="BackgroundPacing.Session"/> paces: what its turns are, and whether it counts in the second look's totals.</summary>
public enum BackgroundWork
{
    /// <summary>The second look at skipped frames: a turn is one frame into the detector. Counted in <see cref="BackgroundPacing.ToWire"/>.</summary>
    Recheck,

    /// <summary>A module's work on old footage (catch-up, re-index, scene work): a turn is one step of the job. Not counted in the second look's totals.</summary>
    Module,
}

/// <summary>
/// The AI host's one <see cref="BackgroundPace"/>, shared by every background class of tier-2 work (the hourly cap and the overnight
/// budget are gone; background work runs whenever the live cameras leave room, and gives it back within one window of a live spike). Each background
/// job runs a <see cref="Session"/>; the sessions share one rate, one window and one spacing of turns, so two jobs at once go no faster than one and a
/// skip halves the rate once, not once per job. Every <see cref="BackgroundPace.Window"/> it reads the live frames' wait behind the second look
/// (<see cref="InferenceWorker.LiveWait"/>) and the live busy skips background work caused (<see cref="LatestFrameSlot.ShedByRecheck"/> and
/// <see cref="LatestFrameSlot.ShedByModuleWork"/>; the box's own skips, which it did not cause, do not slow it), and lets a turn in at most every
/// 1/rate seconds, or at once while the pace is <see cref="BackgroundPace.Unpaced"/>. The pace carries over from one job to the next; after
/// <see cref="FreshAfter"/> without one it is rested (<see cref="BackgroundPace.Rested"/>). The second look's running totals go out with the AI host's status.
/// </summary>
public sealed class BackgroundPacing
{
    /// <summary>A pace not used for this long is rested: a healthy one keeps its rate but closes until a clean window; a paused one starts again at the floor.</summary>
    public static readonly TimeSpan FreshAfter = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest a live module job (alert or detection work) may take, from its call to its answer, before background work counts as in its way
    /// (lower classes yield by pace, measured from the live frames and from the higher class's latency). A face or plate job on
    /// the CPU takes one to three seconds; five is well past that and well inside the job's own bound.
    /// </summary>
    public static readonly TimeSpan LiveJobTarget = TimeSpan.FromSeconds(5);

    /// <summary>How often a paced turn looks again whether it has come: a rate that rose lets it in this soon.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(100);

    private readonly Func<(long Frames, TimeSpan Waited)> _liveWait;
    private readonly Func<long> _liveSkips;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly List<Session> _active = [];
    private BackgroundPace? _pace;
    private long _endedAt;
    private long? _lastEntry;

    // The window all sessions share, and the live figures at its start.
    private long _windowFrom;
    private long _lastFrames;
    private TimeSpan _lastWaited;
    private long _lastSkips;

    // The second look's totals.
    private double _runningSeconds;
    private long _frames;
    private long _skipsWhileRunning;
    private long _recheckGranted;

    // Live module jobs over their target since the window began: each counts as a live skip background work caused.
    private long _slowLiveJobs;

    /// <param name="liveWait">The live frames taken and their wait behind the second look, as running totals.</param>
    /// <param name="liveSkips">The live busy skips background work caused, as a running total (it may fall when a camera goes).</param>
    public BackgroundPacing(Func<(long Frames, TimeSpan Waited)> liveWait, Func<long> liveSkips, TimeProvider time)
        : this(liveWait, liveSkips, time, startAtFloor: false)
    {
    }

    /// <param name="startAtFloor">Its first pace at the floor, closed, as one after a pause: what the tests of the control law from the floor use.</param>
    internal BackgroundPacing(Func<(long Frames, TimeSpan Waited)> liveWait, Func<long> liveSkips, TimeProvider time, bool startAtFloor)
    {
        _liveWait = liveWait ?? throw new ArgumentNullException(nameof(liveWait));
        _liveSkips = liveSkips ?? throw new ArgumentNullException(nameof(liveSkips));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _startAtFloor = startAtFloor;
    }

    private readonly bool _startAtFloor;

    /// <summary>The second look's totals since the AI host started, for its status: the time its jobs ran, the frames they let in, and the live busy skips meanwhile.</summary>
    public RecheckPacingTotals ToWire()
    {
        lock (_gate)
        {
            return new RecheckPacingTotals { RunningSeconds = _runningSeconds, Frames = _frames, LiveSkips = _skipsWhileRunning };
        }
    }

    /// <summary>
    /// A live module job (alert or detection work) was answered after <paramref name="took"/>. Over <see cref="LiveJobTarget"/>, the window it falls in
    /// counts it as a live skip background work caused: the pace halves, as for a skipped live frame. Heard only when background work ran beside
    /// it: running now, or when it asked (<paramref name="beside"/>, <see cref="Busy"/> then). Heard after the last background job ended, it is
    /// applied as the next one starts.
    /// </summary>
    public void LiveJobTook(TimeSpan took, bool beside = false)
    {
        lock (_gate)
        {
            _slowLiveJobs += (beside || _active.Count > 0) && took > LiveJobTarget ? 1 : 0;
        }
    }

    /// <summary>Whether background work is running now: a live job asking now runs beside it.</summary>
    public bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _active.Count > 0;
            }
        }
    }

    /// <summary>A background job starts: its pacing, until it is disposed.</summary>
    public Session Begin(BackgroundWork work = BackgroundWork.Recheck)
    {
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            if (_active.Count == 0)
            {
                bool rested = _pace is not null && _time.GetElapsedTime(_endedAt, now) >= FreshAfter;
                if (_pace is null)
                {
                    // Nothing heard yet: open (PR 558 review: a pace that began at its floor spaced idle starts 4 s apart).
                    _pace = new BackgroundPace(_time, open: !_startAtFloor);
                }
                else if (rested && !_pace.Healthy)
                {
                    // It was paused or at its floor when the last job ended: it tries again gently, from the floor.
                    _pace = new BackgroundPace(_time, open: false);
                }
                else if (rested)
                {
                    // A pace that was healthy keeps its rate, closed until one clean window (no climb from the floor after every gap).
                    _pace.Rested();
                }

                if (_slowLiveJobs > 0)
                {
                    // A slow live job heard after the last background job ended, which it ran beside: applied as this one starts.
                    _pace.Observe(TimeSpan.Zero, _slowLiveJobs);
                    _slowLiveJobs = 0;
                }

                _windowFrom = now;
                (_lastFrames, _lastWaited) = _liveWait();
                _lastSkips = _liveSkips();
            }

            var session = new Session(this, work, now);
            _active.Add(session);
            return session;
        }
    }

    // Under the gate. The window's figures; a part-window (the last job's last) only goes into the totals: too short to judge the pace by its wait,
    // but a skip it caused still counts.
    private void Close(long now, bool flush)
    {
        TimeSpan ran = _time.GetElapsedTime(_windowFrom, now);
        if (ran < BackgroundPace.Window && !flush)
        {
            return;
        }

        (long frames, TimeSpan waited) = _liveWait();
        long skips = _liveSkips();
        long newFrames = frames - _lastFrames;
        TimeSpan meanWait = newFrames > 0 ? (waited - _lastWaited) / newFrames : TimeSpan.Zero;

        // A camera that went takes its skips out of the total: nothing was skipped then. A live module job over its target counts as one.
        long frameSkips = Math.Max(0, skips - _lastSkips);
        long newSkips = frameSkips + _slowLiveJobs;
        _slowLiveJobs = 0;
        (_lastFrames, _lastWaited, _lastSkips, _windowFrom) = (frames, waited, skips, now);
        if (!flush || newSkips > 0)
        {
            _pace!.Observe(flush || meanWait < TimeSpan.Zero ? TimeSpan.Zero : meanWait, newSkips);
        }

        bool recheck = false;
        foreach (Session session in _active)
        {
            if (session.Work == BackgroundWork.Recheck)
            {
                recheck = true;
                AccountRecheck(session, now);
            }
        }

        _skipsWhileRunning += recheck ? frameSkips : 0;
    }

    // Under the gate: a second look's time and frames since they were last counted.
    private void AccountRecheck(Session session, long now)
    {
        _runningSeconds += _time.GetElapsedTime(session.AccountedFrom, now).TotalSeconds;
        session.AccountedFrom = now;
        _frames += _recheckGranted;
        _recheckGranted = 0;
    }

    private void Tick()
    {
        lock (_gate)
        {
            Close(_time.GetTimestamp(), flush: false);
        }
    }

    private void Ended(Session session)
    {
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            if (_active.Count == 1)
            {
                // The last job: its part-window, and the pace starts to age.
                Close(now, flush: true);
                _endedAt = now;
            }
            else if (session.Work == BackgroundWork.Recheck)
            {
                AccountRecheck(session, now);
            }

            _active.Remove(session);
        }
    }

    // Under the gate: whether a turn may go now, else how long to wait before looking again.
    private bool TryTurn(Session session, long now, out TimeSpan wait)
    {
        wait = LookEvery;
        BackgroundPace pace = _pace!;
        double rate = pace.Rate;
        if (!pace.Unpaced)
        {
            if (rate <= 0)
            {
                return false;
            }

            TimeSpan since = _lastEntry is { } last ? _time.GetElapsedTime(last, now) : TimeSpan.MaxValue;
            TimeSpan every = TimeSpan.FromSeconds(1 / rate);
            if (since < every)
            {
                wait = every - since < LookEvery ? every - since : LookEvery;
                return false;
            }
        }

        _lastEntry = now;
        _recheckGranted += session.Work == BackgroundWork.Recheck ? 1 : 0;
        return true;
    }

    /// <summary>One job's pacing. <see cref="Tick"/> from the job's own loop; <see cref="TurnAsync"/> before each of its turns.</summary>
    public sealed class Session : IDisposable
    {
        private const long NotAsking = long.MinValue;

        private readonly BackgroundPacing _owner;
        private long _pacedTicks;
        private long _askedAt = NotAsking;
        private bool _disposed;

        internal Session(BackgroundPacing owner, BackgroundWork work, long began)
        {
            _owner = owner;
            Work = work;
            AccountedFrom = began;
        }

        /// <summary>What it paces.</summary>
        public BackgroundWork Work { get; }

        /// <summary>Under the owner's gate: since when its time is not yet in the second look's totals.</summary>
        internal long AccountedFrom { get; set; }

        /// <summary>Turns a second the job may take now; 0 while paused.</summary>
        public double Rate
        {
            get
            {
                lock (_owner._gate)
                {
                    return _owner._pace!.Rate;
                }
            }
        }

        /// <summary>The pace is open: turns go at once.</summary>
        public bool Unpaced
        {
            get
            {
                lock (_owner._gate)
                {
                    return _owner._pace!.Unpaced;
                }
            }
        }

        /// <summary>
        /// The time the job's turns waited, the wait going on now included: not the job's cost, and not counted against the job's time limit.
        /// </summary>
        public TimeSpan Paced
        {
            get
            {
                long ticks = Interlocked.Read(ref _pacedTicks);
                long asked = Interlocked.Read(ref _askedAt);
                return TimeSpan.FromTicks(asked == NotAsking ? ticks : ticks + _owner._time.GetElapsedTime(asked).Ticks);
            }
        }

        /// <summary>Paused: no turn comes until the pace tries again.</summary>
        public bool Paused
        {
            get
            {
                lock (_owner._gate)
                {
                    return _owner._pace!.Rate <= 0;
                }
            }
        }

        /// <summary>
        /// Waits for the job's next turn, ticking the pace each look (every 100 ms) so a wait never keeps it from hearing the live frames. False, the
        /// job to give way, when <paramref name="giveUp"/> says so (a live job wants its place), when the pace pauses and <paramref name="throughPause"/>
        /// is not set, or when no turn came within <paramref name="within"/>. A job waits out its pace's turns, however far apart, only while the pace
        /// runs (PR 551 fourth check: giving way after every frame at the floor read and decoded each GOP again); a paused pace is a wait it does
        /// holding nothing. Before it takes anything, a job waits through a pause, up to its limit.
        /// </summary>
        public async Task<bool> NextTurnAsync(Func<bool> giveUp, bool throughPause, TimeSpan within, CancellationToken cancellation)
        {
            ArgumentNullException.ThrowIfNull(giveUp);
            long asked = _owner._time.GetTimestamp();
            while (true)
            {
                if (giveUp())
                {
                    return false;
                }

                Tick();
                if ((!throughPause && Paused) || _owner._time.GetElapsedTime(asked) >= within)
                {
                    return false;
                }

                using var look = new CancellationTokenSource(LookEvery, _owner._time);
                using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellation, look.Token);
                try
                {
                    await TurnAsync(either.Token).ConfigureAwait(false);
                    return true;
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                }
            }
        }

        /// <summary>Closes the shared window once it is <see cref="BackgroundPace.Window"/> long: its figures go to the pace once, whichever job ticks.</summary>
        public void Tick() => _owner.Tick();

        /// <summary>Waits for the job's next turn: at most one every 1/rate seconds across every job, none while paused, at once while unpaced.</summary>
        public async Task TurnAsync(CancellationToken cancellation)
        {
            long asked = _owner._time.GetTimestamp();
            Interlocked.Exchange(ref _askedAt, asked);
            try
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TimeSpan wait;
                    lock (_owner._gate)
                    {
                        if (_owner.TryTurn(this, _owner._time.GetTimestamp(), out wait))
                        {
                            return;
                        }
                    }

                    await Task.Delay(wait, _owner._time, cancellation).ConfigureAwait(false);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _askedAt, NotAsking);
                Interlocked.Add(ref _pacedTicks, _owner._time.GetElapsedTime(asked).Ticks);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _owner.Ended(this);
        }
    }
}
