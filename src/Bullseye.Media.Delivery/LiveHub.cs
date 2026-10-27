using System.Collections.Concurrent;
using System.Threading.Channels;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Delivery;

/// <summary>Why a live subscription ended.</summary>
public enum LiveEnd
{
    /// <summary>It has not ended.</summary>
    None,

    /// <summary>
    /// The frames before and after do not join up: a new ingest session began, a frame's time did
    /// not follow the one before, or a keyframe came with other parameter sets. The viewer connects again.
    /// </summary>
    Restarted,

    /// <summary>The viewer did not take its frames fast enough. It connects again and starts at the live edge.</summary>
    TooSlow,

    /// <summary>The viewer left, or the stream is gone: its camera was removed or the process stops.</summary>
    Closed,
}

/// <summary>Who a live subscription is for.</summary>
public enum LiveSubscriptionKind
{
    /// <summary>A person watching: one of the hub's places for viewers (<c>maxViewers</c>).</summary>
    Viewer,

    /// <summary>
    /// The analysis feed to the AI host (Phase 1d, D3): outside the viewers' places, under the same cap per subscriber and
    /// inside the same shared memory budget, where it is cut before any viewer when the budget runs short.
    /// </summary>
    Feed,
}

/// <summary>
/// One viewer's place in a stream: the frames from the last keyframe up to the moment of
/// subscribing (<see cref="Backlog"/>), then every later frame exactly once (<see cref="Frames"/>),
/// until the subscription ends, after which <see cref="End"/> says why. The viewer calls
/// <see cref="Taken"/> for each frame it has dealt with; frames not taken count against its cap.
/// <para>
/// One reader: <see cref="Frames"/>, <see cref="Taken"/> and <see cref="ReleaseBacklog"/> belong to
/// the viewer's session. <see cref="End"/> and <see cref="Dispose"/> are safe from any thread.
/// Dispose it when the viewer is done: until then it holds a place in the hub and the frames it
/// has not read, also when the hub has ended it.
/// </para>
/// </summary>
public sealed class LiveSubscription : IDisposable
{
    private readonly LiveHub _hub;

    // Continuations must not run where the frame is written: that is the stream's receive thread,
    // inside the hub's lock. A waiting session is woken on the thread pool instead. A feed's channel has a second reader:
    // the hub empties it when it cuts the feed (Finish), while the feed's writer may be reading it.
    private readonly Channel<AccessUnit> _channel;

    private IReadOnlyList<AccessUnit> _backlog;
    private long _waitingBytes;
    private int _end;
    private long _cameraOffsetTicks;

    private readonly LiveMemoryBudget? _budget;

    internal LiveSubscription(LiveHub hub, CodecConfiguration configuration, IReadOnlyList<AccessUnit> backlog, TimeSpan? cameraOffset, LiveMemoryBudget? budget = null, LiveSubscriptionKind kind = LiveSubscriptionKind.Viewer)
    {
        _hub = hub;
        Kind = kind;
        _channel = Channel.CreateUnbounded<AccessUnit>(
            new UnboundedChannelOptions { SingleReader = kind != LiveSubscriptionKind.Feed, SingleWriter = true, AllowSynchronousContinuations = false });
        Configuration = configuration;
        _backlog = backlog;
        _budget = budget;
        _cameraOffsetTicks = cameraOffset?.Ticks ?? UnknownOffset;
    }

    /// <summary>What stands for "not known" in <see cref="_cameraOffsetTicks"/>.</summary>
    internal const long UnknownOffset = long.MinValue;

    /// <summary>
    /// How far the camera's own clock is ahead of the stream's timeline (behind when negative):
    /// a frame at time t was taken at t plus this on the camera's clock. Known from the camera's
    /// sender reports, null until the first of this session. Two streams of one camera are
    /// anchored to the timeline apart; their offsets are what lines them up. It moves a little
    /// while the timeline slews; read it again for the latest. Safe from any thread.
    /// </summary>
    public TimeSpan? CameraOffset
    {
        get
        {
            long ticks = Interlocked.Read(ref _cameraOffsetTicks);
            return ticks == UnknownOffset ? null : TimeSpan.FromTicks(ticks);
        }

        internal set => Interlocked.Exchange(ref _cameraOffsetTicks, value?.Ticks ?? UnknownOffset);
    }

