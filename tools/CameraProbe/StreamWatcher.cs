using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// The login of a run. Not a record on purpose: a record prints every member, and this
/// holds a password. It lives in memory only and is handed to the ONVIF client and to the
/// RTSP driver as it is, never as part of an address or of a command line.
/// </summary>
public sealed class ProbeLogin(string userName, string password)
{
    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public override string ToString() => "ProbeLogin { *** }";
}

/// <summary>
/// One stream to watch. <see cref="Address"/> holds no login; the login travels beside it.
/// Not a record, for the reason <see cref="ProbeLogin"/> is none.
/// </summary>
public sealed class StreamTarget
{
    public StreamTarget(string cameraId, StreamRole role, Uri address, ProbeLogin login)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(login);
        if (!string.IsNullOrEmpty(address.UserInfo))
        {
            throw new ArgumentException("The address of a stream must not hold a login; pass the login beside it.", nameof(address));
        }

        CameraId = cameraId;
        Role = role;
        Address = address;
        Login = login;
    }

    /// <summary>The camera's index, as it stands in the <c>Camera</c> logging scope.</summary>
    public string CameraId { get; }

    public StreamRole Role { get; }

    public Uri Address { get; }

    public ProbeLogin Login { get; }

    public override string ToString() => $"StreamTarget {{ Camera = {CameraId}, Role = {Role} }}";
}

/// <summary>
/// How long a stream is watched: at least <paramref name="BeforeRequest"/> from its first
/// frame to the keyframe request, then <paramref name="AfterRequest"/> to the end. Between
/// the two the watch goes on for up to one more GOP, until the moment the request can be
/// answered visibly; see <see cref="KeyframeMath.RequestDelay"/>.
/// </summary>
public sealed record StreamWatchPlan(TimeSpan BeforeRequest, TimeSpan AfterRequest)
{
    /// <summary>15 s to count GOPs of cameras that send a keyframe as rarely as every 7 s, then 7 s to see the keyframe asked for.</summary>
    public static StreamWatchPlan Default { get; } = new(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(7));
}

/// <summary>Opens a stream for a bounded time and reports what arrived.</summary>
public interface IStreamWatcher
{
    /// <summary>
    /// Watches the stream. <paramref name="midway"/> is called once, between the two parts
    /// of the watch, and is where the caller asks the camera for a keyframe; what it throws
    /// comes out of this call. A stream that fails is reported in the result, not thrown.
    /// </summary>
    Task<StreamWatch> WatchAsync(StreamTarget target, Func<CancellationToken, Task>? midway, CancellationToken cancellation);
}

/// <summary>
/// Watches a stream with the project's own RTSP driver, the one the recorder uses. One
/// session only: when it ends by itself the watch is over, where the recorder would connect
/// again. The login is given to the driver in its options and answers the camera's
/// challenge inside this process; nothing is started and nothing is written.
/// </summary>
public sealed class RtspStreamWatcher : IStreamWatcher
{
    private readonly StreamWatchPlan _plan;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="logger">
    /// Where the driver logs. Its Information lines are written at Debug here: for a probe
    /// they are detail. Lines that carry an address or a camera's words are dealt with by
    /// <see cref="GuardedLoggerProvider"/>, whatever their level.
    /// </param>
    public RtspStreamWatcher(StreamWatchPlan plan, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _plan = plan;
        _time = time;
        _logger = new QuieterLogger(logger);
    }

    public async Task<StreamWatch> WatchAsync(StreamTarget target, Func<CancellationToken, Task>? midway, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(target);
        var gate = new Lock();
        var frames = new List<WatchedFrame>();
        RtspStreamTracks? tracks = null;
        ReadOnlyMemory<byte> firstKeyframe = default;
        RtspSessionEnd? ended = null;
        int requestAt = -1;
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sessionOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new RtspStreamOptions
        {
            CameraId = target.CameraId,
            Role = target.Role,
            Address = target.Address,
            UserName = target.Login.UserName,
            Password = target.Login.Password,
        };

        // The callbacks run on the driver's thread and only take notes. A second session would
        // start with new tracks; the watch is over before that, so only the first is kept.
        var callbacks = new RtspStreamCallbacks
        {
            Tracks = described =>
            {
                lock (gate)
                {
                    tracks ??= described;
                }
            },
            Video = unit =>
            {
                lock (gate)
                {
                    if (ended is not null)
                    {
                        return;
                    }

                    if (frames.Count == 0)
                    {
                        firstKeyframe = unit.Data;
                    }

                    frames.Add(new WatchedFrame(unit.Time, unit.IsKeyframe));
                }

                firstFrame.TrySetResult();
            },
            SessionEnded = end =>
            {
                lock (gate)
                {
                    ended ??= end;
                }

                sessionOver.TrySetResult();
            },
        };

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var receiver = new RtspStreamReceiver(options, new RtspStreamTimelines(new UnifiedClock(_time)), callbacks, _time, _logger);
        Task<RtspSessionEnd> run = Task.Run(() => receiver.RunAsync(stop.Token), CancellationToken.None);
        RtspSessionEnd last;
        try
        {
            // The driver's own timeouts bound the wait for the first frame.
            await Task.WhenAny(firstFrame.Task, sessionOver.Task, run).ConfigureAwait(false);
            if (firstFrame.Task.IsCompleted
                && await WaitAsync(_plan.BeforeRequest).ConfigureAwait(false)
                && await WaitAsync(RequestDelay()).ConfigureAwait(false))
            {
                lock (gate)
                {
                    requestAt = frames.Count;
                }

                if (midway is not null)
                {
                    await midway(cancellation).ConfigureAwait(false);
                }

                await WaitAsync(_plan.AfterRequest).ConfigureAwait(false);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            last = await run.ConfigureAwait(false);
        }

        cancellation.ThrowIfCancellationRequested();
        lock (gate)
        {
            // A login the camera rejects ends the driver without a session of its own to report.
            RtspSessionEnd? failure = ended ?? (last.Reason == RtspEndReason.Canceled ? null : last);
            int split = requestAt < 0 ? frames.Count : requestAt;
            return new StreamWatch
            {
                Failure = failure?.Reason,
                FailureDetail = failure?.Detail ?? string.Empty,
                Video = tracks?.Video,
                FirstKeyframe = firstKeyframe,
                AudioCodec = tracks?.Audio?.Codec,
                AudioClockRate = tracks?.Audio?.ClockRate,
                Before = [.. frames.Take(split)],
                After = [.. frames.Skip(split)],
            };
        }

        // The wait that puts the keyframe request where its answer can be seen; less than one GOP.
        TimeSpan RequestDelay()
        {
            lock (gate)
            {
                return KeyframeMath.RequestDelay(frames);
            }
        }

        // True when the time passed with the stream still up.
        async Task<bool> WaitAsync(TimeSpan time)
        {
            Task wait = Task.Delay(time, _time, stop.Token);
            Task first = await Task.WhenAny(wait, sessionOver.Task, run).ConfigureAwait(false);
            return first == wait && wait.IsCompletedSuccessfully;
        }
    }

    /// <summary>Passes everything on, Information as Debug.</summary>
    private sealed class QuieterLogger(ILogger inner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(Quieter(logLevel));

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LogLevel quieter = Quieter(logLevel);
            inner.Log(quieter, eventId, state, exception, formatter);
        }

        private static LogLevel Quieter(LogLevel level) => level == LogLevel.Information ? LogLevel.Debug : level;
    }
}
