using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>Where a stream is in its life, for the status line.</summary>
public enum StreamState
{
    Connecting,
    Receiving,
    Reconnecting,
    Stopped,
}

/// <summary>
/// One stream of one camera, end to end: the RTSP receiver, the GOP cache a live viewer will read
/// from, and the recorder behind its feed. Video goes to the cache and to the recorder. Audio is
/// received by the driver and ignored here: the MP4 writer has no audio track yet.
/// <para>
/// A stream fails alone. Whatever ends its receiver (a rejected login, a bug) is logged and leaves
/// every other stream as it was; a failing store costs segments and never ends the stream.
/// </para>
/// </summary>
public sealed class StreamPipeline
{
    /// <summary>How many frame bytes may wait for the writing thread, per stream, before frames are dropped.</summary>
    public const long MaxQueuedBytes = 16 * 1024 * 1024;

    private readonly RtspStreamOptions _options;
    private readonly UnifiedClock _clock;
    private readonly TimeProvider _time;
    private readonly ILogger _ingestLogger;
    private readonly ILogger _logger;
    private long _framesReceived;
    private long _sessions;
    private readonly Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? _sessionRunner;
    private int _state = (int)StreamState.Connecting;
    private int _closed;

    public StreamPipeline(
        CameraConfiguration camera,
        StreamConfiguration stream,
        CameraLogin login,
        HostConfiguration configuration,
        ISegmentStore store,
        VolumeWriter writer,
        UnifiedClock clock,
        TimeProvider time,
        ILoggerFactory loggers,
        Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? sessions = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);

        _clock = clock;
        _time = time;
        _sessionRunner = sessions;
        _logger = loggers.CreateLogger("Bullseye.Media.Host");
        _ingestLogger = loggers.CreateLogger("Bullseye.Media.Ingest.Rtsp");
        _options = new RtspStreamOptions
        {
            CameraId = camera.Id,
            Role = stream.Role,
            Address = stream.Address,
            UserName = login.UserName,
            Password = login.Password,
            SilenceTimeout = stream.SilenceTimeout ?? RtspStreamOptions.DefaultSilenceTimeout,
        };

        Cache = new GopCache(configuration.GopCacheBytes);
        Recorder = new StreamRecorder(
            camera.Id,
            stream.Role,
            store,
            new StreamRecorderOptions { SegmentLength = configuration.SegmentLength },
            loggers.CreateLogger("Bullseye.Media.Recording"));
        Feed = new RecordingFeed(Recorder, writer.Post, MaxQueuedBytes, _logger);
        string address = SecretRedactor.RedactAddress(stream.Address);
        HostLog.StreamConfigured(_logger, CameraId, StreamName, address, login.UserName is null ? "none" : "from the environment");
    }

    public string CameraId => _options.CameraId;

    public StreamRole Role => _options.Role;

    public string StreamName => _options.RoleName;

    /// <summary>The last complete group of pictures and the one in progress, for a viewer that joins.</summary>
    public GopCache Cache { get; }

    public StreamRecorder Recorder { get; }

    public RecordingFeed Feed { get; }

    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    /// <summary>How many sessions delivered a description after the first one.</summary>
    public long Reconnects => Math.Max(0, Interlocked.Read(ref _sessions) - 1);

    public StreamState State => (StreamState)Volatile.Read(ref _state);

    private bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>
    /// Receives until cancelled or until the receiver gives up, then has the recorder complete its
    /// segment. Never throws: how the stream ended is the result.
    /// </summary>
    public async Task<RtspSessionEnd> RunAsync(CancellationToken cancellation)
    {
        var callbacks = new RtspStreamCallbacks
        {
            // Each of these runs on the receive thread and only queues: see RecordingFeed.
            Tracks = tracks =>
            {
                if (IsClosed)
                {
                    return;
                }

                Interlocked.Increment(ref _sessions);
                Volatile.Write(ref _state, (int)StreamState.Receiving);
                Feed.BeginSession(tracks.Video);
            },
            Video = unit =>
            {
                if (IsClosed)
                {
                    return;
                }

                Interlocked.Increment(ref _framesReceived);
                Cache.Append(unit);
                Feed.Append(unit);
            },
            SessionEnded = _ =>
            {
                // The camera may stay away for hours: what the recorder holds goes to disk now and the
                // segment is completed, instead of waiting in memory for a session that may never come.
                if (!IsClosed)
                {
                    Volatile.Write(ref _state, (int)StreamState.Reconnecting);
                    Feed.Complete();
                }
            },
        };

        RtspSessionEnd end;
        try
        {
            RtspStreamReceiver receiver = _sessionRunner is null
                ? new RtspStreamReceiver(_options, new RtspStreamTimelines(_clock), callbacks, _time, _ingestLogger)
                : new RtspStreamReceiver(_options, _sessionRunner(_options, callbacks), callbacks, _time, _ingestLogger);
            end = await receiver.RunAsync(cancellation).ConfigureAwait(false);
            if (end.Reason != RtspEndReason.Canceled)
            {
                HostLog.StreamStopped(_logger, CameraId, StreamName, end.Reason, end.Detail);
            }
        }
#pragma warning disable CA1031 // One stream's bug must not take the other streams, or the process, with it.
        catch (Exception error)
#pragma warning restore CA1031
        {
            HostLog.StreamCrashed(_logger, error, CameraId, StreamName);
            end = new RtspSessionEnd(RtspEndReason.Unusable, 0, error.GetType().Name);
        }

        Close();
        return end;
    }

    /// <summary>
    /// Ends the stream's recording: the recorder writes what it holds and completes its segment, and
    /// whatever the receiver still delivers is ignored. Called when the receiver has ended, and by
    /// the media core for a receiver that did not end in time when the process stops. Only the first call does anything.
    /// </summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            Volatile.Write(ref _state, (int)StreamState.Stopped);
            Feed.Complete();
        }
    }
}