    public VideoCodec Codec => Configuration.Codec;

    /// <summary>A viewer's or the analysis feed's.</summary>
    public LiveSubscriptionKind Kind { get; }

    /// <summary>
    /// The parameter sets every frame of this subscription decodes with: the configuration of the
    /// ingest session as it stood at the backlog's keyframe, also when that keyframe carries no sets itself.
    /// </summary>
    public CodecConfiguration Configuration { get; }

    /// <summary>
    /// The frames from the newest keyframe to the moment of subscribing; the first is a keyframe.
    /// Empty after <see cref="ReleaseBacklog"/>.
    /// </summary>
    public IReadOnlyList<AccessUnit> Backlog => Volatile.Read(ref _backlog);

    public ChannelReader<AccessUnit> Frames => _channel.Reader;

    public LiveEnd End => (LiveEnd)Volatile.Read(ref _end);

    /// <summary>Whether <see cref="Dispose"/> was called. The hub's, under its lock.</summary>
    internal bool Disposed { get; set; }

    public void Taken(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        long length = unit.Data.Length;

        // Never below zero: once disposed, what was waiting has been given back to the budget whole.
        while (true)
        {
            long waiting = Interlocked.Read(ref _waitingBytes);
            if (waiting < length)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _waitingBytes, waiting - length, waiting) == waiting)
            {
                _budget?.Release(length);
                return;
            }
        }
    }

    /// <summary>
    /// Lets go of the backlog once it has been sent, so that a viewer does not keep a whole group
    /// of pictures from being collected for as long as it watches.
    /// </summary>
    public void ReleaseBacklog() => Volatile.Write(ref _backlog, []);

    public void Dispose() => _hub.Remove(this);

    /// <summary>
    /// Called by the hub under its lock. False when the viewer is over its cap, or the frame does not fit in the
    /// budget all viewers share, and was ended: <paramref name="overBudget"/> says which.
    /// </summary>
    internal bool Offer(AccessUnit unit, long maxBytes, out bool overBudget)
    {
        long length = unit.Data.Length;
        overBudget = false;
        if (End != LiveEnd.None)
        {
            // Ended from outside this hub: the shared budget gave its place to a viewer that held less.
            overBudget = EndedForMemory;
            return false;
        }

        // Only the hub adds to what waits, so this read stays true until the add below. Charged first and counted second:
        // what is given back at any moment (taken, disposed, or ended for another viewer) was always charged.
        if (WaitingBytes + length > maxBytes)
        {
            Finish(LiveEnd.TooSlow);
            return false;
        }

        if (_budget is { } budget && !budget.TryCharge(this, length))
        {
            overBudget = true;
            Finish(LiveEnd.TooSlow);
            return false;
        }

        Interlocked.Add(ref _waitingBytes, length);
        _channel.Writer.TryWrite(unit);
        return true;
    }

    /// <summary>The bytes offered to this viewer and not taken yet, as charged to the budget.</summary>
    internal long WaitingBytes => Interlocked.Read(ref _waitingBytes);

    /// <summary>Whether the shared budget ended this viewer to make room for another.</summary>
    internal bool EndedForMemory => Volatile.Read(ref _endedForMemory) == 1;

    /// <summary>The shared budget is spent and this viewer holds the most: it is ended as too slow. Safe from any thread.</summary>
    internal void EndForMemory()
    {
        Volatile.Write(ref _endedForMemory, 1);
        Finish(LiveEnd.TooSlow);
        if (Kind == LiveSubscriptionKind.Feed)
        {
            // Finish emptied its channel and gave that back; what its writer holds is given back when it is let go of.
            return;
        }

        // What it held is given back now, so the frame that needed the room fits; its session sends none of it.
        long waiting = Interlocked.Exchange(ref _waitingBytes, 0);
        if (waiting > 0)
        {
            _budget?.Release(waiting);
        }
    }

    private int _endedForMemory;

    /// <summary>
    /// A feed that is cut sends none of what it had not read (its writer drops it), and its writer may be stuck on a stream
    /// nobody reads for as long as the call lasts. So the frames still in its channel are taken out at once and given back
    /// to the budget: they are really let go of, not only counted so. What its writer has already read stays charged until
    /// it is taken or the subscription is disposed; that is at most what one batch holds.
    /// </summary>
    private void EmptyCutFeed()
    {
        long emptied = 0;
        while (_channel.Reader.TryRead(out AccessUnit? unit))
        {
            emptied += unit.Data.Length;
        }

        // Never below zero: what is taken or disposed meanwhile was counted once, by whoever got there first.
        while (emptied > 0)
        {
            long waiting = Interlocked.Read(ref _waitingBytes);
            long give = Math.Min(waiting, emptied);
            if (give == 0)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _waitingBytes, waiting - give, waiting) == waiting)
            {
                _budget?.Release(give);
                return;
            }
        }
    }

    /// <summary>Called by the hub under its lock as the subscription is disposed: whatever it still holds goes back to the budget.</summary>
    internal void ReleaseWaiting()
    {
        _budget?.Unregister(this);
        long waiting = Interlocked.Exchange(ref _waitingBytes, 0);
        if (waiting > 0)
        {
            _budget?.Release(waiting);
        }
    }

    /// <summary>Called by the hub under its lock. Only the first reason is kept.</summary>
    internal void Finish(LiveEnd end)
    {
        if (Interlocked.CompareExchange(ref _end, (int)end, (int)LiveEnd.None) == (int)LiveEnd.None)
        {
            _channel.Writer.TryComplete();
            if (end == LiveEnd.TooSlow && Kind == LiveSubscriptionKind.Feed)
            {
                EmptyCutFeed();
            }
        }
    }
}

