using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// The AI host's one <see cref="RecheckPace"/> and what feeds it: each second-look job runs a <see cref="Session"/>, which every
/// <see cref="RecheckPace.Window"/> reads the live frames' wait behind the second look (<see cref="InferenceWorker.LiveWait"/>) and the live busy
/// skips it caused (<see cref="LatestFrameSlot.ShedByRecheck"/>; the box's own skips, which it did not cause, do not slow it), and lets a frame of the job into the detector at most every 1/rate seconds, or at once while the pace is
/// <see cref="RecheckPace.Unpaced"/>. The pace carries over from one job to the next unless the
/// detector went without a second look for <see cref="FreshAfter"/>; then it starts at the floor again. So does the spacing of its frames: a job's first
/// frame keeps its distance from the last job's. Its running totals go out with the AI host's status.
/// </summary>
public sealed class RecheckPacing
{
    /// <summary>A pace not used for this long starts again at the floor: what it learnt of the live load is out of date.</summary>
    public static readonly TimeSpan FreshAfter = TimeSpan.FromSeconds(10);

    /// <summary>How often a paced frame looks again whether its turn has come: a rate that rose lets it in this soon.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(100);

    private readonly Func<(long Frames, TimeSpan Waited)> _liveWait;
    private readonly Func<long> _liveSkips;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private RecheckPace? _pace;
    private long _endedAt;
    private double _runningSeconds;
    private long _frames;
    private long _skipsWhileRunning;
    private long? _lastEntry;

