using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>How a stand-in camera behaves when the media core connects to one of its streams.</summary>
internal enum StandInBehaviour
{
    /// <summary>Delivers, and ends its session when it is told to.</summary>
    Obedient,

    /// <summary>Delivers, and never ends its session, whatever it is told.</summary>
    Stuck,

    /// <summary>Refuses every connection, as a camera that is switched off does.</summary>
    Unreachable,
}

/// <summary>
/// One session of a stand-in camera. It begins with the description and two groups of pictures
/// (a keyframe and a delta frame each); the test delivers more with <see cref="Deliver"/>.
/// </summary>
internal sealed class StandInSession(string stream, RtspStreamOptions options, RtspStreamCallbacks callbacks, long startTicks)
{
    private readonly Lock _gate = new();
    private long _next = startTicks;
    private volatile bool _ended;
    private volatile bool _toldToStop;

    /// <summary>"camera/role".</summary>
    public string Stream { get; } = stream;

    /// <summary>What the media core connected with.</summary>
    public RtspStreamOptions Options { get; } = options;

    /// <summary>True once the session has returned to the receiver: its socket, in a real session, is closed.</summary>
    public bool Ended
    {
        get => _ended;
        set => _ended = value;
    }

    /// <summary>True once the media core has told the session to stop.</summary>
    public bool ToldToStop
    {
        get => _toldToStop;
        set => _toldToStop = value;
    }

    public void Begin() => callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));

    /// <summary>Delivers whole groups of pictures, as the receive thread of a session would: one frame at a time.</summary>
    public void Deliver(int groups)
    {
        lock (_gate)
        {
            for (int i = 0; i < groups; i++)
            {
                callbacks.Video(Key(_next));
                callbacks.Video(Delta(_next + F));
                _next += 2 * F;
            }
        }
    }

    /// <summary>Delivers one delta frame on its own, as the middle of a group of pictures.</summary>
    public void DeliverDelta()
    {
        lock (_gate)
        {
            callbacks.Video(Delta(_next));
            _next += F;
        }
    }
}

/// <summary>
/// The cameras a media core under test connects to: no sockets, a stand-in for the RTSP session
/// of every stream. Every session of a stream has frame times later than the one before it.
/// </summary>
internal sealed class StandInCameras : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<StandInSession> _sessions = [];
    private readonly Dictionary<string, StandInBehaviour> _behaviours = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _mostAtOnce = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _number;

    /// <summary>What to hand the media core as <see cref="MediaCoreOptions.Sessions"/>.</summary>
    public Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner> Sessions =>
        (options, callbacks) => cancellation => RunAsync(options, callbacks, cancellation);

    /// <summary>How many sessions have begun in all, each having delivered its first two groups of pictures.</summary>
    public int Total
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count;
            }
        }
    }

    public void Dispose() => _never.TrySetResult();

    /// <summary>Sets how a camera behaves from its next connection on.</summary>
    public void Behave(string camera, StandInBehaviour behaviour)
    {
        lock (_gate)
        {
            _behaviours[camera] = behaviour;
        }
    }

    /// <summary>How many sessions of "camera/role" have begun.</summary>
    public int Began(string stream)
    {
        lock (_gate)
        {
            return _sessions.Count(session => session.Stream == stream);
        }
    }

    /// <summary>How many times the media core tried to connect to "camera/role", sessions and refusals alike.</summary>
    public int Attempts(string stream)
    {
        lock (_gate)
        {
            return _attempts.GetValueOrDefault(stream);
        }
    }

    /// <summary>How many sessions of "camera/role" have not ended.</summary>
    public int Live(string stream)
    {
        lock (_gate)
        {
            return _sessions.Count(session => session.Stream == stream && !session.Ended);
        }
    }

    /// <summary>The most sessions "camera/role" ever had at one time; more than one would be two connections to one stream.</summary>
    public int MostAtOnce(string stream)
    {
        lock (_gate)
        {
            return _mostAtOnce.GetValueOrDefault(stream);
        }
    }

    /// <summary>The newest session of "camera/role".</summary>
    public StandInSession Last(string stream)
    {
        lock (_gate)
        {
            return _sessions.Last(session => session.Stream == stream);
        }
    }

    private async Task<RtspSessionEnd> RunAsync(RtspStreamOptions options, RtspStreamCallbacks callbacks, CancellationToken cancellation)
    {
        string stream = $"{options.CameraId}/{options.RoleName}";
        StandInBehaviour behaviour;
        lock (_gate)
        {
            behaviour = _behaviours.GetValueOrDefault(options.CameraId);
            _attempts[stream] = _attempts.GetValueOrDefault(stream) + 1;
        }

        if (behaviour == StandInBehaviour.Unreachable)
        {
            return new RtspSessionEnd(RtspEndReason.Refused, 0, "the stand-in camera is switched off");
        }

        var session = new StandInSession(stream, options, callbacks, Interlocked.Increment(ref _number) * 1000 * S);
        session.Begin();
        session.Deliver(groups: 2);
        lock (_gate)
        {
            _sessions.Add(session);
            int live = _sessions.Count(other => other.Stream == stream && !other.Ended);
            _mostAtOnce[stream] = Math.Max(_mostAtOnce.GetValueOrDefault(stream), live);
        }

        using CancellationTokenRegistration told = cancellation.Register(() => session.ToldToStop = true);
        if (behaviour == StandInBehaviour.Stuck)
        {
            await _never.Task;
        }
        else
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }
            catch (OperationCanceledException)
            {
            }
        }

        lock (_gate)
        {
            session.Ended = true;
        }

        return new RtspSessionEnd(RtspEndReason.Canceled, 4, "ended by the test");
    }
}
