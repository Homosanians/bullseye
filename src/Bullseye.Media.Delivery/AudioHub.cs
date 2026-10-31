using System.Collections.Concurrent;
using System.Threading.Channels;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Delivery;

/// <summary>
/// One listener's place in a stream's audio (D10): the frames of the hub's last 10 s at or after <see cref="From"/>
/// (<see cref="Backlog"/>), then every later frame exactly once (<see cref="Frames"/>), until the subscription ends,
/// after which <see cref="End"/> says why. The listener calls <see cref="Taken"/> for each frame it has dealt with; a
/// listener whose frames not taken reach <see cref="AudioHub.MaxBehind"/> is cut alone, as <see cref="LiveEnd.TooSlow"/>.
/// <para>
/// One reader, as <see cref="LiveSubscription"/>: <see cref="Frames"/>, <see cref="Taken"/> and <see cref="ReleaseBacklog"/>
/// belong to the listener's session. <see cref="End"/> and <see cref="Dispose"/> are safe from any thread.
/// </para>
/// </summary>
public sealed class AudioSubscription : IDisposable
{
    private readonly AudioHub _hub;
    private readonly Channel<AudioUnit> _channel = Channel.CreateUnbounded<AudioUnit>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false });

    private IReadOnlyList<AudioUnit> _backlog;
    private long _waitingTicks;
    private int _end;

    internal AudioSubscription(AudioHub hub, AudioFormat format, MediaTime from, IReadOnlyList<AudioUnit> backlog)
    {
        _hub = hub;
        Format = format;
        From = from;
        _backlog = backlog;
    }

    /// <summary>The format of the ingest session every frame of this subscription is in.</summary>
    public AudioFormat Format { get; }

    /// <summary>Where the listener's timeline starts: the start of its video backlog. No frame before it is given.</summary>
    public MediaTime From { get; }

    /// <summary>The hub's frames at or after <see cref="From"/> at the moment of subscribing. Empty after <see cref="ReleaseBacklog"/>.</summary>
    public IReadOnlyList<AudioUnit> Backlog => Volatile.Read(ref _backlog);

    public ChannelReader<AudioUnit> Frames => _channel.Reader;

    public LiveEnd End => (LiveEnd)Volatile.Read(ref _end);

    /// <summary>Whether <see cref="Dispose"/> was called. The hub's, under its lock.</summary>
    internal bool Disposed { get; set; }

    /// <summary>The frame was dealt with: it no longer counts as behind.</summary>
    public void Taken(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        long length = (long)unit.Samples * MediaTime.ClockRate / Format.SampleRate;
        while (true)
        {
            long waiting = Interlocked.Read(ref _waitingTicks);
            long left = Math.Max(0, waiting - length);
            if (Interlocked.CompareExchange(ref _waitingTicks, left, waiting) == waiting)
            {
                return;
            }
        }
    }

    public void ReleaseBacklog() => Volatile.Write(ref _backlog, []);

    public void Dispose() => _hub.Remove(this);

    /// <summary>
    /// Called by the hub under its lock. False when the listener is to leave the hub's list: it had ended already, or it
    /// was cut now for falling behind, which <paramref name="cut"/> says.
    /// </summary>
    internal bool Offer(AudioUnit unit, long length, long maxBehind, out bool cut)
    {
        cut = false;
        if (End != LiveEnd.None)
        {
            return false;
        }

        if (unit.Time < From)
        {
            // Before the listener's start: not its frame.
            return true;
        }

        if (Interlocked.Read(ref _waitingTicks) + length > maxBehind)
        {
            Finish(LiveEnd.TooSlow);
            cut = true;
            return false;
        }

        Interlocked.Add(ref _waitingTicks, length);
        _channel.Writer.TryWrite(unit);
        return true;
    }

    /// <summary>Only the first reason is kept.</summary>
    internal void Finish(LiveEnd end)
    {
        if (Interlocked.CompareExchange(ref _end, (int)end, (int)LiveEnd.None) == (int)LiveEnd.None)
        {
            _channel.Writer.TryComplete();
        }
    }
}

