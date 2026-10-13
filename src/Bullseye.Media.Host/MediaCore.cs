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
    private readonly ILogger _logger;
    private readonly VolumeWriter _writer;
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<Task<RtspSessionEnd>> _runs = [];
    private readonly Func<long> _workingSet;
    private readonly MediaCoreOptions _options;
    private readonly TimeProvider _time;
    private Task<bool>? _stopping;
    private bool _started;

    /// <param name="configuration">What to record and how.</param>
    /// <param name="store">Where segments go.</param>
    /// <param name="loggers">The process's loggers.</param>
    /// <param name="time">The clock everything is timed by.</param>
    /// <param name="environment">Looks up an environment variable; camera logins come from here.</param>
    /// <param name="workingSet">Reads the process's working set in bytes, for the status line.</param>
    /// <param name="options">How long stopping may take; and, for tests, a stand-in for the RTSP session.</param>
    public MediaCore(
        HostConfiguration configuration,
        ISegmentStore store,
        ILoggerFactory loggers,
        TimeProvider time,
        Func<string, string?> environment,
        Func<long>? workingSet = null,
        MediaCoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(environment);

        _logger = loggers.CreateLogger("Bullseye.Media.Host");
        _workingSet = workingSet ?? (static () => Environment.WorkingSet);
        _options = options ?? new MediaCoreOptions();
        if (_options.StopBudget <= TimeSpan.Zero || _options.StopBudget == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.StopBudget, "StopBudget must be a finite time greater than zero: a stop without a bound can outlast the container runtime's grace period.");
        }

        _time = time;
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
                streams.Add(new StreamPipeline(camera, stream, login, configuration, store, _writer, Clock, time, loggers, _options.Sessions));
            }
        }

        Streams = streams;
        HostLog.Starting(_logger, streams.Count, configuration.Cameras.Count, configuration.SegmentLength.TotalSeconds, configuration.VolumeRoot);
    }

    /// <summary>The process-wide clock every stream's timeline is anchored to.</summary>
    public UnifiedClock Clock { get; }

    public IReadOnlyList<StreamPipeline> Streams { get; }

    /// <summary>
    /// Null until the core has stopped; then whether it stopped in order: every receiver ended and the
    /// writing thread finished everything queued. The process's exit code says the same.
    /// </summary>
    public bool? StoppedCleanly => _stopping is { IsCompletedSuccessfully: true } stopping ? stopping.Result : null;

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
    /// Stops every stream and completes every open segment, within <see cref="MediaCoreOptions.StopBudget"/>
    /// in all (8 s by default, to fit the 10 s a container runtime gives before it kills): that covers
    /// the wait for the receivers, the wait for the writing thread, and the disposal that follows, which
    /// does not wait again for a thread stopping gave up on. Receivers are
    /// cancelled and waited for; one that does not end in time is given up on, and its recorder
    /// completes its segment all the same. Then the writing thread finishes what is queued.
    /// True when everything ended in time; false when a receiver or the writing thread did not,
    /// in which case footage may be missing at the end. Asking again gives the same answer.
    /// </summary>
    public Task<bool> StopAsync() => _stopping ??= StopOnceAsync();

    private async Task<bool> StopOnceAsync()
    {
        long begun = _time.GetTimestamp();
        await _cancel.CancelAsync().ConfigureAwait(false);

        bool receiversEnded = true;
        TimeSpan receiverWait = Min(_options.ReceiverStopTimeout, _options.StopBudget);
        try
        {
            await Task.WhenAll(_runs).WaitAsync(receiverWait, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            receiversEnded = false;
        }

        for (int i = 0; i < _runs.Count; i++)
        {
            if (!_runs[i].IsCompleted)
            {
                HostLog.ReceiverStuck(_logger, Streams[i].CameraId, Streams[i].StreamName, _options.ReceiverStopTimeout.TotalSeconds);
            }

            // A run that ended has done this already; for one that hangs it is done here, so its segment is completed too.
            Streams[i].Close();
        }

        // What the receivers did not use is the writer's, up to its own limit; the two never add up to more than the budget.
        TimeSpan remaining = _options.StopBudget - _time.GetElapsedTime(begun);
        TimeSpan writerWait = Min(_options.WriterStopTimeout, remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining);
        bool writerFinished = await Task.Run(() => _writer.Stop(writerWait)).ConfigureAwait(false);
        if (!writerFinished)
        {
            HostLog.WriterStuck(_logger, writerWait.TotalSeconds);
        }
        else if (receiversEnded)
        {
            HostLog.Stopped(_logger);
        }

        return receiversEnded && writerFinished;
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;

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

/// <summary>How the media core stops, and what it receives from.</summary>
public sealed class MediaCoreOptions
{
    /// <summary>
    /// The most that stopping, from the first cancellation to the writing thread's last wait, may take
    /// in all: the container runtime kills a process 10 s after it asks it to stop.
    /// </summary>
    public TimeSpan StopBudget { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>How long stopping waits for the receivers to end before it goes on without them.</summary>
    public TimeSpan ReceiverStopTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long stopping then waits for the writing thread to finish what is queued.</summary>
    public TimeSpan WriterStopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Stands in for the RTSP session of each stream, so the core can be run without a camera or a
    /// socket. Null in the product: every stream then receives over RTSP.
    /// </summary>
    public Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? Sessions { get; init; }
}
