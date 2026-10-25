namespace Bullseye.Control.Host.Media;

/// <summary>
/// What one live socket to a browser has done, kept by the relay as plain counters for the stats overlay (task 88):
/// nothing is computed per frame beyond an add. Holds no address, no login and nothing the browser sent.
/// </summary>
public sealed class RelaySocketStats(DateTimeOffset openedAt)
{
    /// <summary>A send that takes this long means the browser (or the network to it) is not keeping up.</summary>
    public static readonly TimeSpan SlowSend = TimeSpan.FromMilliseconds(250);

    private long _bytesSent;
    private long _sendingSinceMs;
    private long _slowSends;
    private long _longestSendTicks;

    /// <summary>When the socket was opened.</summary>
    public DateTimeOffset OpenedAt { get; } = openedAt;

    /// <summary>Bytes the browser has taken so far.</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    /// <summary>When the send in progress began (unix milliseconds); 0 while the socket is idle. A send that stays long is a browser, or a network to it, that does not take the video.</summary>
    public long SendingSinceMs => Interlocked.Read(ref _sendingSinceMs);

    /// <summary>How many sends took at least <see cref="SlowSend"/>.</summary>
    public long SlowSends => Interlocked.Read(ref _slowSends);

    /// <summary>The longest send so far.</summary>
    public TimeSpan LongestSend => TimeSpan.FromTicks(Interlocked.Read(ref _longestSendTicks));

    /// <summary>A part is about to be sent to the browser.</summary>
    public void SendStarted(DateTimeOffset now) => Interlocked.Exchange(ref _sendingSinceMs, now.ToUnixTimeMilliseconds());

    /// <summary>The part was sent (<paramref name="taken"/> true) or not, and took <paramref name="took"/>.</summary>
    public void SendEnded(long bytes, bool taken, TimeSpan took)
    {
        Interlocked.Exchange(ref _sendingSinceMs, 0);
        if (taken)
        {
            Interlocked.Add(ref _bytesSent, bytes);
        }

        if (took >= SlowSend)
        {
            Interlocked.Increment(ref _slowSends);
        }

        long ticks = took.Ticks;
        long seen = Interlocked.Read(ref _longestSendTicks);
        while (ticks > seen)
        {
            long before = Interlocked.CompareExchange(ref _longestSendTicks, ticks, seen);
            if (before == seen)
            {
                break;
            }

            seen = before;
        }
    }
}

/// <summary>The live sockets that are open now, by camera and stream, for the stats overlay.</summary>
public sealed class RelayRegistry(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly List<(string Camera, string Stream, RelaySocketStats Stats)> _open = [];

    /// <summary>Registers an open live socket; dispose the result when it ends.</summary>
    public IDisposable Open(string camera, string stream, out RelaySocketStats stats)
    {
        ArgumentException.ThrowIfNullOrEmpty(camera);
        ArgumentException.ThrowIfNullOrEmpty(stream);
        var created = new RelaySocketStats(time.GetUtcNow());
        stats = created;
        lock (_gate)
        {
            _open.Add((camera, stream, created));
        }

        return new Registration(this, created);
    }

    /// <summary>The sockets open now for a camera's stream, oldest first.</summary>
    public IReadOnlyList<RelaySocketStats> Sockets(string camera, string stream)
    {
        lock (_gate)
        {
            return [.. _open.Where(each => each.Camera == camera && each.Stream == stream).Select(each => each.Stats)];
        }
    }

    private sealed class Registration(RelayRegistry owner, RelaySocketStats stats) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._open.RemoveAll(each => ReferenceEquals(each.Stats, stats));
            }
        }
    }
}