/// <summary>
/// The audio of one stream (D10): the last <see cref="Backlog"/> of frames, at most <c>maxBytes</c> of them and inside
/// the live memory budget, and the fan-out to its listeners, built as <see cref="LiveHub"/> is.
/// <para>
/// Recording comes first, and audio never delays or ends it. <see cref="BeginSession"/>, <see cref="Publish"/> and
/// <see cref="EndSession"/> are called from the stream's receive thread only, one at a time. None of them waits, for a
/// listener or for the hub's lock, and none throws for what a frame holds: what the receive thread brings goes into a
/// queue, and whoever holds the lock, or the receive thread when the lock is free, applies it in order (see
/// <see cref="LiveHub"/> for the invariants, which are the same). When the queue is full (a holder stuck for long), the
/// frame is dropped and every listener is ended as <see cref="LiveEnd.Restarted"/>.
/// </para>
/// <para>
/// Memory: the frames kept are charged to the <see cref="LiveMemoryBudget"/> every live viewer shares. Audio gives way: a
/// frame that does not fit makes the hub keep less, never ends a video viewer, and a video frame that does not fit has the
/// hub give back all it keeps before any viewer is ended (<see cref="GiveBack"/>). A listener's frames not taken are frames
/// the hub keeps too, as long as it is less than <see cref="MaxBehind"/> behind and the hub keeps 10 s.
/// </para>
/// </summary>
public sealed class AudioHub
{
    /// <summary>How far back the hub keeps a stream's audio.</summary>
    public static readonly TimeSpan Backlog = TimeSpan.FromSeconds(10);

    /// <summary>A listener whose frames not taken last this long is cut alone (D10, LiveHub's slow-viewer rule).</summary>
    public static readonly TimeSpan MaxBehind = TimeSpan.FromSeconds(2);

    /// <summary>The byte cap of a hub's frames unless told otherwise (D10).</summary>
    public const long DefaultMaxBytes = 256 * 1024;

    /// <summary>How many frames may wait for the hub's lock before the listeners are broken off instead.</summary>
    public const int MaxPendingFrames = 256;

    private static readonly long BacklogTicks = (long)(Backlog.TotalSeconds * MediaTime.ClockRate);
    private static readonly long MaxBehindTicks = (long)(MaxBehind.TotalSeconds * MediaTime.ClockRate);

    private readonly Lock _gate = new();
    private readonly LiveMemoryBudget? _budget;
    private readonly long _maxBytes;
    private readonly int _maxListeners;
    private readonly List<AudioSubscription> _listeners = [];
    private readonly Queue<AudioUnit> _kept = new();
    private long _keptBytes;
    private AudioFormat? _format;
    private int _open;
    private bool _closed;

    private readonly ConcurrentQueue<Pending> _pending = new();
    private int _pendingFrames;

    // The receive thread's own.
    private AudioFormat? _receivedFormat;
    private bool _dropping;

    private long _slowListenersEnded;
    private long _listenersRefused;
    private long _overflows;
    private long _faults;
    private long _notKept;
    private long _gaveWay;

