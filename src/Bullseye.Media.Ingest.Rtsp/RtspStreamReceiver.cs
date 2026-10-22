using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>Runs one session to its end. The receiver calls it again for every reconnect.</summary>
public delegate Task<RtspSessionEnd> RtspSessionRunner(CancellationToken cancellation);

/// <summary>
/// Keeps one stream of one camera coming: runs a session, and when it ends, waits and
/// runs another. The wait starts at one second, doubles up to the cap, and starts over
/// after a session that delivered frames. It stops for good only when cancelled, when
/// the camera rejects the login (repeating a wrong password locks accounts), or when one
/// of the caller's callbacks throws (reconnecting would only make it throw again).
/// Every session maps onto the same timelines, so time never goes backward across a reconnect.
/// </summary>
public sealed class RtspStreamReceiver
{
    private readonly RtspStreamOptions _options;
    private readonly RtspSessionRunner _runSession;
    private readonly RtspStreamCallbacks _callbacks;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string _address;
    private readonly Lock _sessionGate = new();
    private CancellationTokenSource? _session;

    /// <summary>Receives over RTSP. The timelines belong to the stream and are used by every session.</summary>
    public RtspStreamReceiver(
        RtspStreamOptions options,
        RtspStreamTimelines timelines,
        RtspStreamCallbacks callbacks,
        TimeProvider time,
        ILogger logger)
        : this(
            options,
            async cancellation =>
            {
                using var session = new RtspStreamSession(options, timelines, callbacks, time, logger);
                return await session.RunAsync(cancellation).ConfigureAwait(false);
            },
            callbacks,
            time,
            logger)
    {
        ArgumentNullException.ThrowIfNull(timelines);
    }

    /// <summary>Receives through <paramref name="runSession"/>, which stands in for the RTSP session in tests.</summary>
    public RtspStreamReceiver(
        RtspStreamOptions options,
        RtspSessionRunner runSession,
        RtspStreamCallbacks callbacks,
        TimeProvider time,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runSession);
        ArgumentNullException.ThrowIfNull(callbacks);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _runSession = runSession;
        _callbacks = callbacks;
        _time = time;
        _logger = logger;
        _address = SecretRedactor.RedactAddress(options.Address);
    }

    /// <summary>The scope every log line of a stream is written in.</summary>
    internal static Dictionary<string, object?> LogScope(RtspStreamOptions options) =>
        new(StringComparer.Ordinal) { ["Camera"] = options.CameraId, ["Stream"] = options.RoleName };

    /// <summary>
    /// Runs until cancelled or until the camera rejects the login, and returns how the
    /// last session ended: <see cref="RtspEndReason.Canceled"/>,
    /// <see cref="RtspEndReason.AuthenticationFailed"/> or <see cref="RtspEndReason.SinkFailed"/>.
    /// </summary>
    public async Task<RtspSessionEnd> RunAsync(CancellationToken cancellation)
    {
        using IDisposable? scope = _logger.BeginScope(LogScope(_options));
        var backoff = new ReconnectBackoff(_options.InitialRetryDelay, _options.MaxRetryDelay);

        for (int attempt = 1; ; attempt++)
        {
            if (cancellation.IsCancellationRequested)
            {
                return Stopped();
            }

            IngestLog.Connecting(_logger, _address, attempt);
            using var sessionEnds = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            lock (_sessionGate)
            {
                _session = sessionEnds;
            }

            RtspSessionEnd end;
            try
            {
                end = await RunOneAsync(sessionEnds.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (_sessionGate)
                {
                    _session = null;
                }
            }

            if (cancellation.IsCancellationRequested)
            {
                return Stopped();
            }

            if (end.Reason == RtspEndReason.Canceled)
            {
                // Not the caller's cancellation (that was handled above): a restart was asked for. Connect again at once.
                IngestLog.SessionEnded(_logger, RtspEndReason.Restarted, 0, "a new session was asked for");
                ReportEnd(new RtspSessionEnd(RtspEndReason.Restarted, 0, "a new session was asked for"));
                continue;
            }

            IngestLog.SessionEnded(_logger, end.Reason, end.VideoFrames, end.Detail);
            end = ReportEnd(end);

            if (end.Reason == RtspEndReason.AuthenticationFailed)
            {
                IngestLog.AuthenticationFailed(_logger, _address);
                return end;
            }

            if (end.Reason == RtspEndReason.SinkFailed)
            {
                IngestLog.SinkFailureIsFinal(_logger, end.Detail);
                return end;
            }

            if (end.VideoFrames > 0)
            {
                backoff.Reset();
            }

            TimeSpan wait = backoff.Next();
            IngestLog.Reconnecting(_logger, wait.TotalSeconds);
            try
            {
                await Task.Delay(wait, _time, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Stopped();
            }
        }
    }

    /// <summary>
    /// Ends the session that runs, if any, and has the receiver connect again at once (no wait): what the camera sends no longer fits
    /// the session, as when its codec was changed without the connection being dropped. Safe from any thread.
    /// </summary>
    /// <returns>False when no session runs now.</returns>
    public bool RestartSession()
    {
        lock (_sessionGate)
        {
            if (_session is not { } session)
            {
                return false;
            }

            try
            {
                session.Cancel();
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            return true;
        }
    }

    private async Task<RtspSessionEnd> RunOneAsync(CancellationToken cancellation)
    {
        try
        {
            return await _runSession(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return new RtspSessionEnd(RtspEndReason.Canceled, 0, "cancelled");
        }
#pragma warning disable CA1031 // One stream's bug must not stop the stream for good; it is logged and retried.
        catch (Exception error)
#pragma warning restore CA1031
        {
            IngestLog.SessionCrashed(_logger, error);
            return new RtspSessionEnd(RtspEndReason.Unusable, 0, error.GetType().Name);
        }
    }

    /// <summary>Tells the caller. A callback that throws here is a failed sink like any other.</summary>
    private RtspSessionEnd ReportEnd(RtspSessionEnd end)
    {
        try
        {
            _callbacks.SessionEnded(end);
            return end;
        }
#pragma warning disable CA1031 // Whatever the caller's callback throws must stop this stream, not the process.
        catch (Exception error)
#pragma warning restore CA1031
        {
            IngestLog.SinkFailed(_logger, error, nameof(RtspStreamCallbacks.SessionEnded));
            return new RtspSessionEnd(
                RtspEndReason.SinkFailed,
                end.VideoFrames,
                $"the {nameof(RtspStreamCallbacks.SessionEnded)} callback threw {error.GetType().Name}");
        }
    }

    private RtspSessionEnd Stopped()
    {
        IngestLog.Stopped(_logger);
        return new RtspSessionEnd(RtspEndReason.Canceled, 0, "cancelled");
    }
}
