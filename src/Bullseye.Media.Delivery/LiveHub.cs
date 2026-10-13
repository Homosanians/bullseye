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
    // inside the hub's lock. A waiting session is woken on the thread pool instead.
    private readonly Channel<AccessUnit> _channel = Channel.CreateUnbounded<AccessUnit>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true, AllowSynchronousContinuations = false });

    private IReadOnlyList<AccessUnit> _backlog;
    private long _waitingBytes;
    private int _end;

    internal LiveSubscription(LiveHub hub, CodecConfiguration configuration, IReadOnlyList<AccessUnit> backlog)
    {
        _hub = hub;
        Configuration = configuration;
        _backlog = backlog;
    }

    public VideoCodec Codec => Configuration.Codec;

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
        Interlocked.Add(ref _waitingBytes, -unit.Data.Length);
    }

    /// <summary>
    /// Lets go of the backlog once it has been sent, so that a viewer does not keep a whole group
    /// of pictures from being collected for as long as it watches.
    /// </summary>
    public void ReleaseBacklog() => Volatile.Write(ref _backlog, []);

    public void Dispose() => _hub.Remove(this);

    /// <summary>Called by the hub under its lock. False when the viewer is over its cap and was ended.</summary>
    internal bool Offer(AccessUnit unit, long maxBytes)
    {
        if (Interlocked.Add(ref _waitingBytes, unit.Data.Length) > maxBytes)
        {
            Finish(LiveEnd.TooSlow);
            return false;
        }

        _channel.Writer.TryWrite(unit);
        return true;
    }

    /// <summary>Called by the hub under its lock. Only the first reason is kept.</summary>
    internal void Finish(LiveEnd end)
    {
        if (Interlocked.CompareExchange(ref _end, (int)end, (int)LiveEnd.None) == (int)LiveEnd.None)
        {
            _channel.Writer.TryComplete();
        }
    }
}