    /// <param name="budget">The memory the live viewers of the process share; null for none beyond <paramref name="maxBytes"/>.</param>
    /// <param name="maxBytes">The most bytes of frames the hub keeps.</param>
    /// <param name="maxListeners">How many listeners may exist at once, counting those ended and not yet disposed.</param>
    public AudioHub(LiveMemoryBudget? budget, long maxBytes = DefaultMaxBytes, int maxListeners = LiveHub.DefaultMaxViewers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxListeners);
        _budget = budget;
        _maxBytes = maxBytes;
        _maxListeners = maxListeners;
        budget?.Register(this);
    }

    /// <summary>How many times the hub gave back the audio it kept so that a video frame fitted the budget.</summary>
    public long GaveWay => Interlocked.Read(ref _gaveWay);

    /// <summary>
    /// The budget has no room for a video frame: what the hub keeps is let go of (video always wins; the listeners that
    /// run keep what they were given). Called from whichever thread charges video; never waits, so a hub whose lock is
    /// held gives nothing this time. Returns the bytes given back.
    /// </summary>
    internal long GiveBack()
    {
        if (!_gate.TryEnter())
        {
            return 0;
        }

        long given;
        try
        {
            given = _keptBytes;
            Forget();
        }
        finally
        {
            _gate.Exit();
        }

        if (given > 0)
        {
            Interlocked.Increment(ref _gaveWay);
        }

        // What the receive thread brought meanwhile is not applied here, where it would take back the room just given: the
        // next frame, or the next thread that takes the lock, applies it.
        return given;
    }

    /// <summary>The audio format of the ingest session that runs; null when it has no audio, or none runs.</summary>
    public AudioFormat? Format => Volatile.Read(ref _receivedFormat);

    /// <summary>The listeners being given frames.</summary>
    public int Listeners
    {
        get
        {
            Enter();
            try
            {
                return _listeners.Count;
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>The bytes of frames the hub keeps now.</summary>
    public long KeptBytes
    {
        get
        {
            Enter();
            try
            {
                return _keptBytes;
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>How many listeners were cut for falling <see cref="MaxBehind"/> behind.</summary>
    public long SlowListenersEnded => Interlocked.Read(ref _slowListenersEnded);

    /// <summary>How many listeners were turned away because every place was taken.</summary>
    public long ListenersRefused => Interlocked.Read(ref _listenersRefused);

    /// <summary>How many times frames were dropped because the queue in front of the lock was full.</summary>
    public long PendingOverflows => Interlocked.Read(ref _overflows);

    /// <summary>How many frames failed in the hub in a way nobody foresaw. The stream went on.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>How many frames were not kept because the live memory budget had no room; they still reached the listeners.</summary>
    public long FramesNotKept => Interlocked.Read(ref _notKept);

    /// <summary>
    /// A new ingest session with audio: every listener is ended as <see cref="LiveEnd.Restarted"/> and the kept frames
    /// are let go of. Called from the receive thread; does not wait.
    /// </summary>
    public void BeginSession(AudioFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        Volatile.Write(ref _receivedFormat, format);
        _dropping = false;
        Post(new Pending(Step.Begin, null, format));
    }

    /// <summary>
    /// The ingest session ended, or one without audio began: every listener is ended as <see cref="LiveEnd.Restarted"/>,
    /// and there is no audio until a session with audio begins. Called from the receive thread; does not wait.
    /// </summary>
    public void EndSession()
    {
        Volatile.Write(ref _receivedFormat, null);
        Post(new Pending(Step.End, null, null));
    }

    /// <summary>Takes one frame of the current session. Ignored without a session with audio, and after <see cref="Close"/>. Does not wait or throw.</summary>
    public void Publish(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (_receivedFormat is null || unit.Samples <= 0)
        {
            return;
        }

        if (Volatile.Read(ref _pendingFrames) >= MaxPendingFrames)
        {
            if (!_dropping)
            {
                _dropping = true;
                Post(new Pending(Step.Overflow, null, null));
            }
            else
            {
                DrainIfFree();
            }

            return;
        }

        _dropping = false;
        Interlocked.Increment(ref _pendingFrames);
        Post(new Pending(Step.Frame, unit, null));
    }

    /// <summary>
    /// A listener that starts at the first frame at or after <paramref name="from"/>, the start of its video backlog.
    /// Null when the stream has no audio now, every place is taken, or the hub is closed.
    /// </summary>
    public AudioSubscription? Subscribe(DateTimeOffset from)
    {
        MediaTime start = MediaTime.FromUtc(from);
        Enter();
        try
        {
            if (_closed || _format is not { } format)
            {
                return null;
            }

            if (_open >= _maxListeners)
            {
                _listenersRefused++;
                return null;
            }

            AudioUnit[] backlog = [.. _kept.Where(unit => unit.Time >= start)];
            var subscription = new AudioSubscription(this, format, start, backlog);
            _listeners.Add(subscription);
            _open++;
            return subscription;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>The stream is gone for good: every listener is ended as <see cref="LiveEnd.Closed"/> and the frames let go of.</summary>
    public void Close()
    {
        Enter();
        try
        {
            _closed = true;
            EndAll(LiveEnd.Closed);
            Forget();
            _budget?.Unregister(this);
        }
        finally
        {
            Exit();
        }
    }

    internal void Remove(AudioSubscription subscription)
    {
        Enter();
        try
        {
            if (subscription.Disposed)
            {
                return;
            }

            subscription.Disposed = true;
            _open--;
            _listeners.Remove(subscription);
            subscription.Finish(LiveEnd.Closed);
        }
        finally
        {
            Exit();
        }
    }

    private void Enter()
    {
        _gate.Enter();
        Drain();
    }

    private void Exit()
    {
        try
        {
            Drain();
        }
        finally
        {
            _gate.Exit();
        }

        DrainIfFree();
    }

    private void Post(Pending pending)
    {
        _pending.Enqueue(pending);
        DrainIfFree();
    }

    private void DrainIfFree()
    {
        while (!_pending.IsEmpty && _gate.TryEnter())
        {
            try
            {
                Drain();
            }
            finally
            {
                _gate.Exit();
            }
        }
    }

    private void Drain()
    {
        while (_pending.TryDequeue(out Pending pending))
        {
            try
            {
                Apply(pending);
            }
#pragma warning disable CA1031 // The thread that drains is the receive thread or a listener's; neither is to fail for a frame the hub could not fan out.
            catch (Exception)
#pragma warning restore CA1031
            {
                Interlocked.Increment(ref _faults);
            }
        }
    }

    private void Apply(Pending pending)
    {
        switch (pending.Step)
        {
            case Step.Begin:
                EndAll(LiveEnd.Restarted);
                Forget();
                _format = _closed ? null : pending.Format;
                break;
            case Step.End:
                EndAll(LiveEnd.Restarted);
                Forget();
                _format = null;
                break;
            case Step.Overflow:
                _overflows++;
                EndAll(LiveEnd.Restarted);
                Forget();
                break;
            default:
                Interlocked.Decrement(ref _pendingFrames);
                Fan(pending.Unit!);
                break;
        }
    }

    private void Fan(AudioUnit unit)
    {
        if (_closed || _format is not { } format)
        {
            return;
        }

        Keep(unit);
        long length = (long)unit.Samples * MediaTime.ClockRate / format.SampleRate;
        for (int i = _listeners.Count - 1; i >= 0; i--)
        {
            if (!_listeners[i].Offer(unit, length, MaxBehindTicks, out bool cut))
            {
                _listeners.RemoveAt(i);
                if (cut)
                {
                    _slowListenersEnded++;
                }
            }
        }
    }

    /// <summary>Adds the frame to those kept and lets go of the oldest beyond 10 s, beyond the cap, or that the budget has no room for.</summary>
    private void Keep(AudioUnit unit)
    {
        long length = unit.Data.Length;
        if (length > _maxBytes)
        {
            _notKept++;
            return;
        }

        while (_kept.Count > 0 && (unit.Time.Ticks - _kept.Peek().Time.Ticks > BacklogTicks || _keptBytes + length > _maxBytes))
        {
            DropOldest();
        }

        while (_budget is { } budget && !budget.TryReserve(length))
        {
            if (_kept.Count == 0)
            {
                _notKept++;
                return;
            }

            DropOldest();
        }

        _kept.Enqueue(unit);
        _keptBytes += length;
    }

    private void DropOldest()
    {
        long length = _kept.Dequeue().Data.Length;
        _keptBytes -= length;
        _budget?.Release(length);
    }

    private void Forget()
    {
        _budget?.Release(_keptBytes);
        _kept.Clear();
        _keptBytes = 0;
    }

    private void EndAll(LiveEnd end)
    {
        foreach (AudioSubscription listener in _listeners)
        {
            listener.Finish(end);
        }

        _listeners.Clear();
    }

    private enum Step
    {
        Frame,
        Begin,
        End,
        Overflow,
    }

    private readonly record struct Pending(Step Step, AudioUnit? Unit, AudioFormat? Format);
}
