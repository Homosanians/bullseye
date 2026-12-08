using System.Diagnostics.Metrics;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// The media core without its process: every configured stream as a <see cref="StreamPipeline"/>,
/// one clock for all of them and one writing thread for the volume. The host process wraps this
/// in a hosted service; a test runs it as it is.
/// <para>
/// What it runs can be replaced while it runs (<see cref="ApplyAsync"/>): the difference is worked
/// out per stream, and a stream the new configuration does not change is not touched.
/// </para>
/// <para>
/// Stopping is orderly: the receivers are cancelled, each stream's recorder then completes its
/// open segment on the writing thread, and the thread ends when its queue is empty.
/// </para>
/// <para>
/// Threading: every member is safe from any thread. One worker changes the set of streams: it
/// applies one configuration at a time, and of the configurations asked for while it is busy it
/// keeps only the newest. The stop ends its work.
/// </para>
/// </summary>
public sealed class MediaCore : IAsyncDisposable
{
    /// <summary>The name of the meter the media core's measurements are on.</summary>
    public const string MeterName = "Bullseye.Media";

    private readonly ILogger _logger;
    private readonly ILoggerFactory _loggers;
    private readonly ISegmentStore _store;
    private readonly ISegmentStore _recordedStore;
    private readonly VolumeWriter _writer;
    private readonly Func<long> _workingSet;
    private readonly MediaCoreOptions _options;
    private readonly TimeProvider _time;
    private readonly Meter _meter;
    private readonly Counter<long> _applies;
    private readonly Histogram<double> _applyDuration;
    private readonly Counter<long> _streamRestarts;
    private readonly Counter<long> _camerasRefused;
    private readonly IndexFeed? _feed;
    private readonly IndexUpkeep? _upkeep;
    private readonly Counter<long>? _reportsLeft;

    // Cancelled when the stop begins: an apply that is waiting for something gives the wait up.
    private readonly CancellationTokenSource _stopSignal = new();
    private readonly CancellationToken _stopToken;

    // Replaced whole, read and written through Volatile, never under the gate.
    private EventFootageSet _eventFootage;
    private volatile bool _eventFootageKnown;
    private readonly object _replacedGate = new();
    private readonly DroppedRanges _dropped;
    private (EventFootageSet? Set, IReadOnlyList<Bullseye.Media.Retention.RecordedEvent>? Dropped, IReadOnlyList<Bullseye.Media.Retention.RecordedEvent> Events) _retained = (null, null, []);

    // Guards everything below. Held for bookkeeping only: never across a wait, a log line or the making of a pipeline.
    private readonly Lock _gate = new();
    private readonly List<Running> _streams = [];

    // Streams that have left the set (removed, restarted, retried, or given up on) whose recorder's last reports may not
    // have reached the index yet. Each stays here until they have; the stop waits for whatever is still here.
    private readonly List<Running> _draining = [];
    private CoreConfiguration _configuration;

    // For each camera that runs, the version of the configuration its settings were taken from.
    private Dictionary<string, long> _cameraVersions = new(StringComparer.Ordinal);
    private IReadOnlyList<CameraRefusal> _refused = [];

    // The cameras the last apply kept as they ran because it was asked to (CameraHold.Refused false), with the reason it was given.
    private IReadOnlyList<CameraRefusal> _kept = [];

    // The budget and priority last logged, and what the feeds of streams that left the set dropped, for the measurements.
    private (long Bytes, WriteQueuePriority Priority) _budgetSaid;
    private readonly Dictionary<(string CameraId, StreamRole Role), SlowDiskState> _retired = [];
    private readonly Dictionary<(string CameraId, StreamRole Role), LiveCounts> _retiredLive = [];

    // What the worker has still to do: at most one configuration, the newest asked for, and the retries.
    private PendingApply? _pendingApply;
    private List<(string CameraId, TaskCompletionSource<int> Done)> _pendingRetries = [];
    private long? _applyingVersion;

    // What the worker has taken and not answered yet; the stop answers for it when it gives up on the worker.
    private PendingApply? _takenApply;
    private List<(string CameraId, TaskCompletionSource<int> Done)> _takenRetries = [];
    private bool _working;
    private Task _worker = Task.CompletedTask;
    private Task<bool>? _stopping;
    private bool _started;

    /// <summary>The core of a recorder-only install or a test: its configuration is a JSON file, and logins come from the environment.</summary>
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
        : this(
            (configuration ?? throw new ArgumentNullException(nameof(configuration))).VolumeRoot,
            configuration.ToCore(environment ?? throw new ArgumentNullException(nameof(environment)), out IReadOnlyList<(string CameraId, string Problem)> loginProblems),
            store,
            loggers,
            time,
            workingSet,
            options)
    {
        foreach ((string camera, string problem) in loginProblems)
        {
            HostLog.LoginUnavailable(_logger, camera, problem);
        }
    }

    /// <param name="volumeRoot">The recordings location; names the writing thread.</param>
    /// <param name="configuration">
    /// What to run at the start; <see cref="ApplyAsync"/> replaces it later. A camera in it that cannot
    /// be used is left out and named in the log and in <see cref="Cameras"/>, as <see cref="ApplyAsync"/> would refuse it.
    /// Its version is taken as it is, whatever it is: a core that starts has applied nothing before.
    /// A JSON file is version 1 (<see cref="HostConfiguration.ToCore"/>).
    /// </param>
    /// <param name="store">Where segments go.</param>
    /// <param name="loggers">The process's loggers.</param>
    /// <param name="time">The clock everything is timed by.</param>
    /// <param name="workingSet">Reads the process's working set in bytes, for the status line.</param>
    /// <param name="options">How long stopping may take; and, for tests, a stand-in for the RTSP session.</param>
    /// <exception cref="ArgumentException">The part of the configuration every camera shares cannot be used.</exception>
    public MediaCore(
        string volumeRoot,
        CoreConfiguration configuration,
        ISegmentStore store,
        ILoggerFactory loggers,
        TimeProvider time,
        Func<long>? workingSet = null,
        MediaCoreOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(volumeRoot);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(time);
        if (CoreRules.ProblemOf(configuration) is { } problem)
        {
            throw new ArgumentException(problem, nameof(configuration));
        }

        _logger = loggers.CreateLogger("Bullseye.Media.Host");
        _loggers = loggers;
        _store = store;
        _workingSet = workingSet ?? (static () => Environment.WorkingSet);
        _options = options ?? new MediaCoreOptions();
        if (_options.StopBudget <= TimeSpan.Zero || _options.StopBudget == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.StopBudget, "StopBudget must be a finite time greater than zero: a stop without a bound can outlast the container runtime's grace period.");
        }

        _time = time;
        StartedAt = time.GetUtcNow();
        DiskWrites = new DiskWriteTiming(time);
        _recordedStore = new TimedSegmentStore(store, DiskWrites);
        _eventFootage = _options.StartEventFootage ?? EventFootageSet.None;
        _dropped = new DroppedRanges(_options.StartDroppedEventFootage);
        _eventFootageKnown = _options.StartEventFootageKnown;
        _stopToken = _stopSignal.Token;
        Clock = new UnifiedClock(time);
        _writer = new VolumeWriter(volumeRoot, error => HostLog.WriterFault(_logger, error));

        // Before the first pipeline is made: every pipeline is handed the meter and, with an index, a sink of its own.
        // The scope tells this core's measurements from another's in the same process; a test has many.
        _meter = new Meter(new MeterOptions(MeterName) { Scope = this });
        if (_options.Index is { } index)
        {
            _upkeep = new IndexUpkeep(index, store, time, _logger, _meter, () => Clock.Now.ToUtc(), LaggiestTimeline);
            _feed = new IndexFeed(index, _logger, _meter, _upkeep.AskForReconcile, _upkeep.AskForCheck, time, _upkeep.Doubt);
            _reportsLeft = _meter.CreateCounter<long>("bullseye.index.reports_left", unit: "{recorder}", description: "Recorders whose last reports had not reached the segment index when the stop stopped waiting for them.");
        }

        // The first configuration is applied to a core that runs nothing, by the same rules as every later one.
        Plan plan = Plan.Make(configuration with { Cameras = [] }, [], EventsOnlySince.Stamp(CoreConfiguration.Empty, configuration, time.GetUtcNow(), NewestEnd), []);
        foreach (CameraRefusal refusal in plan.Refused)
        {
            HostLog.CameraRefused(_logger, refusal.CameraId, configuration.Version, refusal.Reason);
        }

        _configuration = plan.Effective;
        _refused = plan.Refused;
        _cameraVersions = plan.Effective.Cameras.ToDictionary(camera => camera.Id, _ => configuration.Version, StringComparer.Ordinal);
        RestoreCameras(_options.StartCameras);

        // Before the first pipeline too: every stream's write queue draws on the one, every live viewer on the other.
        LiveBudget = new LiveMemoryBudget(_options.LiveMemoryBytes);
        (long budgetBytes, WriteQueuePriority priority) = BudgetFor(plan.Effective);
        Budget = new WriteQueueBudget(budgetBytes, priority);
        _budgetSaid = (budgetBytes, priority);
        WarnOfASmallBudget(plan.Effective);
        foreach ((CoreCamera camera, CoreStream stream) in plan.Starting)
        {
            _streams.Add(Create(camera, stream, plan.Effective));
        }

        _applies = _meter.CreateCounter<long>("bullseye.core.applies", unit: "{configuration}", description: "Configurations handed to the media core, by what became of each: applied, superseded, older_version, unusable, failed or abandoned.");
        _applyDuration = _meter.CreateHistogram<double>("bullseye.core.apply.duration", unit: "s", description: "How long applying one configuration took.");
        _streamRestarts = _meter.CreateCounter<long>("bullseye.core.stream.restarts", unit: "{restart}", description: "Streams connected to again, by camera, stream and what changed.");
        _camerasRefused = _meter.CreateCounter<long>("bullseye.core.cameras.refused", unit: "{camera}", description: "Cameras of a configuration that were refused.");
        _meter.CreateObservableGauge("bullseye.core.streams", StreamsByState, unit: "{stream}", description: "Streams the media core runs, by state.");
        _meter.CreateObservableGauge("bullseye.core.applied.version", () => Configuration.Version, description: "The version of the configuration that runs.");
        _meter.CreateObservableGauge("bullseye.core.applies.pending", PendingApplies, unit: "{configuration}", description: "Configurations that wait to be applied: none or one, for only the newest is kept.");
        _camerasRefused.Add(plan.Refused.Count);
        MeasureWriteQueues();
        MeasureLive();