    /// <param name="liveWait">The live frames taken and their wait behind the second look, as running totals.</param>
    /// <param name="liveSkips">The live busy skips the second look caused, as a running total (it may fall when a camera goes).</param>
    public RecheckPacing(Func<(long Frames, TimeSpan Waited)> liveWait, Func<long> liveSkips, TimeProvider time)
    {
        _liveWait = liveWait ?? throw new ArgumentNullException(nameof(liveWait));
        _liveSkips = liveSkips ?? throw new ArgumentNullException(nameof(liveSkips));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>The totals since the AI host started, for its status: the time a job ran, the frames it let in, and the live busy skips it caused.</summary>
    public RecheckPacingTotals ToWire()
    {
        lock (_gate)
        {
            return new RecheckPacingTotals { RunningSeconds = _runningSeconds, Frames = _frames, LiveSkips = _skipsWhileRunning };
        }
    }

    /// <summary>A job starts: its pacing, until it is disposed.</summary>
    public Session Begin()
    {
        lock (_gate)
        {
            if (_pace is null || _time.GetElapsedTime(_endedAt) >= FreshAfter)
            {
                _pace = new RecheckPace(_time);
            }
            else
            {
                // The pace carries over; the time it went without a job is no time it was starved.
                _pace.Resumed();
            }

            return new Session(this, _pace);
        }
    }

    private void Ended()
    {
        lock (_gate)
        {
            _endedAt = _time.GetTimestamp();
        }
    }

    private long? LastEntry
    {
        get
        {
            lock (_gate)
            {
                return _lastEntry;
            }
        }
    }

    private void Entered(long at)
    {
        lock (_gate)
        {
            _lastEntry = at;
        }
    }

    private void Add(TimeSpan ran, long frames, long skips)
    {
        lock (_gate)
        {
            _runningSeconds += ran.TotalSeconds;
            _frames += frames;
            _skipsWhileRunning += skips;
        }
    }

    /// <summary>One job's pacing. <see cref="Tick"/> from the job's own loop; <see cref="TurnAsync"/> before each of its frames goes to the detector.</summary>
    public sealed class Session : IDisposable
    {
        private readonly RecheckPacing _owner;
        private readonly RecheckPace _pace;
        private readonly Lock _gate = new();
        private long _windowFrom;
        private long _lastFrames;
        private TimeSpan _lastWaited;
        private long _lastSkips;
        private long _pacedTicks;
        private long _askedAt = NotAsking;
        private long _granted;
        private long _grantedBefore;
        private bool _disposed;

        internal Session(RecheckPacing owner, RecheckPace pace)
        {
            _owner = owner;
            _pace = pace;
            _windowFrom = owner._time.GetTimestamp();
            (_lastFrames, _lastWaited) = owner._liveWait();
            _lastSkips = owner._liveSkips();
        }

        /// <summary>Frames a second the job may send now; 0 while paused.</summary>
        public double Rate
        {
            get
            {
                lock (_gate)
                {
                    return _pace.Rate;
                }
            }
        }

        private const long NotAsking = long.MinValue;

        /// <summary>
        /// The time the job's frames waited for their turn, the wait going on now included: not the job's cost, not charged to the hour's budget, and not
        /// counted against the job's time limit.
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

        /// <summary>The pace has not been above its floor for <see cref="RecheckPace.StarvedAfter"/>: the job gives way.</summary>
        public bool Starved
        {
            get
            {
                lock (_gate)
                {
                    return _pace.Starved;
                }
            }
        }

        /// <summary>Closes the window once it is <see cref="RecheckPace.Window"/> long: its figures go to the pace, and its time into the totals.</summary>
        public void Tick() => Close(flush: false);

        // The window's figures. A part-window (the job's last) only goes into the totals: too short to judge the pace by.
        private void Close(bool flush)
        {
            long now = _owner._time.GetTimestamp();
            TimeSpan ran = _owner._time.GetElapsedTime(_windowFrom, now);
            if (ran < RecheckPace.Window && !flush)
            {
                return;
            }

            (long frames, TimeSpan waited) = _owner._liveWait();
            long skips = _owner._liveSkips();
            long newFrames = frames - _lastFrames;
            TimeSpan meanWait = newFrames > 0 ? (waited - _lastWaited) / newFrames : TimeSpan.Zero;

            // A camera that went takes its skips out of the total: nothing was skipped then.
            long newSkips = Math.Max(0, skips - _lastSkips);
            (_lastFrames, _lastWaited, _lastSkips, _windowFrom) = (frames, waited, skips, now);
            long granted;
            lock (_gate)
            {
                granted = _granted - _grantedBefore;
                _grantedBefore = _granted;
                // The last part-window is too short to judge the pace by its wait, but a skip it caused still counts.
                if (!flush || newSkips > 0)
                {
                    _pace.Observe(flush || meanWait < TimeSpan.Zero ? TimeSpan.Zero : meanWait, newSkips);
                }
            }

            _owner.Add(ran, granted, newSkips);
        }

        /// <summary>Waits for the job's next frame's turn: at most one every 1/rate seconds, none while paused, at once while unpaced.</summary>
        public async Task TurnAsync(CancellationToken cancellation)
        {
            long asked = _owner._time.GetTimestamp();
            Interlocked.Exchange(ref _askedAt, asked);
            try
            {
                await WaitTurnAsync(cancellation).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _askedAt, NotAsking);
                Interlocked.Add(ref _pacedTicks, _owner._time.GetElapsedTime(asked).Ticks);
            }
        }

        private async Task WaitTurnAsync(CancellationToken cancellation)
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                long now = _owner._time.GetTimestamp();
                TimeSpan wait;
                lock (_gate)
                {
                    double rate = _pace.Rate;
                    if (_pace.Unpaced)
                    {
                        _owner.Entered(now);
                        _granted++;
                        return;
                    }

                    if (rate <= 0)
                    {
                        wait = LookEvery;
                    }
                    else
                    {
                        TimeSpan since = _owner.LastEntry is { } last ? _owner._time.GetElapsedTime(last, now) : TimeSpan.MaxValue;
                        TimeSpan every = TimeSpan.FromSeconds(1 / rate);
                        if (since >= every)
                        {
                            _owner.Entered(now);
                            _granted++;
                            return;
                        }

                        wait = every - since < LookEvery ? every - since : LookEvery;
                    }
                }

                await Task.Delay(wait, _owner._time, cancellation).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close(flush: true);
            _owner.Ended();
        }
    }
}
