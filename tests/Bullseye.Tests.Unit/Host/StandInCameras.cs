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

    /// <summary>
    /// Delivers, and ends its session only when it has been told to stop and the test has let it go
    /// (<see cref="StandInSession.Release"/>): the test decides how long the stop takes, not a clock.
    /// </summary>
    HeldUntilReleased,

    /// <summary>Delivers, and when it is told to stop, whoever tells it is held up for as long as the test lasts.</summary>
    BlocksWhoeverStopsIt,

    /// <summary>Rejects the login, which ends a stream for good.</summary>
    RejectsLogin,
}

/// <summary>
/// One session of a stand-in camera. It begins with the description and two groups of pictures
/// (a keyframe and a delta frame each); the test delivers more with <see cref="Deliver"/>.
/// </summary>
internal sealed class StandInSession(string stream, RtspStreamOptions options, RtspStreamCallbacks callbacks, long startTicks)
{
    private readonly Lock _gate = new();
    private long _next = startTicks;
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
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

    /// <summary>Completes once the test has let a held session go.</summary>
    public Task Released => _released.Task;

    /// <summary>Lets a <see cref="StandInBehaviour.HeldUntilReleased"/> session end, now or as soon as it is told to stop.</summary>
    public void Release() => _released.TrySetResult();

    /// <summary>The codec the session's description names, and the one <see cref="Deliver"/> sends unless told otherwise.</summary>
    public VideoCodec Codec { get; set; } = VideoCodec.H264;

    /// <summary>The name of the thread that told the session to stop, as it heard it: a cancellation's callbacks run on the thread that cancels.</summary>
    public string? StopHeardOn { get; set; }

    public void Begin() => callbacks.Tracks(new RtspStreamTracks(Codec, null));

    /// <summary>Delivers whole groups of pictures, as the receive thread of a session would: one frame at a time.</summary>
    public void Deliver(int groups) => Deliver(groups, Codec);

    /// <summary>
    /// The same, with frames of <paramref name="sends"/>, whatever the description said: a camera whose codec was changed
    /// in its own web page without its connection being dropped.
    /// </summary>
    public void Deliver(int groups, VideoCodec sends)
    {
        lock (_gate)
        {
            for (int i = 0; i < groups; i++)
            {
                callbacks.Video(Key(_next, sends));
                callbacks.Video(Delta(_next + F, sends));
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
#pragma warning disable CA2213 // Never disposed on purpose: a callback may still be waiting on it when the test ends, and is let go by Set.
    private readonly ManualResetEventSlim _testOver = new();
#pragma warning restore CA2213
    private int _number;
    private readonly Dictionary<string, VideoCodec> _codecs = new(StringComparer.Ordinal);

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

    public void Dispose()
    {
        _never.TrySetResult();
        _testOver.Set();
    }

    /// <summary>Sets the codec a camera names in the sessions it begins from now on.</summary>
    public void Names(string camera, VideoCodec codec)
    {
        lock (_gate)
        {
            _codecs[camera] = codec;
        }
    }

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

        if (behaviour == StandInBehaviour.RejectsLogin)
        {
            return new RtspSessionEnd(RtspEndReason.AuthenticationFailed, 0, "the stand-in camera rejected the login");
        }

        VideoCodec named;
        lock (_gate)
        {
            named = _codecs.GetValueOrDefault(options.CameraId, VideoCodec.H264);
        }

        var session = new StandInSession(stream, options, callbacks, Interlocked.Increment(ref _number) * 1000 * S) { Codec = named };
        session.Begin();
        session.Deliver(groups: 2);
        lock (_gate)
        {
            _sessions.Add(session);
            int live = _sessions.Count(other => other.Stream == stream && !other.Ended);
            _mostAtOnce[stream] = Math.Max(_mostAtOnce.GetValueOrDefault(stream), live);
        }

        using CancellationTokenRegistration told = cancellation.Register(() =>
        {
            session.StopHeardOn = Thread.CurrentThread.Name ?? "unnamed";
            session.ToldToStop = true;
        });
        if (behaviour == StandInBehaviour.BlocksWhoeverStopsIt)
        {
            // What is registered last is told first. The session listens with the first registration and the
            // blocker is the second, so the session does not hear of the stop for as long as the blocker blocks.
            var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellation.Register(() => heard.TrySetResult());
            cancellation.Register(() =>
            {
                session.ToldToStop = true;
                _testOver.Wait();
            });
            await heard.Task;
        }
        else if (behaviour == StandInBehaviour.Stuck)
        {
            await _never.Task;
        }
        else if (behaviour == StandInBehaviour.HeldUntilReleased)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }
            catch (OperationCanceledException)
            {
            }

            // The last of the three is for a test that has failed before it let the session go: its core
            // then stops within half a minute instead of holding the whole run up. No passing test gets near it.
            await Task.WhenAny(session.Released, _never.Task, Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None));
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

/// <summary>
/// A log that holds up whoever writes the first line containing a given text, until the test lets go.
/// It stands in for anything that makes a step of the media core take long where it should not.
/// </summary>
internal sealed class GatedLogFactory(Bullseye.Tests.Unit.Recording.RecordedLog log, string holdAt) : Microsoft.Extensions.Logging.ILoggerFactory, Microsoft.Extensions.Logging.ILogger
{
    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable CA2213 // Never disposed on purpose: the held writer may still be waiting when the test ends.
    private readonly ManualResetEventSlim _letGo = new();
#pragma warning restore CA2213
    private int _used;

    /// <summary>Completes once a writer is being held.</summary>
    public Task Held => _held.Task;

    public void LetGo() => _letGo.Set();

    public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider)
    {
    }

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;

    public void Dispose() => _letGo.Set();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        log.Log(logLevel, eventId, state, exception, formatter);
        if (formatter(state, exception).Contains(holdAt, StringComparison.Ordinal) && Interlocked.Exchange(ref _used, 1) == 0)
        {
            _held.TrySetResult();
            _letGo.Wait();
        }
    }
}

/// <summary>A log whose writer throws at every line containing a given text, as a broken log sink would.</summary>
internal sealed class ThrowingLogFactory(Bullseye.Tests.Unit.Recording.RecordedLog log, string throwAt) : Microsoft.Extensions.Logging.ILoggerFactory, Microsoft.Extensions.Logging.ILogger
{
    private int _thrown;

    /// <summary>How many lines the sink threw at.</summary>
    public int Thrown => Volatile.Read(ref _thrown);

    public void AddProvider(Microsoft.Extensions.Logging.ILoggerProvider provider)
    {
    }

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;

    public void Dispose()
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        log.Log(logLevel, eventId, state, exception, formatter);
        if (formatter(state, exception).Contains(throwAt, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _thrown);
            throw new InvalidOperationException("The log sink is broken.");
        }
    }
}