/// <summary>
/// Fans the frames of one stream out to its live viewers, and owns the stream's GOP cache, so a
/// viewer that joins gets the cached group and then every later frame with none lost and none
/// twice: caching and fanning out happen under one lock, and so does subscribing.
/// <para>
/// Recording comes first. <see cref="BeginSession"/> and <see cref="Publish"/> are called from the
/// stream's receive thread, one at a time, and never wait for a viewer, never run a viewer's code
/// and never throw for what a frame holds: each viewer has a queue with a cap in bytes, and a
/// viewer over its cap is ended. A frame costs the receive thread the lock, an append to the
/// cache and, per viewer, a counter and a queue append of a reference; nothing is copied. A
/// keyframe costs a look at the parameter sets in front of its first slice besides, before the lock is taken.
/// </para>
/// <para>
/// The lock is also taken by a viewer that joins (for a copy of the references of the cached
/// group), by one that leaves (for a search among at most <c>maxViewers</c>) and by the
/// counters; none of them does anything else under it. Viewers give way: one that is about to
/// take the lock waits while the receive thread wants it, so the receive thread waits only for
/// those that were at the lock already, which is microseconds.
/// </para>
/// <para>
/// Memory: a hub holds the cache (<c>gopCacheBytes</c>) and, for all its viewers together, the
/// frames between the oldest one a viewer has not yet taken and the newest: viewers share the
/// frames, so that is at most the cached group plus <c>maxViewerBytes</c>, however many watch.
/// A subscription that was ended but not yet disposed may hold as much again by itself; there are
/// never more than <c>maxViewers</c> subscriptions that are not disposed, which makes
/// <c>maxViewers × (gopCacheBytes + maxViewerBytes)</c> the most a hub's viewers can ever hold.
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

    // Not zero while the receive thread wants the lock or holds it. See GiveWayToTheReceiveThread.
    private int _receiving;
    private int _open;
    private bool _closed;
    private long _slowViewersEnded;
    private long _viewersRefused;
    private long _breaks;
    private long _faults;

    /// <param name="gopCacheBytes">The cap of the GOP cache, which is also the most a viewer's backlog can hold.</param>
    /// <param name="maxViewerBytes">How many bytes of frames may wait for one viewer before it is ended as too slow.</param>
    /// <param name="maxViewers">How many subscriptions may exist at once, counting those that were ended and not yet disposed.</param>
    public LiveHub(long gopCacheBytes, long maxViewerBytes = DefaultMaxViewerBytes, int maxViewers = DefaultMaxViewers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gopCacheBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxViewerBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxViewers);
        _gopCacheBytes = gopCacheBytes;
        _maxViewerBytes = maxViewerBytes;
        _maxViewers = maxViewers;
        _cache = new GopCache(gopCacheBytes);
    }

    /// <summary>The cache of the current stretch of frames that join up. A new session, or a break, starts a new, empty one.</summary>
    public GopCache Cache
    {
        get
        {
            lock (_gate)
            {
                return _cache;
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

    /// <summary>The viewers that are being given frames.</summary>
    public int Viewers
    {
        get
        {
            lock (_gate)
            {
                return _viewers.Count;
            }
        }
    }

    /// <summary>How many viewers were ended because they did not take their frames fast enough.</summary>
    public long SlowViewersEnded => Interlocked.Read(ref _slowViewersEnded);

    /// <summary>How many viewers were turned away because every place was taken.</summary>
    public long ViewersRefused => Interlocked.Read(ref _viewersRefused);

    /// <summary>
    /// How many times, inside a session, the frames stopped joining up: a time that did not follow
    /// the one before, or a keyframe with other parameter sets. Each ended every viewer.
    /// </summary>
    public long Breaks => Interlocked.Read(ref _breaks);

    /// <summary>
    /// How many frames failed in the hub in a way nobody foresaw: a keyframe whose sets could not
    /// be read for another reason than their content (it is then treated as unreadable), or a
    /// frame that was not fanned out at all. The stream went on.
    /// </summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>
    /// A new ingest session: every viewer is ended as <see cref="LiveEnd.Restarted"/>, the cache
    /// starts empty and so does the configuration, which the session's first keyframe brings.
    /// </summary>
    public void BeginSession(VideoCodec codec)
    {
        Volatile.Write(ref _receiving, 1);
        try
        {
            lock (_gate)
            {
                Volatile.Write(ref _codec, (int)codec);
                StartOver();
                _configuration = null;
                _last = null;
            }
        }
        finally
        {
            Volatile.Write(ref _receiving, 0);
        }
    }

    /// <summary>
    /// The ingest session ended and the next has not begun: the camera is away. Every viewer is
    /// ended as <see cref="LiveEnd.Restarted"/> and there is nothing to subscribe to until a new
    /// session brings a keyframe. Without this call the viewers of a camera that went away would
    /// wait on a picture that no longer moves, and a new one would be given the last cached
    /// group as if it were live. Called from the receive thread, like <see cref="BeginSession"/>.
    /// </summary>
    public void EndSession()
    {
        Volatile.Write(ref _receiving, 1);
        try
        {
            lock (_gate)
            {
                StartOver();
                _configuration = null;
                _last = null;
            }
        }
        finally
        {
            Volatile.Write(ref _receiving, 0);
        }
    }

    /// <summary>
    /// Takes one frame of the current session: into the cache and to every viewer. Frames before
    /// the first session and after <see cref="Close"/> are ignored.
    /// </summary>
    public void Publish(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        try
        {
            Fan(unit);
        }
#pragma warning disable CA1031 // The caller is the receive thread, where an exception ends the stream and its recording. Live view never costs a recording.
        catch (Exception)
#pragma warning restore CA1031
        {
            Interlocked.Increment(ref _faults);
        }
    }

    /// <summary>
    /// Null when there is nothing to start from, or no room: no session yet, no keyframe cached
    /// whose parameter sets are known, every place taken, or the hub is closed. All of them pass,
    /// so the viewer tries again shortly.
    /// </summary>
    public LiveSubscription? Subscribe()
    {
        GiveWayToTheReceiveThread();
        lock (_gate)
        {
            if (_closed || _configuration is not { } configuration)
            {
                return null;
            }

            if (_open >= _maxViewers)
            {
                _viewersRefused++;
                return null;
            }

            IReadOnlyList<AccessUnit> backlog = _cache.SnapshotFromLastKeyframe();
            if (backlog.Count == 0)
            {
                return null;
            }

            var subscription = new LiveSubscription(this, configuration, backlog);
            _viewers.Add(subscription);
            _open++;
            return subscription;
        }
    }

    /// <summary>The stream is gone for good. Every viewer is ended as <see cref="LiveEnd.Closed"/>.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            EndAll(LiveEnd.Closed);
        }
    }

    /// <summary>
    /// A subscription was disposed: its place is free. One that left by itself is finished as
    /// <see cref="LiveEnd.Closed"/>; one the hub already ended keeps the reason the hub gave.
    /// </summary>
    internal void Remove(LiveSubscription subscription)
    {
        GiveWayToTheReceiveThread();
        lock (_gate)
        {
            if (subscription.Disposed)
            {
                return;
            }

            subscription.Disposed = true;
            _open--;
            _viewers.Remove(subscription);
            subscription.Finish(LiveEnd.Closed);
        }
    }

    private void Fan(AccessUnit unit)
    {
        int codec = Volatile.Read(ref _codec);
        if (codec == NoCodec)
        {
            return;
        }

        // Read before the lock is taken: a viewer that joins or leaves meanwhile is not held up by it.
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
#pragma warning disable CA1031 // As in Publish: whatever a keyframe holds, the receive thread goes on.
            catch (Exception)
#pragma warning restore CA1031
            {
                unreadable = true;
                Interlocked.Increment(ref _faults);
            }
        }

        Volatile.Write(ref _receiving, 1);
        try
        {
            lock (_gate)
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
                    if (!_viewers[i].Offer(unit, _maxViewerBytes))
                    {
                        _viewers.RemoveAt(i);
                        _slowViewersEnded++;
                    }
                }
            }
        }
        finally
        {
            Volatile.Write(ref _receiving, 0);
        }
    }

    /// <summary>
    /// Viewers wait here while the receive thread wants the lock, so that it only ever waits for
    /// those of them that were at the lock already, however many keep joining and leaving. A lock
    /// by itself is not fair: threads that take it over and over can keep another one out for long
    /// (measured: half a second, with four threads doing nothing else).
    /// </summary>
    private void GiveWayToTheReceiveThread()
    {
        var wait = default(SpinWait);
        while (Volatile.Read(ref _receiving) != 0)
        {
            wait.SpinOnce();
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
}