/// <summary>
/// Fans the frames of one stream out to its live viewers, and owns the stream's GOP cache, so a
/// viewer that joins gets the cached group and then every later frame with none lost and none
/// twice: caching and fanning out happen under one lock, and so does subscribing.
/// <para>
/// Recording comes first. A hub has one receive thread: <see cref="BeginSession"/>,
/// <see cref="Publish"/> and <see cref="EndSession"/> are called from the stream's receive thread
/// and from nowhere else, one at a time. None of them ever waits: not for a viewer, not for the
/// hub's lock, not for a thread that holds the lock and is not running. None of them runs a
/// viewer's code, and none throws for what a frame holds or for what goes wrong in the hub.
/// </para>
/// <para>
/// How: what the receive thread brings (a frame, a session's beginning or end) goes into a queue,
/// and then the receive thread tries the lock without waiting. If it gets the lock it empties the
/// queue itself, which is the usual case and costs a frame an append to the cache and, per
/// viewer, a counter and a queue append of a reference; nothing is copied. If it does not, it
/// returns, and whoever holds the lock empties the queue. The invariants:
/// <list type="bullet">
/// <item>One producer: only the receive thread adds to the queue, so what is in it is in the order
/// it happened. Only a thread that holds the lock takes from it, so it is applied in that order.</item>
/// <item>Who drains: every thread that takes the lock empties the queue when it has the lock and
/// again before it lets go of it, so everything the hub's state shows a viewer is in step with
/// the frames it is then given: none lost, none twice.</item>
/// <item>Nothing is stranded: a thread that let go of the lock looks at the queue once more and, if
/// there is something in it, tries the lock again. The receive thread adds first and tries the
/// lock second, so if its try fails, somebody held the lock after the add, and that holder's look
/// after letting go comes after the add too. Whenever the queue holds something and the lock is
/// free, some thread is on its way to look.</item>
/// <item>The queue is bounded: at most <see cref="MaxPendingFrames"/> frames and
/// <c>maxViewerBytes</c> bytes wait in it. When a frame finds it full (a holder stuck for long),
/// the frame is dropped for live view and a mark takes its place, at which every viewer is ended
/// as <see cref="LiveEnd.Restarted"/> and the cache emptied, as at any break. The recording, which
/// is given the same frame by the pipeline and not by the hub, knows nothing of it.</item>
/// </list>
/// A keyframe costs the receive thread a look at the parameter sets in front of its first slice
/// besides, before the frame goes into the queue.
/// </para>
/// <para>
/// The lock is taken by a viewer that joins (for a copy of the references of the cached group),
/// by one that leaves (for a search among at most <c>maxViewers</c>), by <see cref="Close"/> and
/// by the readers of <see cref="Viewers"/> and <see cref="Cache"/>. Each of them may find itself
/// handing frames on that came while it held the lock. How long a viewer holds the lock, or how
/// long the system keeps it from running while it does, delays live view and nothing else.
/// </para>
/// <para>
/// Memory: a hub holds the cache (<c>gopCacheBytes</c>) and, for all its viewers together, the
/// frames between the oldest one a viewer has not yet taken and the newest: viewers share the
/// frames, so that is at most the cached group plus <c>maxViewerBytes</c>, however many watch.
/// A subscription that was ended but not yet disposed may hold as much again by itself; there are
/// never more than <c>maxViewers</c> viewer subscriptions and <see cref="MaxFeeds"/> feed subscriptions that are not
/// disposed, which makes <c>(maxViewers + MaxFeeds) × (gopCacheBytes + maxViewerBytes)</c> the most a hub's subscribers
/// can ever hold. A feed subscription is a viewer in every other way: the same cap, the same budget, the same rules.
/// The queue in front of the lock holds <c>maxViewerBytes</c> at most besides. A <see cref="LiveMemoryBudget"/>
/// given to the hubs of a process bounds what the viewers of all of them wait on together; a frame that does not
/// fit ends its viewer as <see cref="LiveEnd.TooSlow"/>, as its own cap would.
/// </para>
/// </summary>
public sealed class LiveHub
{
    public const long DefaultMaxViewerBytes = 8 * 1024 * 1024;

