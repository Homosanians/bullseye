using Bullseye.Media.Domain;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Health;

/// <summary>What is known of one stream on the monotonic clock.</summary>
/// <param name="SinceLastFrame">How long since a frame last arrived, counted from when the stream was first known, a restart or a new media-core lifetime when no frame has arrived since.</param>
/// <param name="SessionEndsInWindow">How many of its sessions ended within the window asked for.</param>
/// <param name="ReceivedThisLifetime">True once a frame was seen to arrive since the tracker started, its last restart, or the media core's last start.</param>
public sealed record StreamFacts(TimeSpan SinceLastFrame, int SessionEndsInWindow, bool ReceivedThisLifetime);

/// <summary>
/// Turns each status the media core gives into per-stream facts: a rise in <c>frames_received</c> is a frame, a rise in <c>reconnects</c>
/// is a session end, both timed by <see cref="TimeProvider.GetTimestamp"/> when the status is read, so a step of the wall clock changes
/// nothing. A counter that goes down is a reset, never a negative count: a frame counter that starts again above zero is a frame. A new
/// <c>started_unix_ms</c> is a new media-core lifetime: every stream starts as just seen, with nothing received yet. The first look at a
/// stream is never a frame of its own: what the counters held then rose before this tracker saw them. Safe from any thread.
/// </summary>
public sealed class StreamFactsTracker(TimeProvider time)
{
    /// <summary>The longest flapping window a setting may ask for; older session ends are dropped.</summary>
    private static readonly TimeSpan LongestWindow = TimeSpan.FromHours(1);

    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, StreamRole Role), Stream> _streams = [];
    private readonly HashSet<string> _withSub = new(StringComparer.Ordinal);
    private long? _started;

    /// <summary>The media core's start (<c>started_unix_ms</c>) as the last status gave it; null before the first.</summary>
    public long? StartedUnixMs
    {
        get
        {
            lock (_gate)
            {
                return _started;
            }
        }
    }

    /// <summary>Reads one status of the media core.</summary>
    public void Observe(Wire.StatusReply status)
    {
        ArgumentNullException.ThrowIfNull(status);
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            bool newLifetime = _started is { } known && known != status.StartedUnixMs;
            _started = status.StartedUnixMs;
            if (newLifetime)
            {
                // Its counters start again from nothing, and every stream gets a fresh delay.
                RestartAll(now);
                _withSub.Clear();
                foreach (Stream stream in _streams.Values)
                {
                    stream.Frames = 0;
                    stream.Reconnects = 0;
                    stream.Counted = true;
                }
            }

            foreach (Wire.StreamStatus reported in status.Streams)
            {
                if (RoleOf(reported.Role) is not { } role)
                {
                    continue;
                }

                if (role == StreamRole.Sub)
                {
                    _withSub.Add(reported.CameraId);
                }

                Stream stream = Find(reported.CameraId, role, now);
                Count(stream, reported.FramesReceived, reported.Reconnects, now);
            }

            long oldest = now - (long)(LongestWindow.TotalSeconds * _time.TimestampFrequency);
            foreach (Stream stream in _streams.Values)
            {
                while (stream.SessionEnds.TryPeek(out long at) && at < oldest)
                {
                    stream.SessionEnds.Dequeue();
                }
            }
        }
    }

    /// <summary>The facts of one stream. A stream the status never named is known from the first time it is asked for, so one that is expected and missing still counts towards down.</summary>
    public StreamFacts Facts(string cameraId, StreamRole role, TimeSpan flapWindow)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            Stream stream = Find(cameraId, role, now);
            long windowStart = now - (long)(flapWindow.TotalSeconds * _time.TimestampFrequency);
            return new StreamFacts(_time.GetElapsedTime(stream.LastFrameAt, now), stream.SessionEnds.Count(at => at >= windowStart), stream.Received);
        }
    }

    /// <summary>When the stream last had a frame, as a monotonic timestamp (or when it was first known, or restarted, if none came since).</summary>
    public long LastFrameAt(string cameraId, StreamRole role)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            return Find(cameraId, role, _time.GetTimestamp()).LastFrameAt;
        }
    }

    /// <summary>Every stream starts as just seen, with nothing received and no session end counted: the media core was away and is back.</summary>
    public void Restart()
    {
        lock (_gate)
        {
            RestartAll(_time.GetTimestamp());
        }
    }

    /// <summary>Drops what is known of a camera that is gone.</summary>
    public void Forget(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            _withSub.Remove(cameraId);
            foreach ((string Camera, StreamRole Role) key in _streams.Keys.Where(key => key.Camera == cameraId).ToList())
            {
                _streams.Remove(key);
            }
        }
    }

    /// <summary>The cameras something is known of.</summary>
    public IReadOnlyList<string> KnownCameras()
    {
        lock (_gate)
        {
            return [.. _streams.Keys.Select(key => key.Camera).Distinct(StringComparer.Ordinal)];
        }
    }

    /// <summary>True when a sub stream of the camera was seen in this media-core lifetime.</summary>
    public bool HasSub(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            return _withSub.Contains(cameraId);
        }
    }

    private static StreamRole? RoleOf(Wire.StreamRole role) => role switch
    {
        Wire.StreamRole.Main => StreamRole.Main,
        Wire.StreamRole.Sub => StreamRole.Sub,
        _ => null,
    };

    private static void Count(Stream stream, long frames, long reconnects, long now)
    {
        if (!stream.Counted)
        {
            // The first look: a baseline, never a frame or a session end.
            stream.Frames = frames;
            stream.Reconnects = reconnects;
            stream.Counted = true;
            return;
        }

        // A counter below what it was has started again: what it holds now came since.
        long newFrames = frames >= stream.Frames ? frames - stream.Frames : frames;
        long newEnds = reconnects >= stream.Reconnects ? reconnects - stream.Reconnects : reconnects;
        stream.Frames = frames;
        stream.Reconnects = reconnects;
        if (newFrames > 0)
        {
            stream.LastFrameAt = now;
            stream.Received = true;
        }

        for (long end = 0; end < Math.Min(newEnds, 1000); end++)
        {
            stream.SessionEnds.Enqueue(now);
        }
    }

    private void RestartAll(long now)
    {
        foreach (Stream stream in _streams.Values)
        {
            stream.LastFrameAt = now;
            stream.Received = false;
            stream.SessionEnds.Clear();
        }
    }

    private Stream Find(string cameraId, StreamRole role, long now)
    {
        if (!_streams.TryGetValue((cameraId, role), out Stream? stream))
        {
            stream = new Stream { LastFrameAt = now };
            _streams[(cameraId, role)] = stream;
        }

        return stream;
    }

    private sealed class Stream
    {
        public long Frames { get; set; }

        public long Reconnects { get; set; }

        /// <summary>False until the counters were read once: the first read is a baseline.</summary>
        public bool Counted { get; set; }

        public long LastFrameAt { get; set; }

        public bool Received { get; set; }

        public Queue<long> SessionEnds { get; } = new();
    }
}
