using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// The media core without its process: every configured stream as a <see cref="StreamPipeline"/>,
/// one clock for all of them and one writing thread for the volume. The host process wraps this
/// in a hosted service; a test runs it as it is.
/// <para>
/// Stopping is orderly: the receivers are cancelled, each stream's recorder then completes its
/// open segment on the writing thread, and the thread ends when its queue is empty.
/// </para>
/// </summary>
public sealed class MediaCore : IAsyncDisposable
{
    /// <summary>How long stopping waits for the writing thread to finish what is queued.</summary>
    public static readonly TimeSpan WriterStopTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;
    private readonly VolumeWriter _writer;
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<Task<RtspSessionEnd>> _runs = [];
    private readonly Func<long> _workingSet;
    private bool _started;
    private bool _stopped;

    /// <param name="configuration">What to record and how.</param>
    /// <param name="store">Where segments go.</param>
    /// <param name="loggers">The process's loggers.</param>
    /// <param name="time">The clock everything is timed by.</param>
    /// <param name="environment">Looks up an environment variable; camera logins come from here.</param>
    /// <param name="workingSet">Reads the process's working set in bytes, for the status line.</param>
    public MediaCore(
        HostConfiguration configuration,
        ISegmentStore store,
        ILoggerFactory loggers,
        TimeProvider time,
        Func<string, string?> environment,
        Func<long>? workingSet = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(environment);

        _logger = loggers.CreateLogger("Bullseye.Media.Host");
        _workingSet = workingSet ?? (static () => Environment.WorkingSet);
        Clock = new UnifiedClock(time);
        _writer = new VolumeWriter(configuration.VolumeRoot, error => HostLog.WriterFault(_logger, error));

        var streams = new List<StreamPipeline>();
        foreach (CameraConfiguration camera in configuration.Cameras)
        {
            CameraLogin login = CameraLogin.Read(camera.CredentialsEnvironment, environment);
            if (login.Problem is not null)
            {
                HostLog.LoginUnavailable(_logger, camera.Id, login.Problem);
            }

            foreach (StreamConfiguration stream in camera.Streams)
            {
                streams.Add(new StreamPipeline(camera, stream, login, configuration, store, _writer, Clock, time, loggers));
            }
        }

        Streams = streams;
        HostLog.Starting(_logger, streams.Count, configuration.Cameras.Count, configuration.SegmentLength.TotalSeconds, configuration.VolumeRoot);
    }

    /// <summary>The process-wide clock every stream's timeline is anchored to.</summary>
    public UnifiedClock Clock { get; }

    public IReadOnlyList<StreamPipeline> Streams { get; }

    /// <summary>Starts every stream. Returns at once; streams connect, fail and reconnect on their own.</summary>
    public void Start()
    {
        if (_started)
        {
            throw new InvalidOperationException("The media core was already started.");
        }

        _started = true;
        foreach (StreamPipeline stream in Streams)
        {
            _runs.Add(Task.Run(() => stream.RunAsync(_cancel.Token)));
        }
    }

    /// <summary>
    /// Stops every stream and completes every open segment. True when the writing thread finished
    /// in time; false when it is stuck on the disk and segments may have been left open.
    /// </summary>
    public async Task<bool> StopAsync()
    {
        if (_stopped)
        {
            return true;
        }

        _stopped = true;
        await _cancel.CancelAsync().ConfigureAwait(false);

        // Each run ends by queueing its recorder's completion, so the queue is final once all have ended.
        await Task.WhenAll(_runs).ConfigureAwait(false);
        bool finished = await Task.Run(() => _writer.Stop(WriterStopTimeout)).ConfigureAwait(false);
        if (finished)
        {
            HostLog.Stopped(_logger);
        }
        else
        {
            HostLog.WriterStuck(_logger, WriterStopTimeout.TotalSeconds);
        }

        return finished;
    }

    /// <summary>Writes one Information line per stream: what it received, wrote and dropped, and the process's working set.</summary>
    public void LogStatus()
    {
        long workingSetMegabytes = _workingSet() / (1024 * 1024);
        foreach (StreamPipeline stream in Streams)
        {
            RecorderCounters counters = stream.Recorder.Counters;
            string state = stream.State.ToString();
            HostLog.Status(
                _logger,
                stream.CameraId,
                stream.StreamName,
                state,
                stream.FramesReceived,
                counters.FramesWritten,
                counters.FramesDropped + stream.Feed.FramesDropped,
                counters.SegmentsCompleted,
                counters.StorageFailures,
                stream.Reconnects,
                workingSetMegabytes);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _writer.Dispose();
        _cancel.Dispose();
    }
}