    /// <summary>How many viewers one stream has room for unless told otherwise.</summary>
    public const int DefaultMaxViewers = 16;

    /// <summary>
    /// The longest step from one frame to the next that still joins up. It is the longest a
    /// sample may last in what a viewer is sent (<see cref="LiveFragmenter"/> gives the writer the
    /// same limit); real cameras go as slow as one frame every 16 s.
    /// </summary>
    public static readonly TimeSpan MaxFrameStep = TimeSpan.FromSeconds(30);

    /// <summary>How many frames may wait for the hub's lock before live view is broken off instead.</summary>
    public const int MaxPendingFrames = 256;

    /// <summary>
    /// How many feed subscriptions a stream has room for besides its viewers. One feed call runs at a time and a second
    /// ends the first, so one is the rule; the room for more covers a call that is ending while the next one subscribes.
    /// </summary>
    public const int MaxFeeds = 4;

    private const int NoCodec = -1;
    private static readonly long MaxStepTicks = (long)(MaxFrameStep.TotalSeconds * MediaTime.ClockRate);

    private readonly Lock _gate = new();
    private readonly long _gopCacheBytes;
    private readonly long _maxViewerBytes;
    private readonly int _maxViewers;
    private readonly List<LiveSubscription> _viewers = [];
    private GopCache _cache;
    private CodecConfiguration? _configuration;
    private MediaTime? _last;
    private int _codec = NoCodec;
    private TimeSpan? _cameraOffset;

    // What the receive thread brought and nobody has applied yet. Added to by the receive thread
    // only, taken from under the lock only.
    private readonly ConcurrentQueue<Pending> _pending = new();
    private int _pendingFrames;
    private long _pendingBytes;

    // The receive thread's own: the codec of the session it last began, and whether the frame
    // before this one was dropped because the queue was full.
    private int _receivedCodec = NoCodec;
    private bool _dropping;
    private long _pendingOverflows;
    private int _open;
    private int _openFeeds;
    private long _feedsCut;
    private long _feedsCutForMemory;
    private bool _closed;
    private long _slowViewersEnded;
    private long _viewersRefused;
    private long _breaks;
    private long _faults;
    private long _endedForMemory;
    private readonly LiveMemoryBudget? _budget;