        string productVersion = RunJournalService.CurrentVersion();
        HostLog.Starting(_logger, productVersion, _streams.Count, plan.Effective.Cameras.Count, configuration.SegmentLength.TotalSeconds, volumeRoot);
        HostLog.WriteQueueBudget(_logger, budgetBytes, plan.Effective.SlowDiskPriority, priority);
    }

    /// <summary>
    /// The memory every stream's write queue shares (<c>storage.write_queue_budget_bytes</c>). Its <see cref="WriteQueueBudget.Priority"/>
    /// is the one in effect, which is <see cref="WriteQueuePriority.Equal"/> while no recorded stream of the class the setting protects
    /// exists (<see cref="WriteQueueBudget.PriorityFor"/>); the setting itself is <see cref="WriteQueue"/>'s <c>Configured</c>.
    /// Follows every configuration applied.
    /// </summary>
    public WriteQueueBudget Budget { get; }

    /// <summary>How long the recorders' writes to the recordings disk take, all streams together (<see cref="TimedSegmentStore"/>).</summary>
    public DiskWriteTiming DiskWrites { get; }

    /// <summary>The memory the live viewers of every stream of this core share, the previews' included (<see cref="MediaCoreOptions.LiveMemoryBytes"/>).</summary>
    public LiveMemoryBudget LiveBudget { get; }

    /// <summary>The largest frame a stream delivers (the RTSP driver's limit, <see cref="RtspStreamOptions.MaxFrameBytes"/>); a budget whose share for the class that gives way cannot hold one is a configuration problem.</summary>
    internal const long LargestFrameBytes = 8 * 1024 * 1024;

    /// <summary>
    /// The budget a configuration asks for: the setting, or 1/16 of the memory this process may use (a container's limit counts),
    /// at least 64 MiB; and the priority in effect for the streams it records.
    /// </summary>
    private static (long Bytes, WriteQueuePriority Priority) BudgetFor(CoreConfiguration configuration)
    {
        long bytes = configuration.WriteQueueBudgetBytes is > 0 and long set
            ? set
            : WriteQueueBudget.DefaultBytes(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        bool mainRecorded = configuration.Cameras.Any(camera => camera.Streams.Any(stream => stream.Role == StreamRole.Main && stream.Recorded));
        bool subRecorded = configuration.Cameras.Any(camera => camera.Streams.Any(stream => stream.Role == StreamRole.Sub && stream.Recorded));
        return (bytes, WriteQueueBudget.PriorityFor(configuration.SlowDiskPriority, mainRecorded, subRecorded));
    }

    /// <summary>A budget set so small that the stream which gives way could not queue its largest frame is taken as set, and said once per configuration.</summary>
    private void WarnOfASmallBudget(CoreConfiguration configuration)
    {
        long smallest = WriteQueueBudget.SmallestBytesFor(LargestFrameBytes);
        if (configuration.WriteQueueBudgetBytes is { } set && set < smallest)
        {
            Quietly(() => HostLog.WriteQueueBudgetSmall(_logger, set, smallest));
        }
    }

    /// <summary>
    /// Gives the budget what the configuration that now runs asks for. Called after the core lock, never inside it, and
    /// never throws: what it is handed was checked (<see cref="CoreRules"/>), and whatever a log sink throws stays here.
    /// Frames already queued stay counted: a budget made smaller refuses until the queues have drained below it.
    /// </summary>
    private void Rebudget(CoreConfiguration configuration, (long Bytes, WriteQueuePriority Priority) wanted)
    {
        try
        {
            Budget.Reconfigure(wanted.Bytes, wanted.Priority);
        }
#pragma warning disable CA1031 // The configuration was checked; a budget that cannot be given its setting keeps the one it has.
        catch (Exception)
#pragma warning restore CA1031
        {
            return;
        }

        bool changed;
        lock (_gate)
        {
            changed = _budgetSaid != wanted;
            _budgetSaid = wanted;
        }

        if (changed)
        {
            Quietly(() => HostLog.WriteQueueBudget(_logger, wanted.Bytes, configuration.SlowDiskPriority, wanted.Priority));
            WarnOfASmallBudget(configuration);
        }
    }

    /// <summary>The write-queue budget and what the streams' feeds hold of it, read now.</summary>
    public WriteQueueStatus WriteQueue()
    {
        WriteQueuePriority configured;
        List<RecordingFeed> feeds;
        lock (_gate)
        {
            configured = _configuration.SlowDiskPriority;
            feeds = [.. _streams.Concat(_draining).Select(running => running.Pipeline.Feed).Distinct()];
        }

        return new WriteQueueStatus(Budget.Snapshot(), configured, feeds.Sum(feed => feed.QueuedBytes), feeds.Count(feed => feed.SlowDisk.Dropping));
    }

    /// <summary>
    /// What every stream is doing right now, in the order of <see cref="Streams"/>. With <paramref name="transcodes"/>, each
    /// stream's live audio transcodes too, and its live audio listeners are those given its audio as it came: every
    /// transcode listens to the stream's audio hub once, and is not counted as a listener of it.
    /// </summary>
    public IReadOnlyList<StreamStatus> Status(AudioTranscodes? transcodes = null) =>
    [
        .. Streams.Select(stream =>
        {
            (string Codec, int Width, int Height)? picture = stream.Picture;
            RecorderCounters counters = stream.Recorder.Counters;
            (string Codec, AudioFormat? Format) audio = stream.Audio;
            AudioRecorderCounters audioCounters = stream.Recorder.AudioCounters;
            IReadOnlyList<AudioTranscodeStats> running = transcodes?.Stats(stream.CameraId, stream.Role, stream.AudioHub) ?? [];
            return new StreamStatus(
                stream.CameraId,
                stream.Role,
                stream.State,
                picture?.Codec,
                picture?.Width ?? 0,
                picture?.Height ?? 0,
                stream.Meter.Read(),
                stream.Reconnects,
                counters.FramesDropped + stream.Feed.FramesDropped,
                counters.StorageFailures,
                stream.StoppedReason)
            {
                SlowDisk = stream.Feed.SlowDisk,
                ClockCorrection = stream.ClockCorrection,
                FramesReceived = stream.FramesReceived,
                FramesWritten = counters.FramesWritten,
                ClockDriftMilliseconds = stream.Timelines.VideoDrift?.TotalMilliseconds,
                LastStall = stream.Recorder.LastStall,
                LiveViewers = stream.Hub.Viewers,
                LiveWaitingBytes = stream.Hub.MaxViewerWaitingBytes,
                LiveViewersTooSlow = stream.Hub.SlowViewersEnded,
                AudioCodec = audio.Codec,
                AudioSampleRate = audio.Format?.SampleRate ?? 0,
                AudioChannels = audio.Format?.Channels ?? 0,
                AudioFramesDropped = stream.Feed.AudioFramesDropped + audioCounters.FramesDropped + stream.AudioFramesFaulted,
                AudioFramesReceived = stream.AudioFramesReceived,
                AudioBitsPerSecond = stream.AudioMeter.Read().BitsPerSecond,
                AudioFramesFilled = audioCounters.FramesFilled,
                AudioRecorded = stream.Recorder.RecordsAudio,
                AudioListeners = Math.Max(0, stream.AudioHub.Listeners - running.Count),
                AudioTranscodes = running,
            };
        }),
    ];

    /// <summary>
    /// The measured bitrate of everything that is recorded now, added up: a day of footage costs this times 10,800 bytes.
    /// A stream that is not receiving, or whose newest frame is older than its silence timeout by the core's clock, adds
    /// nothing: its last measurement is not what it records now.
    /// </summary>
    public double RecordedBitsPerSecond()
    {
        long now = Clock.Now.Ticks;
        double sum = 0;
        foreach (StreamPipeline stream in Streams)
        {
            sum += RecordsNow(stream, now) ?? 0;
        }

        return sum;
    }

    /// <summary>
    /// The measured bitrate one stream records now, by the same rule as <see cref="RecordedBitsPerSecond"/>; null when it is not
    /// recorded, not receiving, stale, or not measured yet. The early retention estimate of a camera just added.
    /// </summary>
    public double? StreamBitsPerSecond(string cameraId, StreamRole role)
    {
        long now = Clock.Now.Ticks;
        foreach (StreamPipeline stream in Streams)
        {
            if (stream.Role == role && string.Equals(stream.CameraId, cameraId, StringComparison.Ordinal))
            {
                return RecordsNow(stream, now);
            }
        }

        return null;
    }

    private static double? RecordsNow(StreamPipeline stream, long now)
    {
        StreamMeasurement measured = stream.Meter.Read();
        long staleTicks = (long)(stream.SilenceTimeout.TotalSeconds * MediaTime.ClockRate);
        return stream.Recorded && stream.State == StreamState.Receiving && measured.LastFrame is { } last && now - last.Ticks <= staleTicks
            ? measured.BitsPerSecond
            : null;
    }

    /// <summary>Called under the lock as streams leave the set: what their feeds dropped and what their hubs counted stay in the measurements.</summary>
    private void Retire(IEnumerable<Running> leaving)
    {
        foreach (Running running in leaving)
        {
            StreamPipeline pipeline = running.Pipeline;
            (string, StreamRole) stream = (pipeline.CameraId, pipeline.Role);
            _retiredLive[stream] = _retiredLive.GetValueOrDefault(stream) + LiveCounts.Of(pipeline.Hub);
            SlowDiskState state = pipeline.Feed.SlowDisk;
            (string, StreamRole) key = (pipeline.CameraId, pipeline.Role);
            SlowDiskState before = _retired.GetValueOrDefault(key);
            _retired[key] = before with
            {
                Drops = before.Drops + state.Drops,
                DropsBegun = before.DropsBegun + state.DropsBegun,
                FramesDroppedSlowDisk = before.FramesDroppedSlowDisk + state.FramesDroppedSlowDisk,
                FramesDroppedTooLarge = before.FramesDroppedTooLarge + state.FramesDroppedTooLarge,
                FramesDroppedWriterStopped = before.FramesDroppedWriterStopped + state.FramesDroppedWriterStopped,
            };
        }
    }

    /// <summary>
    /// The write queues on the core's meter, all observed when read: nothing is measured on a receive thread. Counters of
    /// a stream that has left the set are kept, so a restarted stream's counts go on from where they were.
    /// </summary>
    private void MeasureWriteQueues()
    {
        _meter.CreateObservableGauge("bullseye.write_queue.budget", () => Budget.Snapshot().TotalBytes, unit: "By", description: "The memory every stream's write queue shares.");
        _meter.CreateObservableGauge(
            "bullseye.write_queue.used",
            () =>
            {
                WriteQueueUsage usage = Budget.Snapshot();
                return new[]
                {
                    new Measurement<long>(usage.MainBytes, new KeyValuePair<string, object?>("stream", "main")),
                    new Measurement<long>(usage.SubBytes, new KeyValuePair<string, object?>("stream", "sub")),
                };
            },
            unit: "By",
            description: "Bytes of frames queued for the writing thread, by class of stream.");
        _meter.CreateObservableCounter("bullseye.write_queue.double_releases", () => Budget.Snapshot().DoubleReleases, unit: "{release}", description: "Frames whose bytes were given back to the budget a second time; anything but zero is a bug.");
        _meter.CreateObservableGauge(
            "bullseye.write_queue.queued",
            () => Streams.Select(stream => new Measurement<long>(stream.Feed.QueuedBytes, Tags(stream.CameraId, stream.Role))),
            unit: "By",
            description: "Bytes of frames each stream has queued for the writing thread.");
        _meter.CreateObservableGauge(
            "bullseye.write_queue.dropping",
            () => Streams.Select(stream => new Measurement<int>(stream.Feed.SlowDisk.Dropping ? 1 : 0, Tags(stream.CameraId, stream.Role))),
            unit: "{stream}",
            description: "1 while a stream drops its frames because the write queues are full (the disk is too slow), until a keyframe fits.");
        _meter.CreateObservableCounter(
            "bullseye.write_queue.drops",
            () => SlowDiskByStream().Select(pair => new Measurement<long>(pair.Value.DropsBegun, Tags(pair.Key.CameraId, pair.Key.Role))),
            unit: "{drop}",
            description: "Stretches of whole groups of pictures a stream dropped because the write queues were full, the one in progress included.");
        _meter.CreateObservableCounter(
            "bullseye.write_queue.frames_dropped",
            () => SlowDiskByStream().SelectMany(pair => new[]
            {
                new Measurement<long>(pair.Value.FramesDroppedSlowDisk, Tags(pair.Key.CameraId, pair.Key.Role, "disk_too_slow")),
                new Measurement<long>(pair.Value.FramesDroppedTooLarge, Tags(pair.Key.CameraId, pair.Key.Role, "budget_too_small")),
                new Measurement<long>(pair.Value.FramesDroppedWriterStopped, Tags(pair.Key.CameraId, pair.Key.Role, "writer_stopped")),
            }),
            unit: "{frame}",
            description: "Frames a stream dropped before they reached its recorder, by cause: disk_too_slow (the write queues were full), budget_too_small (a frame larger than the budget can hold), writer_stopped.");
        _meter.CreateObservableCounter(
            "bullseye.recorder.audio.dropped",
            () => Streams.Select(stream => new Measurement<long>(stream.Feed.AudioFramesDropped + stream.Recorder.AudioCounters.FramesDropped, Tags(stream.CameraId, stream.Role))),
            unit: "{frame}",
            description: "Audio frames a recorded stream received and wrote to no file: refused by the write queues, which give audio up before any video, dropped with a dropped group of pictures, or refused by the audio writer. The holes they leave in written video are filled with silence.");
    }

    /// <summary>
    /// The live hubs on the core's meter, observed when read: viewers now, and what turned viewers away or ended them,
    /// streams that left the set included, so a restarted stream's counts go on. Previews are not measured: their ids are
    /// not cameras'.
    /// </summary>
    private void MeasureLive()
    {
        _meter.CreateObservableGauge("bullseye.live.memory.budget", () => LiveBudget.TotalBytes, unit: "By", description: "The memory every live viewer shares for frames offered to it and not yet taken.");
        _meter.CreateObservableGauge("bullseye.live.memory.used", () => LiveBudget.UsedBytes, unit: "By", description: "Bytes of frames offered to live viewers and not yet taken, counted once per viewer.");
        _meter.CreateObservableGauge(
            "bullseye.live.viewers",
            () => Streams.Select(stream => new Measurement<int>(stream.Hub.Viewers, Tags(stream.CameraId, stream.Role))),
            unit: "{viewer}",
            description: "Live viewers each stream gives frames to.");
        Observe("bullseye.live.viewers_refused", "{viewer}", "Viewers turned away because every place of the stream was taken.", counts => counts.ViewersRefused);
        Observe("bullseye.live.slow_viewers_ended", "{viewer}", "Viewers ended because they did not take their frames fast enough, at their own cap or the shared budget.", counts => counts.SlowViewersEnded);
        Observe("bullseye.live.viewers_ended_for_memory", "{viewer}", "Of the slow viewers ended, those whose frame did not fit in the budget all viewers share.", counts => counts.EndedForMemory);
        Observe("bullseye.live.breaks", "{break}", "Times a stream's frames stopped joining up inside a session, each ending every viewer of it.", counts => counts.Breaks);
        Observe("bullseye.live.faults", "{frame}", "Frames that failed in a live hub in a way nobody foresaw; the stream went on.", counts => counts.Faults);

        void Observe(string name, string unit, string description, Func<LiveCounts, long> read) => _meter.CreateObservableCounter(
            name,
            () => LiveByStream().Select(pair => new Measurement<long>(read(pair.Value), Tags(pair.Key.CameraId, pair.Key.Role))),
            unit: unit,
            description: description);
    }

    private Dictionary<(string CameraId, StreamRole Role), LiveCounts> LiveByStream()
    {
        List<StreamPipeline> running;
        Dictionary<(string CameraId, StreamRole Role), LiveCounts> totals;
        lock (_gate)
        {
            running = [.. _streams.Select(stream => stream.Pipeline)];
            totals = new Dictionary<(string CameraId, StreamRole Role), LiveCounts>(_retiredLive);
        }

        foreach (StreamPipeline pipeline in running)
        {
            (string, StreamRole) key = (pipeline.CameraId, pipeline.Role);
            totals[key] = totals.GetValueOrDefault(key) + LiveCounts.Of(pipeline.Hub);
        }

        return totals;
    }

    /// <summary>What a stream's live hub counted.</summary>
    private readonly record struct LiveCounts(long ViewersRefused, long SlowViewersEnded, long EndedForMemory, long Breaks, long Faults)
    {
        public static LiveCounts Of(LiveHub hub) => new(hub.ViewersRefused, hub.SlowViewersEnded, hub.ViewersEndedForMemory, hub.Breaks, hub.Faults);

        public static LiveCounts operator +(LiveCounts a, LiveCounts b) =>
            new(a.ViewersRefused + b.ViewersRefused, a.SlowViewersEnded + b.SlowViewersEnded, a.EndedForMemory + b.EndedForMemory, a.Breaks + b.Breaks, a.Faults + b.Faults);
    }

    /// <summary>What every stream's feed has dropped, those that left the set included, by camera and stream.</summary>
    private Dictionary<(string CameraId, StreamRole Role), SlowDiskState> SlowDiskByStream()
    {
        List<StreamPipeline> running;
        Dictionary<(string CameraId, StreamRole Role), SlowDiskState> totals;
        lock (_gate)
        {
            running = [.. _streams.Select(stream => stream.Pipeline)];
            totals = new Dictionary<(string CameraId, StreamRole Role), SlowDiskState>(_retired);
        }

        foreach (StreamPipeline pipeline in running)
        {
            SlowDiskState state = pipeline.Feed.SlowDisk;
            SlowDiskState before = totals.GetValueOrDefault((pipeline.CameraId, pipeline.Role));
            totals[(pipeline.CameraId, pipeline.Role)] = state with
            {
                Drops = before.Drops + state.Drops,
                DropsBegun = before.DropsBegun + state.DropsBegun,
                FramesDroppedSlowDisk = before.FramesDroppedSlowDisk + state.FramesDroppedSlowDisk,
                FramesDroppedTooLarge = before.FramesDroppedTooLarge + state.FramesDroppedTooLarge,
                FramesDroppedWriterStopped = before.FramesDroppedWriterStopped + state.FramesDroppedWriterStopped,
            };
        }

        return totals;
    }

    /// <summary>The camera id is the control plane's own, checked against the rule for ids; nothing a camera said is a tag.</summary>
    private static KeyValuePair<string, object?>[] Tags(string cameraId, StreamRole role, string? cause = null) => cause is null
        ? [new("camera", cameraId), new("stream", role == StreamRole.Main ? "main" : "sub")]
        : [new("camera", cameraId), new("stream", role == StreamRole.Main ? "main" : "sub"), new("cause", cause)];

    /// <summary>The index of the volume every segment is reported to (<see cref="MediaCoreOptions.Index"/>); null when none is kept.</summary>
    public SegmentIndex? Index => _options.Index;

    /// <summary>True while the index's reconcile with the files fails, or cannot list the whole volume: the index then does not account for everything on it.</summary>
    public bool IndexReconcileFailing => _upkeep?.ReconcileFailing ?? false;

    /// <summary>
    /// Segment events that feed <paramref name="index"/> the reports of ONE recorder, and never throw: a report the
    /// index refuses or throws on costs a Warning line (once per cause) and nothing else, for the files, from which
    /// the index is read back, are written all the same. They also make good a close or an open that the recorder
    /// left out while the index was behind (see <see cref="StreamRecorder.ReportsLost"/>), which is why one recorder
    /// has its own; the media core makes one for each of its pipelines. The events are delivered on a pool thread.
    /// </summary>
    public static SegmentEvents IndexEvents(SegmentIndex index, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(logger);
        return new IndexFeed(index, logger).NewSink().Events;
    }

    /// <summary>When this core was made: once per process, so a reader of the status can tell a core that was started again.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>
    /// The footage of counted events retention keeps, as the control plane sent it last (or as it was saved, at the start):
    /// read at each retention pass, never captured, so a set sent now applies to the next pass.
    /// </summary>
    public EventFootageSet EventFootage => Volatile.Read(ref _eventFootage);

    /// <summary>Replaces the event footage set whole (<see cref="EventFootage"/>).</summary>
    public void HoldEventFootage(EventFootageSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        lock (_replacedGate)
        {
            // The ranges that leave the set still keep the footage of Events-only cameras for their longest hold window (RetainedEvents).
            DateTimeOffset now = _time.GetUtcNow();
            CoreConfiguration configuration = Volatile.Read(ref _configuration);
            HashSet<string> holding = Holding(configuration);
            _dropped.Replaced(Volatile.Read(ref _eventFootage).Events, set.Events, holding.Contains, now, now + LongestHold(configuration));
            Volatile.Write(ref _eventFootage, set);
        }

        _eventFootageKnown = true;
    }

    /// <summary>
    /// The kept events retention reads (<see cref="RetentionMarks.Events"/>): the set that runs and, for the cameras in Events only, the
    /// ranges that left it less than their longest hold window ago (<see cref="DroppedRanges"/>). A range that leaves the set (one that
    /// shrank or came empty, as one sent just after the control plane started might) so goes on keeping that footage until a whole hold
    /// window has passed without it, and only then can the cut follow. For every other camera the set that runs is all there is. The list
    /// is made again only when the set or the held ranges change.
    /// </summary>
    public IReadOnlyList<Bullseye.Media.Retention.RecordedEvent> RetainedEvents()
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_replacedGate)
        {
            EventFootageSet current = Volatile.Read(ref _eventFootage);
            IReadOnlyList<Bullseye.Media.Retention.RecordedEvent> dropped = _dropped.Live(now);
            if (dropped.Count == 0)
            {
                return current.Events;
            }

            if (!ReferenceEquals(_retained.Set, current) || !ReferenceEquals(_retained.Dropped, dropped))
            {
                _retained = (current, dropped, [.. current.Events, .. dropped]);
            }

            return _retained.Events;
        }
    }

    /// <summary>What is held of the ranges that left the set, for saving beside it (<see cref="EventFootageFile"/>).</summary>
    public IReadOnlyList<DroppedRange> DroppedEventFootage()
    {
        lock (_replacedGate)
        {
            return _dropped.Snapshot();
        }
    }

    private static HashSet<string> Holding(CoreConfiguration configuration) =>
        [.. configuration.Cameras.Where(camera => camera.Retention.EventsOnlyHold is not null).Select(camera => camera.Id)];

    private static TimeSpan LongestHold(CoreConfiguration configuration) =>
        configuration.Cameras.Select(camera => camera.Retention.EventsOnlyHold ?? TimeSpan.Zero).DefaultIfEmpty(TimeSpan.Zero).Max();

    /// <summary>The end of the newest footage of a camera the index knows of, the segment being written included; null when it has none or there is no index.</summary>
    private DateTimeOffset? NewestEnd(string cameraId)
    {
        try
        {
            return _options.Index?.Extent(cameraId).Select(extent => (DateTimeOffset?)extent.Newest).Max();
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // Unread, the clock alone says when the switch was.
            return null;
        }
    }

    /// <summary>
    /// Whether <see cref="EventFootage"/> is the control plane's set: one was sent since the start, or a saved one was read at it. Until then
    /// retention cuts nothing at the hold window of Events only (<see cref="RetentionMarks.EventsKnown"/>).
    /// </summary>
    public bool EventFootageKnown => _eventFootageKnown;

    /// <summary>
    /// The cameras that have offered Digest, one record for every session the core opens (recording, preview, probe and talk), so a camera
    /// that offered Digest to one is never answered with Basic by another.
    /// </summary>
    public DigestOffers DigestOffers { get; } = new();

    /// <summary>
    /// What a pipeline is made with, as the core makes its own (the store, the writing thread, the clock, the budget, the
    /// segment length and GOP cache of the configuration that runs when it is asked), without the core's index sink: for
    /// pipelines that are never recorded, such as the wizard's previews, so they receive and measure as the core's do.
    /// </summary>
    public Func<StreamPipelineServices> Services => () => NewServices(Configuration, events: null);

    /// <summary>The process-wide clock every stream's timeline is anchored to.</summary>
    public UnifiedClock Clock { get; }

    /// <summary>The one thread that writes to the volume. Whatever else changes the volume posts its work here.</summary>
    public VolumeWriter Writer => _writer;

    /// <summary>The core's meter (<see cref="MeterName"/>, scoped to this core), for what works beside it, such as retention, to measure on.</summary>
    internal Meter Meter => _meter;

    /// <summary>
    /// The configuration that runs now: the last one applied, with every camera that was refused
    /// replaced by what ran for it before, or left out when nothing did. Its version is that of the
    /// last one applied; <see cref="Cameras"/> says which cameras run something older than that.
    /// </summary>
    public CoreConfiguration Configuration
    {
        get
        {
            lock (_gate)
            {
                return _configuration;
            }
        }
    }

    /// <summary>
    /// Every camera of the configuration last applied, by id: the version of the configuration its
    /// running settings were taken from, and, for one that was refused, why. A refused camera
    /// either runs an earlier configuration or, when it never had a usable one, nothing.
    /// </summary>
    public IReadOnlyList<AppliedCamera> Cameras
    {
        get
        {
            lock (_gate)
            {
                return CamerasLocked();
            }
        }
    }

    /// <summary>
    /// The configuration that runs and what each of its cameras runs, read together under the core's lock: what the
    /// saved configuration is to hold, so that a core started from it reports the same.
    /// </summary>
    public (CoreConfiguration Configuration, IReadOnlyList<AppliedCamera> Cameras) Snapshot()
    {
        lock (_gate)
        {
            return (_configuration, CamerasLocked());
        }
    }

    /// <summary>
    /// Takes over what a saved configuration said of its cameras (<see cref="MediaCoreOptions.StartCameras"/>): the version
    /// each one's settings came from, and why one was kept or refused. Only for cameras that the start configuration has, and
    /// refusals of cameras that run nothing. Called from the constructor.
    /// </summary>
    private void RestoreCameras(IReadOnlyList<AppliedCamera>? cameras)
    {
        if (cameras is null)
        {
            return;
        }

        var refused = new List<CameraRefusal>(_refused);
        var kept = new List<CameraRefusal>();
        foreach (AppliedCamera camera in cameras)
        {
            if (_cameraVersions.ContainsKey(camera.CameraId))
            {
                if (camera.RunsVersion is { } runs && runs <= _configuration.Version)
                {
                    _cameraVersions[camera.CameraId] = runs;
                }

                if (camera.RefusedReason is { } reason && !refused.Exists(refusal => refusal.CameraId == camera.CameraId))
                {
                    kept.Add(new CameraRefusal(camera.CameraId, reason));
                }
            }
            else if (camera.RunsVersion is null && camera.RefusedReason is { } reason && !refused.Exists(refusal => refusal.CameraId == camera.CameraId))
            {
                refused.Add(new CameraRefusal(camera.CameraId, reason));
            }
        }

        _refused = refused;
        _kept = kept;
    }

    /// <summary>Called under the lock.</summary>
    private List<AppliedCamera> CamerasLocked()
    {
        var cameras = new List<AppliedCamera>();
        foreach (CoreCamera camera in _configuration.Cameras)
        {
            string? reason = _refused.Concat(_kept).FirstOrDefault(refusal => string.Equals(refusal.CameraId, camera.Id, StringComparison.Ordinal))?.Reason;
            cameras.Add(new AppliedCamera(camera.Id, _cameraVersions[camera.Id], reason));
        }

        cameras.AddRange(_refused
            .Where(refusal => !_cameraVersions.ContainsKey(refusal.CameraId))
            .Select(refusal => new AppliedCamera(refusal.CameraId, null, refusal.Reason)));
        cameras.Sort(static (a, b) => string.CompareOrdinal(a.CameraId, b.CameraId));
        return cameras;
    }

    /// <summary>Where the recorders' reports go; null without an index. For tests that stand in for a report the index refused.</summary>
    internal IndexFeed? Feed => _feed;

    /// <summary>How far the video timeline furthest behind the box's clock is behind it now (its drift, as the status shows it); zero when none is.</summary>
    private TimeSpan LaggiestTimeline()
    {
        TimeSpan lag = TimeSpan.Zero;
        foreach (StreamPipeline stream in Streams)
        {
            if (stream.Timelines.VideoDrift is { } drift && -drift > lag)
            {
                lag = -drift;
            }
        }

        return lag;
    }

    /// <summary>The streams that run now, by camera id and then main before sub. A removed stream is not in it; after the stop, the last set stays.</summary>
    public IReadOnlyList<StreamPipeline> Streams
    {
        get
        {
            lock (_gate)
            {
                return [.. _streams.Select(running => running.Pipeline)];
            }
        }
    }

    /// <summary>
    /// Null until the core has stopped; then whether it stopped in order: every receiver ended and the
    /// writing thread finished everything queued. The process's exit code says the same.
    /// </summary>
    public bool? StoppedCleanly => Volatile.Read(ref _stopping) is { IsCompletedSuccessfully: true } stopping ? stopping.Result : null;

    /// <summary>Starts every stream. Returns at once; streams connect, fail and reconnect on their own.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started)
            {
                throw new InvalidOperationException("The media core was already started.");
            }

            _started = true;
            if (_stopping is not null)
            {
                return;
            }

            foreach (Running running in _streams)
            {
                Run(running);
            }

            // Recording first; the check and the reconcile of the index run beside it and hold none of it up.
            _upkeep?.Start();
        }
    }

    /// <summary>
    /// Makes the core run <paramref name="desired"/>, changing as little as that takes:
    /// <list type="bullet">
    /// <item>a stream that is new is started; one that is gone is stopped, and its segment completed;</item>
    /// <item>a stream whose address changed is connected to again, alone; a camera whose login changed has each of its streams connected to again;</item>
    /// <item>a silence timeout, and whether a stream is recorded, change on the session that runs; the segment length
    /// applies to every recorder at its next keyframe (a shorter length ends the open segment there, cleanly); retention and the other settings touch no stream;</item>
    /// <item>every other stream is not touched: it keeps its session, its GOP cache and its open segment.</item>
    /// </list>
    /// A camera that cannot be used (see <see cref="ApplyResult.Refused"/>) is refused alone: what ran for it
    /// before runs on, and the rest of the configuration is applied.
    /// <para>
    /// One configuration is applied at a time, from start to end. Of those asked for while one is being applied,
    /// only the newest is kept: it replaces one that waits, whose caller is answered, once the newest has been
    /// applied, with that result marked <see cref="ApplyOutcome.Superseded"/>. A configuration whose version is
    /// lower than the one that runs, is being applied or waits is not applied (<see cref="ApplyOutcome.OlderVersion"/>);
    /// one with the same version is compared like any other, and changes nothing when it says the same.
    /// </para>
    /// <para>
    /// When the task completes with <see cref="ApplyOutcome.Applied"/>, the configuration runs: the receivers of
    /// stopped streams have ended (or were given up on after <see cref="MediaCoreOptions.ReceiverStopTimeout"/>)
    /// and their segments are completed on disk (unless the writing thread did not get to it within
    /// <see cref="MediaCoreOptions.WriterStopTimeout"/>, which is logged); the two waits together never take
    /// more than <see cref="MediaCoreOptions.StopBudget"/>. A stream that was started may still be connecting:
    /// a camera that cannot be reached is tried again and again, as at any other time, and does not fail the call.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">The part of the configuration every camera shares cannot be used. Nothing was changed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The core was not started, or was stopped before this configuration's turn came or while it was
    /// being applied. The configuration does not run; <see cref="Configuration"/> says what did last.
    /// </exception>
    public Task<ApplyResult> ApplyAsync(CoreConfiguration desired) => ApplyAsync(desired, []);

    /// <summary>
    /// As <see cref="ApplyAsync(CoreConfiguration)"/>, with cameras that this apply is not to change, each with its reason:
    /// one the control plane asked to keep as it runs (<see cref="CameraHold.Refused"/> false: <c>kept_cameras</c>), and one
    /// it sent and that could not be read (true). Each is worked out with the apply, under the core's lock, like a camera of
    /// <paramref name="desired"/> that is refused: what runs for it stays as it is, with the version it was taken from, and
    /// <see cref="Cameras"/> gives the reason; a kept camera that runs nothing stays absent. A hold for an id that
    /// <paramref name="desired"/> also lists refuses that camera as listed twice. Only a refused hold is in
    /// <see cref="ApplyResult.Refused"/>.
    /// </summary>
    public Task<ApplyResult> ApplyAsync(CoreConfiguration desired, IReadOnlyList<CameraHold> holds)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(holds);
        if (CoreRules.ProblemOf(desired) is { } problem)
        {
            Count("unusable", 1);
            throw new ArgumentException(problem, nameof(desired));
        }

        var done = new TaskCompletionSource<ApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ApplyResult? older = null;
        long newest;
        lock (_gate)
        {
            if (!_started || _stopping is not null)
            {
                return Task.FromException<ApplyResult>(NotRunning());
            }

            newest = Math.Max(_configuration.Version, Math.Max(_applyingVersion ?? long.MinValue, _pendingApply?.Desired.Version ?? long.MinValue));
            if (desired.Version < newest)
            {
                older = new ApplyResult(0, 0, 0) { Outcome = ApplyOutcome.OlderVersion, Version = _configuration.Version, Refused = _refused };
            }
            else
            {
                // The one that waited, if one did, is not applied: its callers are answered with this one's result.
                List<TaskCompletionSource<ApplyResult>> waiters = _pendingApply?.Waiters ?? [];
                waiters.Add(done);
                _pendingApply = new PendingApply(desired, [.. holds], waiters);
                Work();
            }
        }

        if (older is { } result)
        {
            // The version it lost to: the one that runs, or a newer one that is on its way.
            Quietly(() =>
            {
                Count("older_version", 1);
                HostLog.OlderVersion(_logger, desired.Version, newest);
            });
            return Task.FromResult(result);
        }

        return done.Task;
    }

    /// <summary>
    /// Connects again to every stream of <paramref name="cameraId"/> that has stopped for good, as a
    /// stream does when the camera rejects its login, without any change to the configuration.
    /// Nothing does this by itself: a rejected login that is repeated locks camera accounts, so it is
    /// tried again only when somebody asks. Returns how many streams were started again; 0 for a
    /// camera that is not configured or whose streams all run. Takes its turn with the configurations being applied.
    /// </summary>
    /// <exception cref="InvalidOperationException">The core was not started, or was stopped before the retry's turn came.</exception>
    public Task<int> RetryAsync(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (!_started || _stopping is not null)
            {
                return Task.FromException<int>(NotRunning());
            }

            _pendingRetries.Add((cameraId, done));
            Work();
        }

        return done.Task;
    }

    private static InvalidOperationException NotRunning() => new("The media core is not running; the configuration was not applied.");

    /// <summary>Has the worker run, if it does not already. Called under the lock.</summary>
    private void Work()
    {
        if (!_working)
        {
            _working = true;
            _worker = Task.Run(WorkAsync);
        }
    }

    /// <summary>The one place the set of streams is changed from while the core runs. Never throws.</summary>
    private async Task WorkAsync()
    {
        while (true)
        {
            PendingApply? apply;
            List<(string CameraId, TaskCompletionSource<int> Done)> retries;
            lock (_gate)
            {
                apply = _pendingApply;
                retries = _pendingRetries;
                _pendingApply = null;
                _pendingRetries = [];
                _applyingVersion = apply?.Desired.Version;
                _takenApply = apply;
                _takenRetries = retries;
                if (apply is null && retries.Count == 0)
                {
                    _working = false;
                    return;
                }
            }

            if (apply is not null)
            {
                await ApplyAndAnswerAsync(apply).ConfigureAwait(false);
                lock (_gate)
                {
                    _applyingVersion = null;
                    _takenApply = null;
                }
            }

            foreach ((string cameraId, TaskCompletionSource<int> done) in retries)
            {
                try
                {
                    done.TrySetResult(RetryOne(cameraId));
                }
#pragma warning disable CA1031 // Whatever it is belongs to the caller of this retry; the worker goes on to the next piece of work.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    done.TrySetException(error is OperationCanceledException ? NotRunning() : error);
                }
            }

            lock (_gate)
            {
                _takenRetries = [];
            }
        }
    }

    /// <summary>Applies one configuration and answers everyone who waits for it. Never throws.</summary>
    private async Task ApplyAndAnswerAsync(PendingApply apply)
    {
        long begun = _time.GetTimestamp();
        int superseded = apply.Waiters.Count - 1;
        ApplyResult result = default;
        Exception? failure = null;
        try
        {
            result = await ApplyOneAsync(apply.Desired, apply.Holds).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Whatever it is belongs to the callers of this apply; the worker goes on to the next piece of work.
        catch (Exception error)
#pragma warning restore CA1031
        {
            failure = error;
        }

        ApplyResult? applied;
        lock (_gate)
        {
            applied = apply.Applied;
        }

        if (failure is not null && applied is { } tookEffect)
        {
            // Whatever came after the swap, the configuration runs, and that is the answer.
            failure = null;
            result = tookEffect;
        }

        // The callers are answered first: nothing that is only said about the apply can keep the answer from them.
        bool abandoned = failure is OperationCanceledException && _stopToken.IsCancellationRequested;
        if (failure is null)
        {
            Answer(apply, result);
        }
        else
        {
            foreach (TaskCompletionSource<ApplyResult> waiter in apply.Waiters)
            {
                waiter.TrySetException(abandoned ? NotRunning() : failure);
            }
        }

        Quietly(() =>
        {
            if (failure is null)
            {
                _applyDuration.Record(_time.GetElapsedTime(begun).TotalSeconds);
                Count("applied", 1);
                Count("superseded", superseded);
                HostLog.Applied(_logger, apply.Desired.Version, result.Started, result.Stopped, result.Restarted, result.Adjusted, result.Refused.Count);
            }
            else if (abandoned)
            {
                Count("abandoned", apply.Waiters.Count);
                HostLog.ApplyAbandoned(_logger, apply.Desired.Version);
            }
            else
            {
                Count("failed", apply.Waiters.Count);
                HostLog.ApplyFailed(_logger, failure, apply.Desired.Version);
            }
        });
    }

    /// <summary>
    /// Answers everyone who waits for an apply that took effect: the caller who asked for it last with its result,
    /// the callers of the ones it replaced with the same result marked superseded.
    /// </summary>
    private static void Answer(PendingApply apply, ApplyResult result)
    {
        int last = apply.Waiters.Count - 1;
        for (int i = 0; i < apply.Waiters.Count; i++)
        {
            apply.Waiters[i].TrySetResult(i == last ? result : result with { Outcome = ApplyOutcome.Superseded });
        }
    }

    /// <summary>Lets go of pipelines made for an apply or a retry that did not happen; they never ran.</summary>
    private static void CloseUnused(List<Running> made)
    {
        foreach (Running running in made)
        {
            running.Pipeline.Close();
        }
    }

    private void Count(string outcome, int configurations) => _applies.Add(configurations, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>
    /// Says something about work that is done: a log line, a measurement. Whatever a log sink or a
    /// listener throws stays here, so it can neither undo what took effect nor end the worker.
    /// </summary>
    private static void Quietly(Action say)
    {
        try
        {
            say();
        }
#pragma warning disable CA1031 // See the summary: there is nobody to tell that telling failed.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private async Task<ApplyResult> ApplyOneAsync(CoreConfiguration desired, IReadOnlyList<CameraHold> holds)
    {
        CancellationToken stopping = _stopToken;
        Plan plan;
        long runningVersion;

        // When a camera became Events only is the core's to record, at the apply that turns its hold on. Read before the lock: the
        // index is asked for the newest footage of a camera that turns it on, and only this worker changes what runs.
        desired = EventsOnlySince.Stamp(Volatile.Read(ref _configuration), desired, _time.GetUtcNow(), NewestEnd);
        lock (_gate)
        {
            stopping.ThrowIfCancellationRequested();
            plan = Plan.Make(_configuration, _streams, desired, holds);
            runningVersion = _configuration.Version;
        }

        // Made before anything is stopped: should one fail to be made, nothing has been changed yet.
        var starting = new List<Running>();
        List<Running> leaving = [.. plan.Leaving.Select(pair => pair.Running)];
        var adjusted = new List<(StreamPipeline Pipeline, CoreStream Stream, string Change)>();
        bool posted = leaving.Count > 0;
        bool segmentLengthChanged = false;
        long begun;
        Dictionary<string, long> versions;
        try
        {
            foreach ((CoreCamera camera, CoreStream stream) in plan.Starting)
            {
                starting.Add(Create(camera, stream, plan.Effective));
            }

            // Worked out before anything is changed, so that nothing at the swap below can fail. Only this worker
            // writes the versions, so they are the same when the swap comes.
            var refusedIds = plan.Refused.Concat(plan.KeptAsItRuns).Select(refusal => refusal.CameraId).ToHashSet(StringComparer.Ordinal);
            lock (_gate)
            {
                versions = plan.Effective.Cameras.ToDictionary(
                    camera => camera.Id,
                    camera => refusedIds.Contains(camera.Id) ? _cameraVersions[camera.Id] : desired.Version,
                    StringComparer.Ordinal);
            }

            foreach (CameraRefusal refusal in plan.Refused)
            {
                HostLog.CameraRefused(_logger, refusal.CameraId, desired.Version, refusal.Reason);
            }

            foreach (CameraRefusal kept in plan.KeptAsItRuns)
            {
                HostLog.CameraKept(_logger, kept.CameraId, desired.Version, kept.Reason);
            }

            foreach ((Running running, string? change) in plan.Leaving)
            {
                if (change is null)
                {
                    HostLog.StreamRemoved(_logger, running.Pipeline.CameraId, running.Pipeline.StreamName);
                }
                else
                {
                    HostLog.StreamRestarting(_logger, running.Pipeline.CameraId, running.Pipeline.StreamName, change);
                }
            }

            // The only long wait, and no lock is held for it: the streams that stay go on as they are.
            // Stopping streams here is held to the same budget as stopping them all: the receivers first, the writer with what is left.
            begun = _time.GetTimestamp();
            await EndReceiversAsync(leaving, Min(_options.ReceiverStopTimeout, _options.StopBudget), stopping).ConfigureAwait(false);
        }
        catch
        {
            // Not applied, whatever the reason. The pipelines made for it were never run; they are let go of here,
            // so that nothing a pipeline takes when it is made outlives an apply that did not happen.
            CloseUnused(starting);
            throw;
        }

        // The swap. Nothing in it can fail, and it is not inside the catch above: a pipeline that it has put in the set runs,
        // and nothing may close it as one of an apply that did not happen.
        ApplyResult result;
        bool stopBegan;
        (long Bytes, WriteQueuePriority Priority) budget = default;
        lock (_gate)
        {
            // A stop that began in the meantime has taken its list of streams and owns every one of them:
            // nothing is added to the set behind its back, however late this apply gets here.
            stopBegan = stopping.IsCancellationRequested;
            if (!stopBegan)
            {
                _streams.RemoveAll(leaving.Contains);
                _draining.AddRange(leaving);
                Retire(leaving);

                // Worked out with the swap, from what runs once it is done; a stream's Recorded can change without a
                // new session, so the priority in effect is worked out again at every apply. Given to the budget after the lock.
                budget = BudgetFor(plan.Effective);
                foreach ((Running running, CoreCamera camera, CoreStream stream) in plan.Kept)
                {
                    if (ChangeOnSession(running.Stream, stream) is { } change)
                    {
                        adjusted.Add((running.Pipeline, stream, change));
                    }

                    running.Camera = camera;
                    running.Stream = stream;
                }

                if (plan.Effective.SegmentLength != _configuration.SegmentLength)
                {
                    TimeSpan length = plan.Effective.SegmentLength;
                    segmentLengthChanged = true;
                    foreach ((Running running, _, _) in plan.Kept)
                    {
                        // The recorder belongs to the writing thread; so does this change to it: the post orders
                        // it against the frames already queued, which are cut by the length they were queued under.
                        StreamRecorder recorder = running.Pipeline.Recorder;
                        _writer.Post(() => recorder.SegmentLength = length);
                        posted = true;
                    }
                }

                foreach (Running added in starting)
                {
                    _streams.Add(added);
                    Run(added);
                }

                SortStreams();
                _cameraVersions = versions;
                _refused = plan.Refused;
                _kept = plan.KeptAsItRuns;
                _configuration = plan.Effective;
            }

            result = new ApplyResult(plan.Starting.Count - plan.Restarted, plan.Leaving.Count - plan.Restarted, plan.Restarted)
            {
                Adjusted = adjusted.Count,
                Refused = plan.Refused,
                Version = desired.Version,
            };
            if (!stopBegan && _takenApply is { } taken && ReferenceEquals(taken.Desired, desired))
            {
                // It has taken effect: a stop that gives up on this worker from here on answers its callers with this.
                taken.Applied = result;
            }
        }

        if (stopBegan)
        {
            CloseUnused(starting);
            throw new OperationCanceledException(stopping);
        }

        // From here on the configuration runs. What follows cannot fail the apply.
        // The budget first, before anything waits for a writer that may be the slow part: a smaller budget, or a priority that
        // now protects a sub stream recorded from now on, holds from the next frame. Rebudget never throws.
        Rebudget(plan.Effective, budget);

        // Outside the core lock: a pipeline's own lock may be held by its receive thread while that writes a log line.
        // Only this worker adjusts, and adjusting a pipeline that has closed meanwhile does nothing.
        foreach ((StreamPipeline pipeline, CoreStream stream, _) in adjusted)
        {
            pipeline.Adjust(stream);
            posted = true;
        }

        Quietly(() =>
        {
            foreach ((StreamPipeline pipeline, _, string change) in adjusted)
            {
                HostLog.StreamAdjusted(_logger, pipeline.CameraId, pipeline.StreamName, change);
            }

            foreach ((Running running, string? change) in plan.Leaving)
            {
                if (change is not null)
                {
                    CountRestart(running.Pipeline, change);
                }
            }

            _camerasRefused.Add(plan.Refused.Count);
            bool changed = result.Started + result.Stopped + result.Restarted + result.Adjusted > 0 || segmentLengthChanged;
            if (desired.Version == runningVersion && changed)
            {
                HostLog.SameVersionChanged(_logger, desired.Version);
            }
        });

        // Once the writing thread has completed the segments of the streams that left, their recorders' last reports are
        // on their way to the index: they are waited for with what is left of the budget, so that "applied" also means
        // the index knows those segments closed. One that is not delivered in time stays for the stop to wait for.
        if (posted && await WrittenAsync(desired.Version, Min(_options.WriterStopTimeout, Left(begun)), stopping).ConfigureAwait(false))
        {
            await DrainAsync(Left(begun), stopping).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Waits, at most <paramref name="wait"/>, for the recorders of the streams that left to deliver their reports, and
    /// finishes the sink of each that has. Call only once the writing thread has done everything queued before the call:
    /// then nothing more is reported by those recorders. Never throws. Returns how many are still to be delivered.
    /// </summary>
    private async Task<int> DrainAsync(TimeSpan wait, CancellationToken stopping)
    {
        // An apply that gets here after the stop began leaves the drain to the stop: the stop has put every running stream
        // in the set, and their segments are completed only when the writer has finished, which the stop waits for first.
        if (stopping.IsCancellationRequested)
        {
            return 0;
        }

        List<Running> draining;
        lock (_gate)
        {
            draining = [.. _draining];
        }

        if (draining.Count == 0)
        {
            return 0;
        }

        Task[] delivered = [.. draining.Select(running => running.Pipeline.Recorder.ReportsDelivered())];
        try
        {
            await Task.WhenAll(delivered).WaitAsync(wait, _time, stopping).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            // What was delivered is finished below; the rest waits for the next drain.
        }

        var done = new List<Running>();
        for (int i = 0; i < draining.Count; i++)
        {
            if (delivered[i].IsCompleted)
            {
                done.Add(draining[i]);
                draining[i].Sink?.Finish();
            }
        }

        lock (_gate)
        {
            _draining.RemoveAll(done.Contains);
            return _draining.Count;
        }
    }

    /// <summary>Starts again the streams of one camera that have ended for good. Returns how many.</summary>
    private int RetryOne(string cameraId)
    {
        List<Running> ended;
        CoreConfiguration configuration;
        lock (_gate)
        {
            _stopToken.ThrowIfCancellationRequested();
            ended = [.. _streams.Where(running => running.Task is { IsCompleted: true } && string.Equals(running.Pipeline.CameraId, cameraId, StringComparison.Ordinal))];
            configuration = _configuration;
        }

        // Only this worker changes the set of streams, so what was found is still there below.
        var again = new List<Running>();
        try
        {
            foreach (Running running in ended)
            {
                again.Add(Create(running.Camera, running.Stream, configuration));
            }
        }
        catch
        {
            CloseUnused(again);
            throw;
        }

        bool stopBegan;
        (long Bytes, WriteQueuePriority Priority) budget = default;
        lock (_gate)
        {
            // As at the swap of an apply: a stop that has taken its list gets nothing added behind its back.
            stopBegan = _stopToken.IsCancellationRequested;
            if (!stopBegan)
            {
                _streams.RemoveAll(ended.Contains);
                _draining.AddRange(ended);
                Retire(ended);
                budget = BudgetFor(configuration);
                foreach (Running added in again)
                {
                    _streams.Add(added);
                    Run(added);
                }

                SortStreams();
            }
        }

        if (stopBegan)
        {
            CloseUnused(again);
            throw new OperationCanceledException(_stopToken);
        }

        Rebudget(configuration, budget);
        Quietly(() =>
        {
            foreach (Running running in again)
            {
                HostLog.StreamRetried(_logger, running.Pipeline.CameraId, running.Pipeline.StreamName);
                CountRestart(running.Pipeline, "retry");
            }
        });
        return again.Count;
    }

    /// <summary>Called under the lock.</summary>
    private void SortStreams() => _streams.Sort(static (a, b) =>
    {
        int byCamera = string.CompareOrdinal(a.Pipeline.CameraId, b.Pipeline.CameraId);
        return byCamera != 0 ? byCamera : a.Pipeline.Role.CompareTo(b.Pipeline.Role);
    });

    /// <summary>The camera id is the control plane's own, checked against the rule for ids; nothing a camera said is a tag.</summary>
    private void CountRestart(StreamPipeline pipeline, string change) => _streamRestarts.Add(
        1,
        new KeyValuePair<string, object?>("camera", pipeline.CameraId),
        new KeyValuePair<string, object?>("stream", pipeline.StreamName),
        new KeyValuePair<string, object?>("change", change.Replace(' ', '_')));

    private int PendingApplies()
    {
        lock (_gate)
        {
            return _pendingApply is null ? 0 : 1;
        }
    }

    private IEnumerable<Measurement<int>> StreamsByState()
    {
        StreamState[] states = [.. Streams.Select(stream => stream.State)];
        foreach (StreamState state in Enum.GetValues<StreamState>())
        {
            yield return new Measurement<int>(states.Count(one => one == state), new KeyValuePair<string, object?>("state", state.ToString()));
        }
    }

    /// <summary>What of a stream's session changes while it runs, in words for the log; null when nothing does.</summary>
    private static string? ChangeOnSession(CoreStream running, CoreStream wanted)
    {
        string? change = (running.SilenceTimeout != wanted.SilenceTimeout, running.Recorded != wanted.Recorded) switch
        {
            (false, false) => null,
            (true, false) => "its silence timeout changed",
            (false, true) => wanted.Recorded ? "it is recorded from the next keyframe" : "it is no longer recorded, and its segment is completed",
            (true, true) => wanted.Recorded
                ? "its silence timeout changed and it is recorded from the next keyframe"
                : "its silence timeout changed and it is no longer recorded, and its segment is completed",
        };
        if (running.RecordAudio != wanted.RecordAudio)
        {
            // Read when the next segment opens: no new session.
            string audio = wanted.RecordAudio ? "its audio is recorded from the next segment" : "its audio is no longer recorded from the next segment";
            change = change is null ? audio : change + ", and " + audio;
        }

        if (running.Timestamps == wanted.Timestamps)
        {
            return change;
        }

        // Taken up by the running session at its next keyframe: the timeline changes how it makes time there.
        return change is null ? "its timestamps setting changed" : change + ", and its timestamps setting changed";
    }

    /// <summary>
    /// Waits until the writing thread has done what was queued up to now, so that the segments of
    /// stopped streams are completed on disk when an apply returns. Bounded: a writer that hangs
    /// on a dead disk is logged and not waited for, and a stop ends the wait. True when the writing thread got there.
    /// </summary>
    private async Task<bool> WrittenAsync(long version, TimeSpan wait, CancellationToken stopping)
    {
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_writer.Post(() => written.TrySetResult()))
        {
            return false;
        }

        try
        {
            await written.Task.WaitAsync(wait, _time, stopping).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            Quietly(() => HostLog.ApplyNotWritten(_logger, version, wait.TotalSeconds));
        }
        catch (OperationCanceledException)
        {
            // The core is stopping; the stop waits for the writing thread itself.
        }

        return false;
    }

    /// <summary>
    /// Stops every stream and completes every open segment, within <see cref="MediaCoreOptions.StopBudget"/>
    /// in all (8 s by default, to fit the 10 s a container runtime gives before it kills): that covers
    /// an apply that was in progress, which gives up its waits at once and is itself waited for no longer
    /// than a receiver is, the wait for the receivers, the
    /// wait for the writing thread, and the disposal that follows, which
    /// does not wait again for a thread stopping gave up on. Receivers are
    /// cancelled and waited for; one that does not end in time is given up on, and its recorder
    /// completes its segment all the same. Then the writing thread finishes what is queued.
    /// True when everything ended in time; false when a receiver or the writing thread did not,
    /// in which case footage may be missing at the end. Asking again gives the same answer.
    /// From the moment this is called nothing more is applied: an apply in progress or waiting its turn fails.
    /// </summary>
    public Task<bool> StopAsync()
    {
        PendingApply? apply = null;
        List<(string CameraId, TaskCompletionSource<int> Done)> retries = [];
        Task<bool> stopping;
        lock (_gate)
        {
            if (_stopping is null)
            {
                long begun = _time.GetTimestamp();
                Volatile.Write(ref _stopping, Task.Run(() => StopOnceAsync(begun)));

                // What waits its turn never gets one.
                apply = _pendingApply;
                retries = _pendingRetries;
                _pendingApply = null;
                _pendingRetries = [];
            }

            stopping = _stopping!;
        }

        Abandon(apply, retries);
        return stopping;
    }

    /// <summary>
    /// Answers everyone who waits for work that the stop keeps from being done: "not running", or, for an apply
    /// that had taken effect when the stop gave up on the worker, its result. That one is counted and logged by
    /// the worker if it comes back. Answering twice is harmless: the first answer stands.
    /// </summary>
    private void Abandon(PendingApply? apply, List<(string CameraId, TaskCompletionSource<int> Done)> retries)
    {
        ApplyResult? applied = null;
        if (apply is not null)
        {
            lock (_gate)
            {
                applied = apply.Applied;
            }
        }

        if (apply is not null && applied is { } result)
        {
            Answer(apply, result);
        }
        else if (apply is not null)
        {
            foreach (TaskCompletionSource<ApplyResult> waiter in apply.Waiters)
            {
                waiter.TrySetException(NotRunning());
            }

            Quietly(() =>
            {
                Count("abandoned", apply.Waiters.Count);
                HostLog.ApplyAbandoned(_logger, apply.Desired.Version);
            });
        }

        foreach ((_, TaskCompletionSource<int> done) in retries)
        {
            done.TrySetException(NotRunning());
        }
    }

    private async Task<bool> StopOnceAsync(long begun)
    {
        // An apply in progress stops waiting. Its callbacks run elsewhere: the stop does not wait for them.
        _ = _stopSignal.CancelAsync();
        Task worker;
        lock (_gate)
        {
            worker = _worker;
        }

        try
        {
            // It ends at once unless something holds it up; then it is given up on like a receiver, and
            // the check it makes before it changes the set of streams keeps it from adding to what is stopped below.
            await worker.WaitAsync(Min(_options.ReceiverStopTimeout, Left(begun)), _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Whoever waits for what the worker holds is answered now, not when the worker comes back, if it does.
            PendingApply? apply;
            List<(string CameraId, TaskCompletionSource<int> Done)> retries;
            lock (_gate)
            {
                apply = _takenApply;
                retries = _takenRetries;
            }

            Abandon(apply, retries);
            Quietly(() => HostLog.ApplyOutlastsStop(_logger));
        }

        List<Running> all;
        lock (_gate)
        {
            all = [.. _streams];
        }

        bool receiversEnded = await EndReceiversAsync(all, Min(_options.ReceiverStopTimeout, Left(begun)), CancellationToken.None).ConfigureAwait(false);

        // What the receivers did not use is the writer's, up to its own limit; the two never add up to more than the budget.
        TimeSpan writerWait = Min(_options.WriterStopTimeout, Left(begun));
        bool writerFinished = await Task.Run(() => _writer.Stop(writerWait)).ConfigureAwait(false);
        if (!writerFinished)
        {
            HostLog.WriterStuck(_logger, writerWait.TotalSeconds);
        }

        await CloseIndexAsync(all, writerFinished, begun).ConfigureAwait(false);
        if (writerFinished && receiversEnded)
        {
            HostLog.Stopped(_logger);
        }

        return receiversEnded && writerFinished;
    }

    /// <summary>
    /// The last part of the stop, with what is left of its budget: every report the recorders made reaches the index,
    /// the index's own work ends, and the index is closed. A report that does not make it in time costs nothing but its
    /// row, which the next start reads back from the file; so neither makes the stop unclean, and a stuck index (a
    /// database another program holds) cannot hold the stop past its budget.
    /// <para>
    /// When the writing thread did not finish, the recorders have not completed their segments, and nothing is waited
    /// for: a segment the index holds as open is then never written as a row, and the next start reads it from its
    /// file, which is right, where closing it now with what was last reported would leave a row shorter than the file.
    /// </para>
    /// </summary>
    private async Task CloseIndexAsync(List<Running> all, bool writerFinished, long begun)
    {
        if (_feed is not { } feed || _upkeep is not { } upkeep)
        {
            return;
        }

        int left;
        TimeSpan reportsWait = Left(begun);
        lock (_gate)
        {
            _draining.AddRange(all.Where(running => !_draining.Contains(running)));
            left = _draining.Count;
        }

        if (writerFinished)
        {
            left = await DrainAsync(reportsWait, CancellationToken.None).ConfigureAwait(false);
        }

        // From here on a report that arrives is ignored: the index is about to be closed.
        feed.Close();
        if (left > 0)
        {
            Quietly(() =>
            {
                _reportsLeft?.Add(left);
                HostLog.ReportsNotDelivered(_logger, left, reportsWait.TotalSeconds);
            });
        }

        await upkeep.StopAsync(Left(begun)).ConfigureAwait(false);

        // Every recorder ended and every report it made is in, with nothing missed since a clean reconcile: the index lacks no
        // segment, so the next start can trust it up to now for the clips of everything before (SegmentIndex.WholeBefore).
        bool whole = writerFinished && left == 0 && upkeep.WholeAtStop;
        TimeSpan closeWait = Left(begun);
        try
        {
            await Task.Run(() =>
            {
                if (whole)
                {
                    KeepWholeAtStop(feed.Index);
                }

                feed.Index.Dispose();
            }).WaitAsync(closeWait, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Quietly(() => HostLog.IndexNotClosed(_logger, closeWait.TotalSeconds));
        }
#pragma warning disable CA1031 // Closing failed: there is nothing left to do with it, and the files are the truth.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Quietly(() => HostLog.IndexCloseFailed(_logger, error));
        }
    }

    /// <summary>Keeps the stop's moment, less <see cref="IndexUpkeep.WholeMargin"/>, as the one before which the index lacks nothing; a failure is told and the old moment stays.</summary>
    private void KeepWholeAtStop(SegmentIndex index)
    {
        try
        {
            index.MarkWholeBefore(Clock.Now.ToUtc() - IndexUpkeep.WholeMargin);
        }
        catch (SqliteException error)
        {
            Quietly(() => HostLog.IndexWholeNotKept(_logger, error, IndexFeed.CauseOf(error)));
        }
    }

    /// <summary>What is left of the stop budget, never below zero.</summary>
    private TimeSpan Left(long begun)
    {
        TimeSpan left = _options.StopBudget - _time.GetElapsedTime(begun);
        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }

    /// <summary>
    /// Cancels these streams, waits for their receivers and has each recorder complete its segment.
    /// Telling a receiver to stop may itself take long (what listens for the cancellation runs then),
    /// so the telling is inside the wait too, and all are told at once. A receiver that does not end in
    /// time is given up on and named in the log; false when one was.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="abandon"/> was cancelled during the wait. No stream was closed.</exception>
    private async Task<bool> EndReceiversAsync(List<Running> streams, TimeSpan wait, CancellationToken abandon)
    {
        if (streams.Count == 0)
        {
            return true;
        }

        var ending = new List<Task>();
        foreach (Running running in streams)
        {
            ending.Add(running.CancelAsync());
            if (running.Task is { } run)
            {
                ending.Add(run);
            }
        }

        bool ended = true;
        try
        {
            await Task.WhenAll(ending).WaitAsync(wait, _time, abandon).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            ended = false;
        }

        foreach (Running running in streams)
        {
            if (running.Task is { IsCompleted: false })
            {
                Quietly(() => HostLog.ReceiverStuck(_logger, running.Pipeline.CameraId, running.Pipeline.StreamName, wait.TotalSeconds));
            }

            // A run that ended has done this already; for one that hangs, or never ran, it is done here, so its segment is completed too.
            running.Pipeline.Close();
        }

        return ended;
    }

    private static TimeSpan Min(TimeSpan first, TimeSpan second) => first < second ? first : second;

    private StreamPipelineServices NewServices(CoreConfiguration configuration, SegmentEvents? events) => new()
    {
        Store = _recordedStore,
        Writer = _writer,
        Clock = Clock,
        Time = _time,
        Loggers = _loggers,
        SegmentLength = configuration.SegmentLength,
        GopCacheBytes = configuration.GopCacheBytes,
        Budget = Budget,
        Sessions = _options.Sessions,
        Meter = _meter,
        Events = events,
        LiveBudget = LiveBudget,
        MayConnectTo = _options.MayConnectTo,
        DigestOffers = DigestOffers,
    };

    private Running Create(CoreCamera camera, CoreStream stream, CoreConfiguration configuration)
    {
        // A sink of its own for every recorder: two recorders of one stream (a restart) never share one.
        IndexSink? sink = _feed?.NewSink();
        var pipeline = new StreamPipeline(camera, stream, NewServices(configuration, sink?.Events));
        sink?.Attach(pipeline.Recorder.TakeReportsLost);
        return new Running(pipeline, camera, stream) { Sink = sink };
    }

    /// <summary>The run of a stream that is in the set: what the stop looks at to tell a receiver that ended from one it gives up on. For tests.</summary>
    internal Task? RunOf(string cameraId, StreamRole role)
    {
        lock (_gate)
        {
            return _streams.FirstOrDefault(running => running.Pipeline.CameraId == cameraId && running.Pipeline.Role == role)?.Task;
        }
    }

    private static void Run(Running running)
    {
        StreamPipeline pipeline = running.Pipeline;
        CancellationToken token = running.Token;
        Task<RtspSessionEnd> run = Task.Run(() => pipeline.RunAsync(token));
        running.Task = run;

        // Nobody waits on the token once the receiver has ended; one that never ends keeps it.
        _ = run.ContinueWith(static (_, state) => ((Running)state!).Dispose(), running, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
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

        // The budget beside what the feeds say they queued: once idle the two agree, and a difference that stays is a leak.
        WriteQueueStatus queues = WriteQueue();
        HostLog.WriteQueueStatus(
            _logger,
            queues.Usage.UsedBytes,
            queues.Usage.TotalBytes,
            queues.Usage.MainBytes,
            queues.Usage.SubBytes,
            queues.QueuedBytes,
            queues.StreamsDropping,
            queues.Configured,
            queues.Usage.Priority);
        if (queues.Usage.DoubleReleases != 0)
        {
            HostLog.WriteQueueDoubleReleases(_logger, queues.Usage.DoubleReleases);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _writer.Dispose();
        _upkeep?.Dispose();
        _meter.Dispose();
        _stopSignal.Dispose();
    }

    /// <summary>A configuration that waits to be applied, and everyone who waits for it: the caller who asked for it last, and before it the callers of the ones it replaced.</summary>
    private sealed class PendingApply(CoreConfiguration desired, IReadOnlyList<CameraHold> holds, List<TaskCompletionSource<ApplyResult>> waiters)
    {
        public CoreConfiguration Desired { get; } = desired;

        public IReadOnlyList<CameraHold> Holds { get; } = holds;

        public List<TaskCompletionSource<ApplyResult>> Waiters { get; } = waiters;

        /// <summary>Set under the core's lock at the swap: from then on the configuration runs, with this result. Read under the same lock.</summary>
        public ApplyResult? Applied { get; set; }
    }

    /// <summary>One stream as it runs: its pipeline, what it was made from, and how to stop it alone.</summary>
    private sealed class Running(StreamPipeline pipeline, CoreCamera camera, CoreStream stream) : IDisposable
    {
        private readonly CancellationTokenSource _cancel = new();
        private int _released;

        public StreamPipeline Pipeline { get; } = pipeline;

        /// <summary>What the stream runs on now; replaced, under the core's lock, when a configuration changes it without a new session.</summary>
        public CoreCamera Camera { get; set; } = camera;

        public CoreStream Stream { get; set; } = stream;

        /// <summary>Where its recorder's reports go; null without an index.</summary>
        public IndexSink? Sink { get; init; }

        public CancellationToken Token => _cancel.Token;

        /// <summary>The receiver's run; null until the core has started the stream.</summary>
        public Task<RtspSessionEnd>? Task { get; set; }

        /// <summary>
        /// Tells the receiver to end; does nothing for one that has ended already. Returns at once: the
        /// task completes when everything that listens for the cancellation has heard, which may take long. Never fails.
        /// </summary>
        public async Task CancelAsync()
        {
            if (Volatile.Read(ref _released) != 0)
            {
                return;
            }

            try
            {
                await _cancel.CancelAsync().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The receiver ended meanwhile, or something that listened threw: either way there is nobody left to tell.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        /// <summary>Called once the receiver has ended: nothing listens for the cancellation any more.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _cancel.Dispose();
            }
        }
    }

    /// <summary>What applying a configuration comes to, worked out before anything is touched.</summary>
    private sealed class Plan
    {
        /// <summary>The configuration that runs once the plan is carried out: the desired one, less what was refused.</summary>
        public required CoreConfiguration Effective { get; init; }

        public required List<CameraRefusal> Refused { get; init; }

        /// <summary>The cameras kept as they run because the apply was asked to keep them, with the reason given; each runs something.</summary>
        public required List<CameraRefusal> KeptAsItRuns { get; init; }

        /// <summary>Streams to stop: with the change that makes each start again, or null for one that is gone.</summary>
        public required List<(Running Running, string? Change)> Leaving { get; init; }

        /// <summary>Streams to start: the new ones and those that start again.</summary>
        public required List<(CoreCamera Camera, CoreStream Stream)> Starting { get; init; }

        /// <summary>Streams that keep their session, with what they run on from now.</summary>
        public required List<(Running Running, CoreCamera Camera, CoreStream Stream)> Kept { get; init; }

        public int Restarted => Leaving.Count(pair => pair.Change is not null);

        /// <param name="running">The configuration that runs.</param>
        /// <param name="current">The streams that run.</param>
        /// <param name="desired">The configuration asked for; its shared part has been checked.</param>
        /// <param name="holds">Cameras not to change (see <see cref="MediaCore.ApplyAsync(CoreConfiguration, IReadOnlyList{CameraHold})"/>).</param>
        public static Plan Make(CoreConfiguration running, List<Running> current, CoreConfiguration desired, IReadOnlyList<CameraHold> holds)
        {
            var refused = new List<CameraRefusal>();
            var keptAsItRuns = new List<CameraRefusal>();
            var cameras = new List<CoreCamera>();

            // Each id once, the first hold for it standing.
            var held = new List<CameraHold>();
            var heldIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (CameraHold hold in holds)
            {
                if (heldIds.Add(hold.CameraId))
                {
                    held.Add(hold);
                }
            }

            foreach (IGrouping<string, CoreCamera> sameId in desired.Cameras.GroupBy(camera => camera.Id, StringComparer.Ordinal))
            {
                string? problem = sameId.Count() > 1 || heldIds.Contains(sameId.Key)
                    ? "The camera id is used more than once in the configuration."
                    : CoreRules.ProblemOf(sameId.First());
                if (problem is null)
                {
                    cameras.Add(sameId.First());
                    continue;
                }

                // Refused whole: what runs for this camera, if anything does, stays as it is.
                refused.Add(new CameraRefusal(sameId.Key, problem));
                if (AsItRuns(running, sameId.Key) is { } asItRuns)
                {
                    cameras.Add(asItRuns);
                }
            }

            // A hold whose id the configuration also lists was refused above, with the camera.
            var listed = desired.Cameras.Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
            foreach (CameraHold hold in held.Where(hold => !listed.Contains(hold.CameraId)))
            {
                CoreCamera? asItRuns = AsItRuns(running, hold.CameraId);
                if (hold.Refused)
                {
                    refused.Add(new CameraRefusal(hold.CameraId, hold.Reason));
                }
                else if (asItRuns is not null)
                {
                    keptAsItRuns.Add(new CameraRefusal(hold.CameraId, hold.Reason));
                }

                if (asItRuns is not null)
                {
                    cameras.Add(asItRuns);
                }
            }

            CoreConfiguration effective = desired with { Cameras = cameras };
            var wanted = new Dictionary<(string, StreamRole), (CoreCamera Camera, CoreStream Stream)>();
            foreach ((CoreCamera camera, CoreStream stream) in StreamsOf(effective))
            {
                wanted.Add((camera.Id, stream.Role), (camera, stream));
            }

            var leaving = new List<(Running, string?)>();
            var starting = new List<(CoreCamera, CoreStream)>();
            var kept = new List<(Running, CoreCamera, CoreStream)>();
            foreach (Running stream in current)
            {
                if (!wanted.Remove((stream.Pipeline.CameraId, stream.Pipeline.Role), out (CoreCamera Camera, CoreStream Stream) now))
                {
                    leaving.Add((stream, null));
                }
                else if (ChangeOfSession(stream, now.Camera, now.Stream) is { } change)
                {
                    leaving.Add((stream, change));
                    starting.Add(now);
                }
                else
                {
                    kept.Add((stream, now.Camera, now.Stream));
                }
            }

            // What is left is new; in the order of the configuration's streams, so the log reads the same every time.
            starting.AddRange(StreamsOf(effective).Where(pair => wanted.ContainsKey((pair.Camera.Id, pair.Stream.Role))));
            return new Plan { Effective = effective, Refused = refused, KeptAsItRuns = keptAsItRuns, Leaving = leaving, Starting = starting, Kept = kept };
        }

        private static CoreCamera? AsItRuns(CoreConfiguration running, string id) =>
            running.Cameras.FirstOrDefault(camera => string.Equals(camera.Id, id, StringComparison.Ordinal));

        private static IEnumerable<(CoreCamera Camera, CoreStream Stream)> StreamsOf(CoreConfiguration configuration) =>
            configuration.Cameras
                .OrderBy(camera => camera.Id, StringComparer.Ordinal)
                .SelectMany(camera => camera.Streams.OrderBy(stream => stream.Role).Select(stream => (camera, stream)));

        /// <summary>
        /// What a session cannot follow, so the stream has to be connected to again: another address,
        /// another login. Says which, in a word for the log, and never the value; null when neither changed.
        /// The address is compared as it was written: whatever differs in it may matter to the camera.
        /// </summary>
        private static string? ChangeOfSession(Running running, CoreCamera camera, CoreStream stream)
        {
            bool address = !string.Equals(running.Stream.Address.OriginalString, stream.Address.OriginalString, StringComparison.Ordinal);
            bool login = !string.Equals(running.Camera.UserName, camera.UserName, StringComparison.Ordinal)
                || !string.Equals(running.Camera.Password, camera.Password, StringComparison.Ordinal);
            return (address, login) switch
            {
                (false, false) => running.Stream.RestartGeneration != stream.RestartGeneration ? "restart asked" : null,
                (true, false) => "address",
                (false, true) => "login",
                (true, true) => "address and login",
            };
        }
    }
}

/// <summary>How the media core stops, and what it receives from.</summary>
public sealed class MediaCoreOptions
{
    /// <summary>
    /// The most that stopping, from the first cancellation to the writing thread's last wait, may take
    /// in all: the container runtime kills a process 10 s after it asks it to stop. Stopping the streams
    /// of one applied configuration is held to the same budget.
    /// <para>
    /// Two overruns, each bounded by one busy wait of the index's database (about a second, for a database another
    /// program holds): the stop can end up to about a second past the budget, when a recorder whose close was lost has
    /// its segment closed in the index after the bounded wait for its reports; and the process can end one or two
    /// seconds past it, when the stop stopped waiting for the index to close and the container's own disposal of the
    /// index then waits for that close to finish. The host's 9 s shutdown timeout and the runtime's 10 s still hold.
    /// </para>
    /// </summary>
    public TimeSpan StopBudget { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// How long stopping waits for the receivers to end before it goes on without them. Applying a
    /// configuration waits as long for the receivers of the streams it stops.
    /// </summary>
    public TimeSpan ReceiverStopTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long stopping then waits for the writing thread to finish what is queued. Applying a
    /// configuration waits as long for it to complete the segments of the streams it stopped.
    /// </summary>
    public TimeSpan WriterStopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Stands in for the RTSP session of each stream, so the core can be run without a camera or a
    /// socket. Null in the product: every stream then receives over RTSP.
    /// </summary>
    public Func<RtspStreamOptions, RtspStreamCallbacks, RtspSessionRunner>? Sessions { get; init; }

    /// <summary>
    /// The index of the volume. Every segment the core writes is reported to it, from a pool thread per recorder; at
    /// the start the core checks it and reconciles it with the files beside the recording, and the stop waits for the
    /// recorders' last reports and then closes it, all within <see cref="StopBudget"/>. The core owns it from the
    /// moment it is handed over: read it after the stop by opening the file again. Null: no index is kept (some tests).
    /// </summary>
    public SegmentIndex? Index { get; init; }

    /// <summary>
    /// What the saved configuration the core starts from said of each camera (<see cref="MediaCore.Snapshot"/> when it was
    /// saved): the version each runs and why one was kept or refused. Null: every camera runs the start configuration's version.
    /// </summary>
    public IReadOnlyList<AppliedCamera>? StartCameras { get; init; }

    /// <summary>
    /// The event footage set the core starts with (<see cref="EventFootageFile"/>, as saved before), so the first retention pass
    /// already protects it. Null: none, until the control plane sends one.
    /// </summary>
    public EventFootageSet? StartEventFootage { get; init; }

    /// <summary>
    /// Whether <see cref="StartEventFootage"/> is the control plane's set: false when no saved set was there to read, or it could not be read.
    /// Then <see cref="MediaCore.EventFootageKnown"/> is false until a set is sent.
    /// </summary>
    public bool StartEventFootageKnown { get; init; } = true;

    /// <summary>The ranges that had left the set and still protected when it was saved (<see cref="DroppedRanges"/>); none when null.</summary>
    public IReadOnlyList<DroppedRange>? StartDroppedEventFootage { get; init; }

    /// <summary>
    /// The memory the live viewers of every stream share, previews included (<see cref="LiveMemoryBudget"/>): frames
    /// offered to viewers and not taken yet. A viewer whose frame does not fit is ended as too slow and connects again.
    /// </summary>
    public long LiveMemoryBytes { get; init; } = LiveMemoryBudget.DefaultBytes;

    /// <summary>
    /// Which addresses a stream may connect to, judged at every connect after its name is resolved; null for any (a JSON
    /// file's cameras are the operator's own). Serve mode gives <see cref="Bullseye.Security.CameraAddresses.MayReach"/>.
    /// </summary>
    public Func<System.Net.IPAddress, bool>? MayConnectTo { get; init; }
}