    /// <param name="gopCacheBytes">The cap of the GOP cache, which is also the most a viewer's backlog can hold.</param>
    /// <param name="maxViewerBytes">How many bytes of frames may wait for one viewer before it is ended as too slow.</param>
    /// <param name="maxViewers">How many subscriptions may exist at once, counting those that were ended and not yet disposed.</param>
    /// <param name="budget">The memory the viewers of every hub of the process share (<see cref="LiveMemoryBudget"/>); null for none beyond each viewer's cap.</param>
    public LiveHub(long gopCacheBytes, long maxViewerBytes = DefaultMaxViewerBytes, int maxViewers = DefaultMaxViewers, LiveMemoryBudget? budget = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gopCacheBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxViewerBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxViewers);
        _gopCacheBytes = gopCacheBytes;
        _maxViewerBytes = maxViewerBytes;
        _maxViewers = maxViewers;
        _budget = budget;
        _cache = new GopCache(gopCacheBytes);
    }

    /// <summary>
    /// Runs on the thread that holds the lock, after its last look at the queue and before it lets go: the place a frame
    /// or a mark can be posted and found only by the look after letting go. Null but in a test.
    /// </summary>
    internal Action? BeforeRelease { get; set; }

    /// <summary>The cache of the current stretch of frames that join up. A new session, or a break, starts a new, empty one.</summary>
    public GopCache Cache
    {
        get
        {
            Enter();
            try
            {
                return _cache;
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>The codec of the current session; null before the first.</summary>
    public VideoCodec? Codec
    {
        get
        {
            int codec = Volatile.Read(ref _codec);
            return codec == NoCodec ? null : (VideoCodec)codec;
        }
    }

    /// <summary>The viewers that are being given frames; feed subscriptions are not counted (<see cref="Feeds"/>).</summary>
    public int Viewers
    {
        get
        {
            Enter();
            try
            {
                return _viewers.Count(viewer => viewer.Kind == LiveSubscriptionKind.Viewer);
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>The feed subscriptions that are being given frames.</summary>
    public int Feeds
    {
        get
        {
            Enter();
            try
            {
                return _viewers.Count(viewer => viewer.Kind == LiveSubscriptionKind.Feed);
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>How many feed subscriptions were cut because they did not take their frames fast enough, or did not fit the shared budget.</summary>
    public long FeedsCut => Interlocked.Read(ref _feedsCut);

    /// <summary>How many of the <see cref="FeedsCut"/> were cut because a frame did not fit in the budget all subscribers share.</summary>
    public long FeedsCutForMemory => Interlocked.Read(ref _feedsCutForMemory);

    /// <summary>The most bytes of frames waiting for one viewer to take them (the slowest viewer's send queue); 0 without viewers. Feeds are not counted.</summary>
    public long MaxViewerWaitingBytes
    {
        get
        {
            Enter();
            try
            {
                long most = 0;
                foreach (LiveSubscription viewer in _viewers)
                {
                    if (viewer.Kind == LiveSubscriptionKind.Viewer)
                    {
                        most = Math.Max(most, viewer.WaitingBytes);
                    }
                }

                return most;
            }
            finally
            {
                Exit();
            }
        }
    }

    /// <summary>How many viewers were ended because they did not take their frames fast enough.</summary>
    public long SlowViewersEnded => Interlocked.Read(ref _slowViewersEnded);

    /// <summary>How many viewers were turned away because every place was taken.</summary>
    public long ViewersRefused => Interlocked.Read(ref _viewersRefused);

    /// <summary>
    /// How many times, inside a session, the frames stopped joining up: a time that did not follow
    /// the one before, a keyframe with other parameter sets, or frames dropped because the queue
    /// in front of the lock was full. Each ended every viewer.
    /// </summary>
    public long Breaks => Interlocked.Read(ref _breaks);

    /// <summary>
    /// How many times frames were dropped for live view because <see cref="MaxPendingFrames"/> frames
    /// or <c>maxViewerBytes</c> bytes were already waiting for the hub's lock: a thread held it for
    /// long. Each is one of the <see cref="Breaks"/>.
    /// </summary>
    public long PendingOverflows => Interlocked.Read(ref _pendingOverflows);

    /// <summary>
    /// How many frames failed in the hub in a way nobody foresaw: a keyframe whose sets could not
    /// be read for another reason than their content (it is then treated as unreadable), or a
    /// frame that was not fanned out at all. The stream went on.
    /// </summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>How many of the <see cref="SlowViewersEnded"/> were ended because a frame did not fit in the budget all viewers share.</summary>
    public long ViewersEndedForMemory => Interlocked.Read(ref _endedForMemory);

    /// <summary>
    /// A new ingest session: every viewer is ended as <see cref="LiveEnd.Restarted"/>, the cache
    /// starts empty and so does the configuration, which the session's first keyframe brings.
    /// Called from the receive thread; does not wait.
    /// </summary>
    public void BeginSession(VideoCodec codec)
    {
        _receivedCodec = (int)codec;
        _dropping = false;
        Post(new Pending(Step.Begin, null, null, false, codec));
    }

    /// <summary>
    /// The ingest session ended and the next has not begun: the camera is away. Every viewer is
    /// ended as <see cref="LiveEnd.Restarted"/> and there is nothing to subscribe to until a new
    /// session brings a keyframe. Without this call the viewers of a camera that went away would
    /// wait on a picture that no longer moves, and a new one would be given the last cached
    /// group as if it were live. Called from the receive thread; does not wait.
    /// </summary>
    public void EndSession() => Post(new Pending(Step.End, null, null, false, default));

    /// <summary>
    /// The camera's clock for a moment of the current session: an RTCP sender report, with its
    /// timestamp placed on the stream's timeline. Every viewer, and each one that joins, is told
    /// how far the camera's clock is from the timeline (<see cref="LiveSubscription.CameraOffset"/>).
    /// Before the first session it is ignored; a new session forgets it. Called from the receive
    /// thread; does not wait.
    /// </summary>
    public void CameraClock(MediaTime time, DateTimeOffset cameraTime)
    {
        if (_receivedCodec == NoCodec)
        {
            return;
        }

        Post(new Pending(Step.Clock, null, null, false, default, cameraTime - time.ToUtc()));
    }

    /// <summary>
    /// Takes one frame of the current session: into the cache and to every viewer. Frames before
    /// the first session and after <see cref="Close"/> are ignored. Called from the receive
    /// thread; does not wait and does not throw.
    /// </summary>
    public void Publish(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);

        // Nothing here throws: reading a keyframe's sets and applying what is queued each catch
        // what goes wrong in them and count it in Faults. On the receive thread an exception would
        // end the stream and its recording, and live view never costs a recording.
        Receive(unit);
    }

    /// <summary>
    /// Null when there is nothing to start from, or no room: no session yet, no keyframe cached
    /// whose parameter sets are known, every place taken, or the hub is closed. All of them pass,
    /// so the viewer tries again shortly. A <see cref="LiveSubscriptionKind.Feed"/> takes none of the viewers' places: it is
    /// counted against <see cref="MaxFeeds"/> instead.
    /// </summary>
    public LiveSubscription? Subscribe(LiveSubscriptionKind kind = LiveSubscriptionKind.Viewer)
    {
        Enter();
        try
        {
            if (_closed || _configuration is not { } configuration)
            {
                return null;
            }

            bool feed = kind == LiveSubscriptionKind.Feed;
            if (feed ? _openFeeds >= MaxFeeds : _open >= _maxViewers)
            {
                if (!feed)
                {
                    _viewersRefused++;
                }

                return null;
            }

            IReadOnlyList<AccessUnit> backlog = _cache.SnapshotFromLastKeyframe();
            if (backlog.Count == 0)
            {
                return null;
            }

            var subscription = new LiveSubscription(this, configuration, backlog, _cameraOffset, _budget, kind);
            _budget?.Register(subscription);
            _viewers.Add(subscription);
            if (feed)
            {
                _openFeeds++;
            }
            else
            {
                _open++;
            }

            return subscription;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>The stream is gone for good. Every viewer is ended as <see cref="LiveEnd.Closed"/>.</summary>
    public void Close()
    {
        Enter();
        try
        {
            _closed = true;
            EndAll(LiveEnd.Closed);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// A subscription was disposed: its place is free. One that left by itself is finished as
    /// <see cref="LiveEnd.Closed"/>; one the hub already ended keeps the reason the hub gave.
    /// </summary>
    internal void Remove(LiveSubscription subscription)
    {
        Enter();
        try
        {
            if (subscription.Disposed)
            {
                return;
            }

            subscription.Disposed = true;
            subscription.ReleaseWaiting();
            if (subscription.Kind == LiveSubscriptionKind.Feed)
            {
                _openFeeds--;
            }
            else
            {
                _open--;
            }

            _viewers.Remove(subscription);
            subscription.Finish(LiveEnd.Closed);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary>
    /// Takes the hub's lock, waiting for it, and applies what the receive thread brought
    /// meanwhile. For every thread but the receive thread. Paired with <see cref="Exit"/>.
    /// </summary>
    internal void Enter()
    {
        _gate.Enter();
        Drain();
    }

    /// <summary>
    /// Applies what the receive thread brought while the lock was held, lets go of the lock, and
    /// looks once more: what came between the last look and the letting go is this thread's to
    /// hand on, unless another thread has the lock by now and with it the same duty.
    /// </summary>
    internal void Exit()
    {
        try
        {
            Drain();
            BeforeRelease?.Invoke();
        }
        finally
        {
            _gate.Exit();
        }

        DrainIfFree();
    }

    /// <summary>The receive thread's part of a frame: read a keyframe's sets, queue, and try the lock.</summary>
    private void Receive(AccessUnit unit)
    {
        int codec = _receivedCodec;
        if (codec == NoCodec)
        {
            return;
        }

        CodecConfiguration? carried = null;
        bool unreadable = false;
        if (unit.IsKeyframe)
        {
            try
            {
                carried = CodecConfiguration.FromAnnexB((VideoCodec)codec, FrontOf((VideoCodec)codec, unit.Data));
            }
            catch (ArgumentException)
            {
                // A keyframe without its parameter sets: the ones this session already showed still hold.
            }
            catch (InvalidDataException)
            {
                // Sets nothing can be made of. No viewer can start here, nor go on.
                unreadable = true;
            }
#pragma warning disable CA1031 // This is the receive thread, where an exception ends the stream and its recording: whatever a keyframe holds, it goes on.
            catch (Exception)
#pragma warning restore CA1031
            {
                unreadable = true;
                Interlocked.Increment(ref _faults);
            }
        }

        int waiting = Volatile.Read(ref _pendingFrames);
        if (waiting >= MaxPendingFrames || (waiting > 0 && Interlocked.Read(ref _pendingBytes) + unit.Data.Length > _maxViewerBytes))
        {
            // Whoever holds the lock has held it for long. The frame is not kept and not waited
            // with; the mark tells whoever drains that frames are missing from here on.
            if (!_dropping)
            {
                _dropping = true;
                Post(new Pending(Step.Overflow, null, null, false, default));
            }
            else
            {
                DrainIfFree();
            }

            return;
        }

        _dropping = false;
        Interlocked.Increment(ref _pendingFrames);
        Interlocked.Add(ref _pendingBytes, unit.Data.Length);
        Post(new Pending(Step.Frame, unit, carried, unreadable, default));
    }

    private void Post(Pending pending)
    {
        _pending.Enqueue(pending);
        DrainIfFree();
    }

    /// <summary>Empties the queue if the lock is to be had without waiting, for as long as that is so and there is something in it.</summary>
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

    /// <summary>Applies everything in the queue, in order. Under the lock. Does not throw.</summary>
    private void Drain()
    {
        while (_pending.TryDequeue(out Pending pending))
        {
            try
            {
                Apply(pending);
            }
#pragma warning disable CA1031 // The thread that drains is the receive thread or a viewer's; neither is to fail for a frame the hub could not fan out.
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
                Volatile.Write(ref _codec, (int)pending.Codec);
                StartOver();
                _configuration = null;
                _last = null;
                _cameraOffset = null;
                break;
            case Step.End:
                StartOver();
                _configuration = null;
                _last = null;
                _cameraOffset = null;
                break;
            case Step.Clock:
                _cameraOffset = pending.Offset;
                foreach (LiveSubscription viewer in _viewers)
                {
                    viewer.CameraOffset = pending.Offset;
                }

                break;
            case Step.Overflow:
                // Frames are missing from here on: what follows does not join up with what a viewer has.
                _pendingOverflows++;
                _breaks++;
                StartOver();
                _last = null;
                break;
            default:
                AccessUnit unit = pending.Unit!;
                Interlocked.Decrement(ref _pendingFrames);
                Interlocked.Add(ref _pendingBytes, -unit.Data.Length);
                Fan(unit, pending.Carried, pending.Unreadable);
                break;
        }
    }

    private void Fan(AccessUnit unit, CodecConfiguration? carried, bool unreadable)
    {
        if (_closed)
        {
            return;
        }

        bool joins = _last is not { } last || (unit.Time > last && unit.Time.Ticks - last.Ticks <= MaxStepTicks);
        _last = unit.Time;
        if (unit.IsKeyframe)
        {
            CodecConfiguration? configuration = unreadable ? null : carried ?? _configuration;
            joins &= Equals(configuration, _configuration) || _configuration is null;
            _configuration = configuration;
        }

        if (!joins)
        {
            // What a viewer holds and what comes now cannot go into one timeline with one init
            // segment. Its writer would refuse the frame; ending it here says so at once, and
            // the emptied cache keeps a new viewer from starting on the far side of the break.
            _breaks++;
            StartOver();
        }

        _cache.Append(unit);
        for (int i = _viewers.Count - 1; i >= 0; i--)
        {
            LiveSubscription subscriber = _viewers[i];
            if (!subscriber.Offer(unit, _maxViewerBytes, out bool overBudget))
            {
                _viewers.RemoveAt(i);
                if (subscriber.Kind == LiveSubscriptionKind.Feed)
                {
                    _feedsCut++;
                    if (overBudget)
                    {
                        _feedsCutForMemory++;
                    }
                }
                else
                {
                    _slowViewersEnded++;
                    if (overBudget)
                    {
                        _endedForMemory++;
                    }
                }
            }
        }
    }

    /// <summary>
    /// The front of a frame up to its first slice, which is where its parameter sets stand: a set
    /// behind a slice would belong to the next frame (ITU-T H.264 7.4.1.2.3, H.265 7.4.2.4.4),
    /// and the RTSP frame builder puts a keyframe's sets in front of it. So the cost of reading a
    /// keyframe's sets does not grow with the keyframe. A source that put them behind a slice
    /// would have its keyframes taken for keyframes without sets.
    /// </summary>
    private static ReadOnlyMemory<byte> FrontOf(VideoCodec codec, ReadOnlyMemory<byte> annexB)
    {
        ReadOnlySpan<byte> data = annexB.Span;
        ReadOnlySpan<byte> startCode = [0, 0, 1];
        int at = 0;
        while (true)
        {
            int found = data[at..].IndexOf(startCode);
            int header = at + found + startCode.Length;
            if (found < 0 || header >= data.Length)
            {
                return annexB;
            }

            // H.264: types 1 to 5 are slices. H.265: types 0 to 31 are.
            bool slice = codec == VideoCodec.H264 ? (data[header] & 0x1F) is >= 1 and <= 5 : ((data[header] >> 1) & 0x3F) <= 31;
            if (slice)
            {
                return annexB[..(at + found)];
            }

            at = header;
        }
    }

    /// <summary>Ends every viewer as restarted and starts an empty cache. Under the lock.</summary>
    private void StartOver()
    {
        EndAll(LiveEnd.Restarted);
        _cache = new GopCache(_gopCacheBytes);
    }

    private void EndAll(LiveEnd end)
    {
        foreach (LiveSubscription viewer in _viewers)
        {
            viewer.Finish(end);
        }

        _viewers.Clear();
    }

    private enum Step
    {
        Frame,
        Begin,
        End,
        Overflow,
        Clock,
    }

    /// <summary>One thing the receive thread brought: a frame with what its front said about parameter sets, or a mark.</summary>
    private readonly record struct Pending(Step Step, AccessUnit? Unit, CodecConfiguration? Carried, bool Unreadable, VideoCodec Codec, TimeSpan Offset = default);
}
