using System.Diagnostics;
using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

public sealed class RetentionExecutorOptions
{
    /// <summary>How often a pass runs. Expired footage is deleted on this schedule, not only when the disk fills.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How many files one piece of work on the writing thread deletes, so segment writes get their turn in between.</summary>
    public int DeleteBatch { get; init; } = 64;

    /// <summary>
    /// Room kept free on the volume for everything that is not footage (the index, and the databases when they share
    /// the volume): the larger of this and <see cref="ReserveShare"/> of the volume.
    /// </summary>
    public long MinReserveBytes { get; init; } = 1L << 30;

    public double ReserveShare { get; init; } = 0.01;

    /// <summary>
    /// The most segments one plan is shown. A pass with more to do (a retention shortened by weeks, a limit lowered by a
    /// terabyte) works in rounds of this many, so its memory stays bounded however much it deletes.
    /// </summary>
    public int MaxSnapshotSegments { get; init; } = 50_000;

    /// <summary>The most rounds one pass runs; what is left is for the next pass.</summary>
    public int MaxRounds { get; init; } = 64;

    /// <summary>
    /// A segment whose file could not be deleted, or whose file disagrees with its row, is asked about again only after
    /// this long: a file that is always refused (a link in its path) costs a try and a line every few minutes, not every pass.
    /// </summary>
    public TimeSpan RetryFailedAfter { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long the host waits for a pass to end once it is told to stop, before it stops the media core all the same.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The most segments whose audio one pass expires in place, one at a time on the writing thread; what is left
    /// is for the next pass. Each costs two syncs of its file.
    /// </summary>
    public int MaxAudioExpiries { get; init; } = 256;
}

/// <summary>
/// What protects footage beyond its days: counted events with their rolls, and clips locked by hand. The host passes the
/// event footage set the control plane sent (<see cref="MediaCore.EventFootage"/>, its rolls already applied) and the
/// locked ranges of the configuration that runs, read afresh at each pass.
/// </summary>
public sealed record RetentionMarks(IReadOnlyList<RecordedEvent> Events, IReadOnlyList<LockedRange> Locked)
{
    public static RetentionMarks None { get; } = new([], []);

    /// <summary>
    /// Whether <see cref="Events"/> is the control plane's set: false while the media core has neither received one since it started
    /// nor read a saved one. Until then Events only cuts nothing at its hold window (<see cref="CameraRetention.EventsOnlyHold"/>), for
    /// footage that an unknown event keeps would go with it; everything else ages as usual.
    /// </summary>
    public bool EventsKnown { get; init; } = true;
}

/// <summary>
/// What one pass did and found. <paramref name="LimitBytes"/> is the limit footage was kept under: the smaller of
/// the configured limit and what the filesystem can hold, less the margin for what is written before the next pass;
/// null when there is none (only a percent is set and the volume's size was never read). <paramref name="FilesystemBytes"/>
/// is how much footage the filesystem can hold: what is footage now, plus what is free, less the reserve; null when
/// its figures could not be read, which <paramref name="FilesystemUnreadable"/> says. <paramref name="UsedBytes"/> is
/// the footage after the pass, segments being written included. <paramref name="DeleteFailures"/> counts the segments
/// that were to go and did not: the store refused, the file disagreed with its row, or the index did not take the removal.
/// </summary>
public sealed record RetentionReport(
    DateTimeOffset At,
    int Deleted,
    long DeletedBytes,
    int DeleteFailures,
    long? LimitBytes,
    long UsedBytes,
    long? FilesystemBytes,
    IReadOnlyList<RetentionAlert> Alerts,
    bool FilesystemUnreadable)
{
    /// <summary>
    /// True when nothing was deleted for space because the index does not yet account for everything on disk
    /// (<see cref="SegmentIndex.IsComplete"/>): only footage past its days went.
    /// </summary>
    public bool SpaceSkipped { get; init; }

    /// <summary>True when the margin for what is written before the next pass was held at half the limit.</summary>
    public bool MarginCapped { get; init; }

    /// <summary>
    /// True when the configured limit is more than the recordings location can hold beside its other data and the
    /// reserve, so <see cref="LimitBytes"/> is what it can hold. A round that sees everything raises
    /// <see cref="RetentionAlertKind.LimitUnreachable"/> then too, whatever form the limit takes.
    /// </summary>
    public bool LimitCapped { get; init; }

    /// <summary>The configured limit in bytes, before the margin: the bytes when set, else the percent of the volume. Null when unknown.</summary>
    public long? ConfiguredLimitBytes { get; init; }

    /// <summary>The percent of the volume the configured limit is, when it is a percent; null when it was set as bytes.</summary>
    public double? ConfiguredLimitPercent { get; init; }

    /// <summary>The bytes of the closed footage cases lock, over the whole index, each segment once.</summary>
    public long LockedBytes { get; init; }

    /// <summary>
    /// Of <see cref="LockedBytes"/>, what only the cases keep: locked footage past its days by regular and event
    /// retention, or older than footage of its stream and class that went for space. Null while the index does not account for
    /// everything on disk.
    /// </summary>
    public long? CasesOnlyBytes { get; init; }

    /// <summary>
    /// The cameras that still have closed footage on the volume after the pass, configured or not, ordered by id. A
    /// camera that was removed and is not here has no footage left, so its id may be given out again. Null when that
    /// cannot be known: the index does not yet account for every file on the volume (<see cref="SegmentIndex.IsComplete"/>),
    /// or closed segments wait for their rows (<see cref="SegmentIndex.PendingWrites"/>). Then no id may be given out on its word.
    /// </summary>
    public IReadOnlyList<string>? CamerasWithFootage { get; init; }

    /// <summary>How many plans the pass made and carried out.</summary>
    public int Rounds { get; init; }

    /// <summary>How many segments the pass took the audio out of, in place.</summary>
    public int AudioExpired { get; init; }

    /// <summary>
    /// Whether the last audio expiry since the start gave its space back to the filesystem: false when
    /// the filesystem refused, so expired audio frees nothing until its segment goes. Null while no audio was expired.
    /// </summary>
    public bool? AudioSpaceFreed { get; init; }

    /// <summary>How footage ages out under the configuration the pass ran on.</summary>
    public RetentionStrategy Strategy { get; init; }

    /// <summary>
    /// Under the space strategy: the budget and the estimated history of every stream that has footage, after the pass,
    /// ordered by camera id and then main before sub. Empty under days, and while the index does not account for everything.
    /// </summary>
    public IReadOnlyList<StreamBudget> Streams { get; init; } = [];

    /// <summary>
    /// Under the space strategy: the cameras whose estimated low quality history is under a day, and has not risen above a
    /// day and a half since (<c>retention-short-history</c>), ordered by id.
    /// </summary>
    public IReadOnlyList<string> ShortHistoryCameras { get; init; } = [];
}

/// <summary>
/// Carries out retention: asks the pure planner what to delete and deletes it.
/// <para>
/// The planner is never shown the whole index: on a full volume that is millions of rows. It is shown a window, built
/// from bounded reads: per stream, the segments old enough to have aged out; under space pressure, the segments that
/// come first in the planner's own order (oldest first across cameras, a tiered camera's main stream on its shrunk
/// scale), walked until they hold the bytes to free. The limits it is given are shifted by the bytes outside the
/// window, which the plan keeps. The window is built so that it holds everything the planner would delete given every
/// segment at once, so the plan is the same; and a deletion for space of anything not proven to come first is dropped.
/// </para>
/// <para>
/// The limit is the configured one (the bytes, or the percent of the volume), capped by what the filesystem can hold
/// (footage now, plus free space, less a reserve), less a margin for what is written before the next pass: twice what
/// the recorded streams write in an interval, by their measured bitrate, plus the segments being written. The margin
/// is never more than half the limit. While the index does not account for everything on disk, nothing is deleted for space.
/// </para>
/// <para>
/// Files are deleted on the volume's writing thread, a batch at a time; rows are removed afterwards, off that thread,
/// for a held database can keep the index waiting about a second. A file first, its row second: a crash in between
/// leaves a row without a file, which the next pass removes. Before a file goes, its size is compared with its row's:
/// a larger file is read for its real length, and footage the file shows to be young is kept. A segment that cannot
/// be deleted keeps its row and is passed over, the next one in order going in its place, and is tried again after
/// <see cref="RetentionExecutorOptions.RetryFailedAfter"/>. An invalid policy or limit deletes nothing and raises an alert.
/// </para>
/// <para>
/// Threading: one pass at a time; <see cref="RunOnceAsync"/> waits for the one in progress. It runs on the caller's
/// thread, which must not be a receive thread or the writing thread. <see cref="LastReport"/> may be read from any thread.
/// </para>
/// </summary>
public sealed partial class RetentionExecutor : IDisposable
{
    /// <summary>The limit handed to the planner when no space limit is known: high enough never to bind, low enough not to overflow.</summary>
    private const long NoLimit = long.MaxValue / 4;

    /// <summary>The most delete failures logged one by one in a pass; the rest are counted in one line.</summary>
    private const int MaxFailureLines = 5;

    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromSeconds(1);

    private readonly SegmentIndex _index;
    private readonly ISegmentStore _store;
    private readonly Func<Action, bool> _post;
    private readonly Func<CoreConfiguration> _configuration;
    private readonly Func<VolumeFigures?> _volume;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly RetentionExecutorOptions _options;
    private readonly Func<double> _recordedBitsPerSecond;
    private readonly Func<string, StreamRole, double?> _streamBitsPerSecond;
    private readonly Func<RetentionMarks> _marks;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly RateSmoother _smoother = new();

    /// <summary>The cameras whose low quality history was last said to be short; one leaves it above a day and a half (hysteresis).</summary>
    private readonly HashSet<string> _shortHistory = new(StringComparer.Ordinal);
    private readonly Dictionary<SegmentId, DateTimeOffset> _failedAt = [];

    /// <summary>
    /// Per stream and class of footage, the end of the newest segment deleted for space since this executor started: locked footage
    /// that ends before it is kept only by its case, for younger footage of the same class went in its place. Kept in memory only:
    /// after a restart it is known again from the next deletion for space.
    /// </summary>
    private readonly Dictionary<(string Camera, StreamRole Stream, FootageClass Class), DateTimeOffset> _spaceReach = [];

    /// <summary>The segments whose audio could not be expired, and when; each is tried again after <see cref="RetentionExecutorOptions.RetryFailedAfter"/>.</summary>
    private readonly Dictionary<SegmentId, DateTimeOffset> _audioFailedAt = [];

    /// <summary>The segments whose refused audio expiry was logged as an error already: repeats are said at debug level.</summary>
    private readonly HashSet<SegmentId> _audioRefusedSaid = [];

    /// <summary>Whether the last audio expiry punched its bodies out; null while none ran. Said once each time it turns false.</summary>
    private bool? _audioSpaceFreed;

    private readonly Counter<long> _bytesFreed;
    private readonly Counter<long> _segmentsDeleted;
    private readonly Counter<long> _deleteFailures;
    private readonly Counter<long> _passes;
    private readonly Histogram<double> _passDuration;

    private long? _lastTotalBytes;
    private bool _volumeUnreadableSaid;
    private bool _spaceSkippedSaid;
    private bool _configurationUnknownSaid;

    /// <summary>The configured limit last said to be capped by what the location can hold; null while it is not capped.</summary>
    private long? _cappedSaid;
    private RetentionReport? _last;

    /// <param name="index">The volume's index: where the rows are read and removed.</param>
    /// <param name="store">The volume's store: where the files are checked and deleted.</param>
    /// <param name="post">Queues work for the volume's writing thread; false when it takes no more.</param>
    /// <param name="configuration">The configuration that runs, read at the start of each pass.</param>
    /// <param name="volume">The figures of the filesystem that holds the recordings, or null when they cannot be read.</param>
    /// <param name="time">The clock of the pass, the interval and the retries.</param>
    /// <param name="logger">Lines about retention.</param>
    /// <param name="options">The interval, batch, reserve and bounds.</param>
    /// <param name="recordedBitsPerSecond">What the recorded streams write now, in bits per second (<see cref="MediaCore.RecordedBitsPerSecond"/>); none when null.</param>
    /// <param name="marks">Events and locked clips; none when null.</param>
    /// <param name="meter">The meter of the process's media core; one of its own when null.</param>
    /// <param name="streamBitsPerSecond">
    /// What one stream records now, in bits per second (<see cref="MediaCore.StreamBitsPerSecond"/>), null when it is not recording
    /// now: the early estimate of a camera with less than an hour of footage. None when null.
    /// </param>
    public RetentionExecutor(
        SegmentIndex index,
        ISegmentStore store,
        Func<Action, bool> post,
        Func<CoreConfiguration> configuration,
        Func<VolumeFigures?> volume,
        TimeProvider time,
        ILogger logger,
        RetentionExecutorOptions? options = null,
        Func<double>? recordedBitsPerSecond = null,
        Func<RetentionMarks>? marks = null,
        Meter? meter = null,
        Func<string, StreamRole, double?>? streamBitsPerSecond = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(volume);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _index = index;
        _store = store;
        _post = post;
        _configuration = configuration;
        _volume = volume;
        _time = time;
        _logger = logger;
        _options = options ?? new RetentionExecutorOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.DeleteBatch, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxSnapshotSegments, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxRounds, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_options.Interval, TimeSpan.Zero, nameof(options));
        _recordedBitsPerSecond = recordedBitsPerSecond ?? (static () => 0);
        _streamBitsPerSecond = streamBitsPerSecond ?? (static (_, _) => null);
        _marks = marks ?? (static () => RetentionMarks.None);

        meter ??= new Meter(new MeterOptions(MediaCore.MeterName) { Scope = this });
        _bytesFreed = meter.CreateCounter<long>("bullseye.retention.bytes_freed", unit: "By", description: "Bytes of footage retention deleted, as the index counted them, by camera, stream, reason and class.");
        _segmentsDeleted = meter.CreateCounter<long>("bullseye.retention.segments_deleted", unit: "{segment}", description: "Segments retention deleted, file and row, by camera, stream, reason (expired, space_pressure) and class (regular, event).");
        _deleteFailures = meter.CreateCounter<long>("bullseye.retention.delete_failures", unit: "{segment}", description: "Segments retention was to delete and did not, by camera, stream and cause.");
        _passes = meter.CreateCounter<long>("bullseye.retention.passes", unit: "{pass}", description: "Retention passes, by outcome: done, policy_invalid, no_configuration, failed.");
        _passDuration = meter.CreateHistogram<double>("bullseye.retention.pass.duration", unit: "s", description: "How long one retention pass took.");
        meter.CreateObservableGauge("bullseye.retention.last_pass", () => LastReport is { } report ? [new Measurement<double>(report.At.ToUnixTimeMilliseconds() / 1000.0)] : Array.Empty<Measurement<double>>(), unit: "s", description: "When the last retention pass began, in seconds since 1970 (UTC).");
        meter.CreateObservableGauge("bullseye.retention.limit", () => LastReport is { LimitBytes: { } limit } ? [new Measurement<long>(limit)] : Array.Empty<Measurement<long>>(), unit: "By", description: "The limit the last pass kept footage under.");
        meter.CreateObservableGauge("bullseye.retention.used", () => LastReport is { } report ? [new Measurement<long>(report.UsedBytes)] : Array.Empty<Measurement<long>>(), unit: "By", description: "Footage on the volume after the last pass, as the index counts it.");
    }

    public RetentionReport? LastReport => Volatile.Read(ref _last);

    /// <summary>The options this executor runs on, the stop timeout among them.</summary>
    public RetentionExecutorOptions Options => _options;

    /// <summary>How many segments wait after a failed delete before they are asked about again. For tests.</summary>
    internal int FailedWaiting => _failedAt.Count;

    /// <summary>Lets go of the gate that keeps passes apart. Call it once no pass runs.</summary>
    public void Dispose() => _gate.Dispose();

    /// <summary>A pass now, then one per interval, until cancelled. A pass that fails is logged and the next one runs all the same.</summary>
    public async Task RunAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(_options.Interval, _time);
        do
        {
            try
            {
                await RunOnceAsync(cancellation).ConfigureAwait(false);
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                // Stopping: the core may be closing the index and the writing thread beside this pass. Nothing to report.
                return;
            }
#pragma warning disable CA1031 // Retention must come back at the next interval whatever went wrong in this one.
            catch (Exception error)
#pragma warning restore CA1031
            {
                _passes.Add(1, new KeyValuePair<string, object?>("outcome", "failed"));
                HostLog.RetentionFailed(_logger, error);
            }
        }
        while (await WaitAsync(timer, cancellation).ConfigureAwait(false));
    }

    /// <summary>One pass; waits for one already running to end first.</summary>
    /// <exception cref="OperationCanceledException">The pass was cancelled. What it deleted before is gone, and no file goes after.</exception>
    public async Task<RetentionReport> RunOnceAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            long started = _time.GetTimestamp();
            RetentionReport report = await PassAsync(cancellation).ConfigureAwait(false);
            _passDuration.Record(_time.GetElapsedTime(started).TotalSeconds);
            Volatile.Write(ref _last, report);
            return report;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<RetentionReport> PassAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = _time.GetUtcNow();
        CoreConfiguration current = _configuration();
        RetentionMarks marks = _marks() ?? RetentionMarks.None;
        VolumeFigures? figures = _volume();
        SayVolume(figures);
        if (figures is { } read)
        {
            _lastTotalBytes = read.TotalBytes;
        }

        if (current.Version < 1)
        {
            // No configuration yet (none saved, none sent): only it says which cameras there are, their days, their locks and their
            // events, so nothing goes on the word of the empty one, by age or for space. The control plane never sends a version under 1.
            if (!_configurationUnknownSaid)
            {
                HostLog.RetentionWaitsForConfiguration(_logger);
                _configurationUnknownSaid = true;
            }

            IndexTotals waiting = _index.Totals();
            _passes.Add(1, new KeyValuePair<string, object?>("outcome", "no_configuration"));
            return new RetentionReport(now, 0, 0, 0, null, waiting.ClosedBytes + waiting.OpenBytes, null, [], figures is null)
            {
                CamerasWithFootage = CamerasWithFootage(),
            };
        }

        _configurationUnknownSaid = false;

        // Fail closed: a policy or limit that makes no sense deletes nothing at all, before anything is read.
        Dictionary<string, CameraRetention> cameras = CamerasOf(current);
        long? configured = ConfiguredLimit(current, figures?.TotalBytes ?? _lastTotalBytes, out string? limitProblem);
        bool spaceStrategy = current.RetentionStrategy == RetentionStrategy.Space;
        if (!marks.EventsKnown)
        {
            // Events only waits for the kept events: without them its hold would cut event footage too.
            foreach (string id in cameras.Keys.ToList())
            {
                cameras[id] = cameras[id] with { EventsOnlyHold = null };
            }
        }

        var policy = new RetentionPolicy
        {
            Global = marks.EventsKnown ? current.GlobalRetention : current.GlobalRetention with { EventsOnlyHold = null },
            Cameras = cameras,
            SpaceLimitBytes = configured ?? NoLimit,
            Strategy = current.RetentionStrategy,
            CameraSharing = current.CameraSharing,
            RecordingCameras = spaceStrategy ? RecordingCameras(current) : null,
            ConfiguredCameras = spaceStrategy ? current.Cameras.Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal) : null,
        };
        RetentionPlan check = RetentionPlanner.Plan(new RetentionSnapshot { Segments = [], Events = [], Locked = [], FilesystemCapacityBytes = null }, policy, now);
        List<RetentionAlert> invalid = [.. check.Alerts.Where(alert => alert.Kind == RetentionAlertKind.PolicyInvalid)];
        if (limitProblem is not null)
        {
            invalid.Add(new RetentionAlert(RetentionAlertKind.PolicyInvalid, limitProblem));
        }

        IndexTotals totals = _index.Totals();
        if (invalid.Count > 0)
        {
            foreach (RetentionAlert alert in invalid)
            {
                HostLog.RetentionPolicyInvalid(_logger, alert.Field);
            }

            _passes.Add(1, new KeyValuePair<string, object?>("outcome", "policy_invalid"));
            return new RetentionReport(now, 0, 0, 0, null, totals.ClosedBytes + totals.OpenBytes, null, invalid, figures is null)
            {
                CamerasWithFootage = CamerasWithFootage(),
            };
        }

        var pass = new Pass(this, now, current, policy, marks, cancellation);
        pass.Limits(totals, figures, configured);
        await pass.RunAsync().ConfigureAwait(false);
        pass.ExpireAudio();
        return pass.Finish();
    }

    /// <summary>The cameras that write a stream now; any other camera with footage is switched off, or removed.</summary>
    private static HashSet<string> RecordingCameras(CoreConfiguration configuration) =>
        [.. configuration.Cameras.Where(camera => camera.Streams.Any(stream => stream.Recorded)).Select(camera => camera.Id)];

    private static Dictionary<string, CameraRetention> CamerasOf(CoreConfiguration configuration)
    {
        var cameras = new Dictionary<string, CameraRetention>(StringComparer.Ordinal);
        foreach (CoreCamera camera in configuration.Cameras)
        {
            cameras[camera.Id] = camera.Retention;
        }

        return cameras;
    }

    /// <summary>
    /// True when the limit is "all the space": a share of 100 % and no bytes. It is what the location holds for recordings, and
    /// so never more than that.
    /// </summary>
    internal static bool AllTheSpace(CoreConfiguration configuration) =>
        configuration.SpaceLimitBytes is null && configuration.SpaceLimitPercent == 100;

    /// <summary>The configured limit in bytes: the bytes when set, else the percent of the volume; null when the volume's size was never read.</summary>
    private static long? ConfiguredLimit(CoreConfiguration configuration, long? totalBytes, out string? problem)
    {
        problem = null;
        if (configuration.SpaceLimitBytes is { } bytes)
        {
            if (bytes <= 0)
            {
                problem = "storage.space_limit_bytes";
                return null;
            }

            return bytes;
        }

        double percent = configuration.SpaceLimitPercent;
        if (!double.IsFinite(percent) || percent <= 0 || percent > 100)
        {
            problem = "storage.space_limit_percent";
            return null;
        }

        return totalBytes is { } total ? Math.Max(1, (long)(total * (percent / 100))) : null;
    }

    private void SayVolume(VolumeFigures? figures)
    {
        if (figures is null && !_volumeUnreadableSaid)
        {
            _volumeUnreadableSaid = true;
            HostLog.RetentionVolumeUnreadable(_logger);
        }
        else if (figures is not null && _volumeUnreadableSaid)
        {
            _volumeUnreadableSaid = false;
            HostLog.RetentionVolumeReadable(_logger);
        }
    }

    private List<string> CamerasWithRows() => [.. _index.ClosedStreams().Select(stream => stream.CameraId).Distinct(StringComparer.Ordinal)];

    /// <summary>The cameras with footage, when the index can say: see <see cref="RetentionReport.CamerasWithFootage"/>.</summary>
    private List<string>? CamerasWithFootage()
    {
        // Read before the rows: an index that turns incomplete meanwhile is then not taken at its word.
        bool known = _index.IsComplete && _index.PendingWrites == 0;
        return known ? CamerasWithRows() : null;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellation)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static string StreamName(StreamRole stream) => stream == StreamRole.Main ? "main" : "sub";

    private static string CauseOf(SegmentStoreFailure failure) => failure switch
    {
        SegmentStoreFailure.Io => "io",
        SegmentStoreFailure.DiskFull => "disk_full",
        SegmentStoreFailure.ReadOnly => "read_only",
        SegmentStoreFailure.Refused => "refused",
        SegmentStoreFailure.InUse => "in_use",
        _ => "other",
    };

    private static long EndTicks(IndexedSegment segment) => segment.Id.StartUtc.UtcTicks + (segment.DurationTicks * 1000 / 9);

    /// <summary>One pass: its figures, its rounds and what they did.</summary>
    private sealed class Pass(RetentionExecutor owner, DateTimeOffset now, CoreConfiguration configuration, RetentionPolicy policy, RetentionMarks marks, CancellationToken cancellation)
    {
        private readonly HashSet<SegmentId> _excluded = [];
        private readonly Dictionary<(string Camera, string Stream, DeletionReason Reason, FootageClass Class), Group> _groups = [];
        private readonly MarkIndex _marks = new(marks);
        private readonly long _now = now.UtcTicks;

        private IReadOnlyList<RetentionAlert> _alerts = [];
        private long? _configuredLimit;
        private long? _capacity;
        private long? _capacityLimit;
        private bool _marginCapped;
        private bool _limitCapped;

        /// <summary>True when the location cannot hold the reserve and the margin even with all footage gone: it has no room for footage.</summary>
        private bool _noRoom;
        private long? _configuredBytes;
        private bool _unreadable;
        private bool _spaceSkipped;
        private bool _aborted;
        private int _deleted;
        private long _deletedBytes;
        private int _failures;
        private int _failureLines;
        private int _rounds;
        private int _audioExpired;
        private HashSet<string> _camerasBefore = [];

        /// <summary>The limit footage is kept under this pass: the smaller of the configured one and the filesystem's, each less the margin.</summary>
        private long? Limit => (_configuredLimit, _capacityLimit) switch
        {
            ({ } a, { } b) => Math.Min(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };

        public void Limits(IndexTotals totals, VolumeFigures? figures, long? configured)
        {
            long used = totals.ClosedBytes + totals.OpenBytes;
            _unreadable = figures is null;
            if (figures is { } read)
            {
                long reserve = Math.Max(owner._options.MinReserveBytes, (long)(read.TotalBytes * owner._options.ReserveShare));

                // A live file the index knows of is in used; one it does not know of yet is in neither, so it is never counted as free.
                _capacity = used + read.FreeBytes - reserve;
            }

            // All the space: a share of 100 % is all that recordings may use, which is what the location
            // holds, not the whole volume, which the reserve and the other data never leave. Unread, it stays 100 % of the volume.
            if (AllTheSpace(configuration) && _capacity is { } room && room > 0)
            {
                configured = room;
            }

            // What will be written before the next pass: twice what the recorded streams write in an interval, and the open segments.
            double bitsPerSecond = owner._recordedBitsPerSecond();
            double predicted = double.IsFinite(bitsPerSecond) && bitsPerSecond > 0 ? bitsPerSecond / 8 * owner._options.Interval.TotalSeconds : 0;
            long margin = (long)Math.Min(NoLimit, (2 * predicted) + totals.OpenBytes);
            long? smallest = (configured, _capacity) switch
            {
                ({ } a, { } b) => Math.Min(a, b),
                ({ } a, null) => a,
                (null, { } b) => b,
                _ => null,
            };

            if (smallest is { } bound && bound > 0 && margin > bound / 2)
            {
                margin = bound / 2;
                _marginCapped = true;
                HostLog.RetentionMarginCapped(owner._logger, margin, bound);
            }

            _configuredLimit = configured is { } limit ? limit - margin : null;
            _configuredBytes = configured;

            // A filesystem that cannot hold even the reserve once all footage is gone is not Bullseye's to put right by deleting it.
            if (_capacity is { } capacity && capacity - margin > 0)
            {
                _capacityLimit = capacity - margin;
            }
            else if (_capacity is not null)
            {
                HostLog.RetentionReserveUnreachable(owner._logger, _capacity.Value);
                _noRoom = true;
            }

            // Both figures have the same margin off, so this is the planner's own test of the filesystem figure against the limit.
            _limitCapped = _configuredLimit is { } wanted && _capacityLimit is { } holds && holds < wanted;
            SayCapped(configured);

            // No room at all is a limit the location cannot hold too, which settings warn of; the limit used stays as configured.
            _limitCapped |= _noRoom && _configuredLimit is not null;

            _camerasBefore = [.. owner._index.ClosedStreams().Select(stream => stream.CameraId)];
        }

        /// <summary>Logs the cap once each time it starts, ends or caps another configured limit: the figures move a little every pass.</summary>
        private void SayCapped(long? configured)
        {
            if (_limitCapped && configured is { } wanted && owner._cappedSaid != wanted)
            {
                owner._cappedSaid = wanted;
                string form = configuration.SpaceLimitBytes is not null ? "set as bytes" : "the share of the volume";
                HostLog.RetentionLimitCapped(owner._logger, wanted, form, Limit!.Value);
            }
            else if (!_limitCapped && owner._cappedSaid is not null && _capacityLimit is not null && configured is { } bytes && Limit is { } limit)
            {
                // Only a location whose figures were read can be said to hold the limit again.
                owner._cappedSaid = null;
                HostLog.RetentionLimitUncapped(owner._logger, bytes, limit);
            }
        }

        public async Task RunAsync()
        {
            while (_rounds < owner._options.MaxRounds && !_aborted)
            {
                cancellation.ThrowIfCancellationRequested();
                _rounds++;
                Round round = Build();
                if (round.Deletions.Count == 0)
                {
                    _alerts = round.Alerts;
                    break;
                }

                int failuresBefore = _failures;
                int deletedBefore = _deleted;
                await DeleteAsync(round).ConfigureAwait(false);
                if (!round.Partial)
                {
                    _alerts = round.Alerts;
                }

                bool progressed = _deleted > deletedBefore || _failures > failuresBefore;
                if (!progressed || (!round.Partial && _failures == failuresBefore))
                {
                    break;
                }
            }
        }

        public RetentionReport Finish()
        {
            IndexTotals totals = owner._index.Totals();
            if (!_spaceSkipped && !_aborted && owner._index.IsComplete)
            {
                ForgetOldDrops();
            }

            List<string>? cameras = owner.CamerasWithFootage();
            var configured = configuration.Cameras.Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
            foreach (string camera in _camerasBefore.Where(camera => cameras is not null && !configured.Contains(camera) && !cameras.Contains(camera)).Order(StringComparer.Ordinal))
            {
                HostLog.RetentionLastFootageGone(owner._logger, camera);
            }

            foreach (((string camera, string stream, DeletionReason reason, FootageClass footage), Group group) in _groups)
            {
                if (reason != DeletionReason.Expired)
                {
                    HostLog.RetentionDeletedForSpace(owner._logger, camera, stream, reason, footage, group.Count, group.Bytes, group.From, group.To);
                }
                else
                {
                    HostLog.RetentionDeletedExpired(owner._logger, camera, stream, reason, footage, group.Count, group.Bytes, group.From, group.To);
                }
            }

            if (_failureLines > MaxFailureLines)
            {
                HostLog.RetentionFailuresNotLogged(owner._logger, _failureLines - MaxFailureLines);
            }

            long used = totals.ClosedBytes + totals.OpenBytes;
            if (_deleted > 0 || _failures > 0 || _alerts.Count > 0)
            {
                HostLog.RetentionPass(owner._logger, _deleted, _deletedBytes, _failures, _alerts.Count, Limit, used);
            }

            if (_spaceSkipped != owner._spaceSkippedSaid)
            {
                owner._spaceSkippedSaid = _spaceSkipped;
                if (_spaceSkipped)
                {
                    HostLog.RetentionSpaceSkipped(owner._logger);
                }
            }

            // A segment whose wait is over and that no round asked about again has lost its row some other way: forget it.
            foreach (SegmentId id in owner._failedAt.Where(entry => now - entry.Value >= owner._options.RetryFailedAfter || now < entry.Value).Select(entry => entry.Key).ToList())
            {
                owner._failedAt.Remove(id);
            }

            owner._passes.Add(1, new KeyValuePair<string, object?>("outcome", "done"));
            (IReadOnlyList<StreamBudget> budgets, IReadOnlyList<string> shortHistory) = SpaceFigures();
            (long locked, long? casesOnly) = CasesFigures();

            // A location with no room says so whatever the rounds raised, and its room is nothing, never less.
            IReadOnlyList<RetentionAlert> alerts = _noRoom && _limitCapped && !_alerts.Any(alert => alert.Kind == RetentionAlertKind.LimitUnreachable)
                ? [.. _alerts, new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes")]
                : _alerts;
            return new RetentionReport(now, _deleted, _deletedBytes, _failures, Limit, used, _capacity is { } room ? Math.Max(0, room) : null, alerts, _unreadable)
            {
                Strategy = policy.Strategy,
                Streams = budgets,
                ShortHistoryCameras = shortHistory,
                SpaceSkipped = _spaceSkipped,
                MarginCapped = _marginCapped,
                LimitCapped = _limitCapped,
                ConfiguredLimitBytes = _configuredBytes,
                ConfiguredLimitPercent = configuration.SpaceLimitBytes is null ? configuration.SpaceLimitPercent : null,
                CamerasWithFootage = cameras,
                Rounds = _rounds,
                AudioExpired = _audioExpired,
                AudioSpaceFreed = owner._audioSpaceFreed,
                LockedBytes = locked,
                CasesOnlyBytes = casesOnly,
            };
        }

        /// <summary>
        /// The space held by cases: the closed footage the locks cover, read from the index by the locks' own ranges (a round's
        /// window shows only what may go), and of it what only the cases keep. That is the locked footage the plan without the
        /// locks expires, by regular and event retention alike, or footage older than what went for space of its stream and class.
        /// </summary>
        private (long Locked, long? CasesOnly) CasesFigures()
        {
            IReadOnlyList<LockedRange> locks = marks.Locked ?? [];
            if (locks.Count == 0)
            {
                return (0, 0);
            }

            var rows = new Dictionary<SegmentId, IndexedSegment>();
            foreach (LockedRange range in locks)
            {
                if (range.CameraId is null || range.EndUtc < range.StartUtc)
                {
                    continue;
                }

                foreach (StreamRole stream in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
                {
                    // The index's range is half-open; the lock's last instant is in it.
                    foreach (IndexedSegment segment in owner._index.Segments(range.CameraId, stream, range.StartUtc, range.EndUtc.AddTicks(1)))
                    {
                        if (!segment.Open)
                        {
                            rows.TryAdd(segment.Id, segment);
                        }
                    }
                }
            }

            IReadOnlyList<RecordedSegment> locked = RetentionPlanner.LockedSegments([.. rows.Values.Select(Recorded)], locks);
            long lockedBytes = locked.Sum(segment => segment.SizeBytes);
            if (!owner._index.IsComplete)
            {
                return (lockedBytes, null);
            }

            var snapshot = new RetentionSnapshot { Segments = locked, Events = marks.Events, Locked = locks, FilesystemCapacityBytes = null };
            HashSet<SegmentId> expired = [.. RetentionPlanner.KeptOnlyByLocks(snapshot, policy with { SpaceLimitBytes = NoLimit }, now).Select(segment => segment.Id)];
            IReadOnlySet<SegmentId> events = RetentionPlanner.EventFootage(locked, marks.Events, policy);
            long only = 0;
            foreach (RecordedSegment segment in locked)
            {
                DateTimeOffset end = rows[segment.Id].EndUtc;
                DateTimeOffset? eventReach = Reach(segment.Id, FootageClass.Event);

                // Event footage goes for space after the regular, so regular footage older than event footage that went is gone too.
                DateTimeOffset? reach = events.Contains(segment.Id) ? eventReach : Later(Reach(segment.Id, FootageClass.Regular), eventReach);
                if (expired.Contains(segment.Id) || end <= reach)
                {
                    only += segment.SizeBytes;
                }
            }

            return (lockedBytes, only);
        }

        private DateTimeOffset? Reach(SegmentId id, FootageClass footage) =>
            owner._spaceReach.TryGetValue((id.CameraId, id.Stream, footage), out DateTimeOffset at) ? at : null;

        private static DateTimeOffset? Later(DateTimeOffset? first, DateTimeOffset? second) =>
            first is { } a && second is { } b ? (a > b ? a : b) : first ?? second;

        private static RecordedSegment Recorded(IndexedSegment segment) =>
            new(segment.Id, TimeSpan.FromTicks(segment.DurationTicks * 1000 / 9), segment.SizeBytes);

        /// <summary>
        /// The audio step, after the video's: each closed segment whose end is past its camera's audio retention, and
        /// whose audio is still there, has its audio fragments overwritten in place by the store, on this worker and never on
        /// the writing thread; then its row is marked. A segment being written is never touched. A segment the store refuses
        /// keeps its audio and is tried again after <see cref="RetentionExecutorOptions.RetryFailedAfter"/>.
        /// </summary>
        public void ExpireAudio()
        {
            foreach (SegmentId id in owner._audioFailedAt.Where(entry => now - entry.Value >= owner._options.RetryFailedAfter || now < entry.Value).Select(entry => entry.Key).ToList())
            {
                owner._audioFailedAt.Remove(id);
            }

            // A refusal said already is forgotten once its segment waits no more and has no audio left to expire (its row
            // is gone, or marked): the set holds only the segments still refused, not every one the process ever saw.
            owner._audioRefusedSaid.RemoveWhere(id => !owner._audioFailedAt.ContainsKey(id) && owner._index.AudioOf(id) is not { ExpiredAt: null });

            int left = owner._options.MaxAudioExpiries;
            foreach ((string cameraId, StreamRole stream) in owner._index.ClosedStreams())
            {
                if (_aborted || left <= 0)
                {
                    return;
                }

                if (AudioExpiry.Cutoff(policy, cameraId, now) is not { } cutoff)
                {
                    continue;
                }

                IReadOnlyList<IndexedSegment> rows = owner._index.AudioToExpire(cameraId, stream, cutoff, left + owner._audioFailedAt.Count);
                int expired = 0;
                foreach (SegmentId id in AudioExpiry.Expiring(rows.Select(row => new AudioCandidate(row.Id, row.EndUtc)), policy, now))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (left <= 0 || owner._audioFailedAt.ContainsKey(id) || owner._store.IsWriting(id))
                    {
                        continue;
                    }

                    if (owner._index.AudioOf(id) is not { ExpiredAt: null } audio)
                    {
                        continue;
                    }

                    left--;
                    bool? done = ExpireOne(id, audio);
                    if (done is null)
                    {
                        return;
                    }

                    if (done.Value)
                    {
                        expired++;
                    }
                }

                if (expired > 0)
                {
                    _audioExpired += expired;
                    string streamName = StreamName(stream);
                    HostLog.RetentionAudioExpired(owner._logger, cameraId, streamName, expired);
                }
            }
        }

        /// <summary>One segment: true when its audio was expired and marked, false when it was refused, null when the pass must stop.</summary>
        private bool? ExpireOne(SegmentId id, SegmentAudioInfo audio)
        {
            AudioExpiryOutcome outcome = default;
            Exception? failure = null;
            ISegmentStore store = owner._store;

            // On the retention worker, never the writing thread: two syncs per segment, and zeros where the filesystem
            // cannot punch, would hold up every camera's video. The store marks the segment as open for as long as it
            // works, in one step with its check that nobody writes it, so a writer cannot take it meanwhile.
            try
            {
                outcome = store.ExpireAudio(id, audio.Fragments);
            }
#pragma warning disable CA1031 // A store that breaks its contract must cost a segment's audio, not the pass.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failure = error;
            }

            if (failure is not null)
            {
                owner._audioFailedAt[id] = now;
                string cause = failure is SegmentStoreException refused ? CauseOf(refused.Failure) : "other";
                string streamName = StreamName(id.Stream);
                string path = SegmentPath.For(id);

                // A segment that is always refused is said once as an error for the process's life, then at debug level.
                if (owner._audioRefusedSaid.Add(id))
                {
                    HostLog.RetentionAudioExpiryFailed(owner._logger, failure, id.CameraId, streamName, path, cause);
                }
                else
                {
                    HostLog.RetentionAudioExpiryFailedAgain(owner._logger, failure, id.CameraId, streamName, path, cause);
                }
                return false;
            }

            if (outcome.Fragments > 0)
            {
                if (!outcome.SpaceFreed && owner._audioSpaceFreed != false)
                {
                    HostLog.RetentionAudioSpaceNotFreed(owner._logger);
                }

                owner._audioSpaceFreed = outcome.SpaceFreed;
            }

            try
            {
                owner._index.AudioExpired(id, now);
            }
            catch (Exception error) when (error is SqliteException or ObjectDisposedException)
            {
                // The file holds free boxes now and the row does not say so: the next pass finds every place a free box, and marks it.
                HostLog.RetentionAudioNotMarked(owner._logger, error, SegmentPath.For(id));
                _aborted = true;
                return null;
            }

            return true;
        }

        /// <summary>Drops that ended before the oldest footage kept describe nothing that is still there; nothing else removes them.</summary>
        private void ForgetOldDrops()
        {
            try
            {
                if (owner._index.OldestClosed(maxRows: 1).FirstOrDefault() is { } oldest)
                {
                    owner._index.ForgetDropsBefore(oldest.Id.StartUtc);
                }
            }
            catch (Exception error) when (error is SqliteException or ObjectDisposedException)
            {
                HostLog.RetentionDropsNotForgotten(owner._logger, error);
            }
        }

        /// <summary>Reads what one plan is shown and makes the plan.</summary>
        private Round Build()
        {
            if (policy.Strategy == RetentionStrategy.Space)
            {
                return BuildSpace();
            }

            IndexTotals totals = owner._index.Totals();
            bool complete = owner._index.IsComplete;
            IReadOnlyList<(string CameraId, StreamRole Stream)> streams = owner._index.ClosedStreams();

            // A share of the space: which event footage of each stream is beyond it, and so regular footage, by every
            // segment of the stream, so that the walk and the plan of a window judge it as a plan of everything would. Read once a pass.
            if (_shareBase is null && AnyShare())
            {
                _shareBase = ShareHorizons(streams);
            }

            var window = new Dictionary<SegmentId, IndexedSegment>();

            // Per stream, what is old enough to have aged out, with a second to spare: the planner decides which really has.
            long expiredBytes = 0;
            bool capped = false;
            foreach ((string camera, StreamRole stream) in streams)
            {
                foreach (IndexedSegment segment in AgedReads(camera, stream))
                {
                    if (_excluded.Contains(segment.Id) || owner.Waiting(segment.Id, now))
                    {
                        continue;
                    }

                    // Footage its protection keeps past its regular days cannot go: it is kept, outside the window, so that it
                    // never fills the window that what can go needs.
                    Mark mark = _marks.Classify(segment);
                    bool agedOut = AgedOut(segment, mark);
                    if (!agedOut && mark != Mark.None)
                    {
                        continue;
                    }

                    window[segment.Id] = segment;
                    if (agedOut)
                    {
                        expiredBytes += segment.SizeBytes;
                    }

                    if (window.Count >= owner._options.MaxSnapshotSegments)
                    {
                        capped = true;
                        break;
                    }
                }

                if (capped)
                {
                    break;
                }
            }

            long? limit = Limit;
            _spaceSkipped |= !complete && limit is not null;
            bool space = complete && !capped && limit is not null;
            Walk? walk = null;
            if (space)
            {
                // The bytes to free beyond what ages out, judged by each segment's class as the planner judges it.
                long needed = totals.ClosedBytes - expiredBytes - limit!.Value;
                if (needed > 0)
                {
                    walk = WalkFor(streams, needed, window.Count);
                    foreach (IndexedSegment segment in walk.Taken)
                    {
                        window[segment.Id] = segment;
                    }
                }
            }

            long inWindow = window.Values.Sum(segment => segment.SizeBytes);
            long outside = Math.Max(0, totals.ClosedBytes - inWindow);
            var snapshot = new RetentionSnapshot
            {
                Segments = [.. window.Values.Select(segment => new RecordedSegment(segment.Id, TimeSpan.FromTicks(segment.DurationTicks * 1000 / 9), segment.SizeBytes))],
                Events = marks.Events,
                Locked = marks.Locked,
                FilesystemCapacityBytes = space && _capacityLimit is { } capacity ? Math.Max(1, capacity - outside) : null,

                // A share of the space is a share of what each stream holds, which the window does not show.
                Streams = _shareBase is null ? null : ShareFigures(window.Values),
            };
            RetentionPolicy shifted = policy with { SpaceLimitBytes = space && _configuredLimit is { } configured ? Math.Max(1, configured - outside) : NoLimit };
            RetentionPlan plan = RetentionPlanner.Plan(snapshot, shifted, now);

            // A deletion for space is carried out only when it is proven to come first in the planner's order over every segment.
            var deletions = new List<Deletion>(plan.Deletions.Count);
            foreach (Deletion deletion in plan.Deletions)
            {
                if (deletion.Reason == DeletionReason.SpacePressure && (walk is null || !walk.Allows(deletion)))
                {
                    continue;
                }

                deletions.Add(deletion);
            }

            // A round that sees a part of what must go is shown a limit it cannot meet: its limit alerts say nothing.
            bool partial = capped || walk is { Truncated: true };
            IReadOnlyList<RetentionAlert> alerts = space && !partial
                ? plan.Alerts
                : [.. plan.Alerts.Where(alert => alert.Kind is not (RetentionAlertKind.LimitNotMet or RetentionAlertKind.LockedExceedsLimit or RetentionAlertKind.LimitUnreachable))];
            return new Round(deletions, window, alerts, partial);
        }

        /// <summary>
        /// The segments in the planner's order for space, walked until the regular ones hold <paramref name="needed"/>
        /// bytes, then on past every one that could tie with the last. Only regular footage counts against the window's
        /// bound: protected footage met on the way is taken while there is room for it and otherwise left outside, kept.
        /// </summary>
        /// <param name="needed">The bytes to free beyond what ages out.</param>
        /// <param name="already">Segments already in the window.</param>
        private Walk WalkFor(IReadOnlyList<(string CameraId, StreamRole Stream)> streams, long needed, int already)
        {
            // A tiered camera's main stream is ranked by its age times total / high: a source of its own, read oldest first.
            var sources = new List<Source>();
            var tieredMains = new HashSet<string>(StringComparer.Ordinal);
            double widest = 1;
            foreach ((string camera, StreamRole stream) in streams)
            {
                CameraRetention retention = RetentionOf(camera);
                if (stream == StreamRole.Main && retention.Tiered && retention.HighQualityDays is { } highDays && highDays > 0)
                {
                    double scale = retention.TotalDays / highDays;
                    widest = Math.Max(widest, scale);
                    tieredMains.Add(camera);
                    sources.Add(new Source(owner._index.ClosedBefore(camera, StreamRole.Main, DateTimeOffset.MaxValue).GetEnumerator(), scale, null));
                }
            }

            sources.Add(new Source(owner._index.OldestClosed().GetEnumerator(), 1, tieredMains));
            double slack = TimeSpan.TicksPerSecond * widest;
            var heads = new PriorityQueue<Source, double>();
            foreach (Source source in sources)
            {
                if (source.Advance(_now))
                {
                    heads.Enqueue(source, -source.Head);
                }
            }

            var walk = new Walk();
            var pending = new PriorityQueue<Item, double>();
            double? stopAt = null;
            int limit = owner._options.MaxSnapshotSegments - already;
            int protectedTaken = 0;
            try
            {
                while (heads.TryDequeue(out Source? source, out _))
                {
                    cancellation.ThrowIfCancellationRequested();
                    IndexedSegment segment = source.Current!;
                    double scale = source.Scale;
                    if (source.Advance(_now))
                    {
                        heads.Enqueue(source, -source.Head);
                    }

                    Mark mark = _marks.Classify(segment);
                    if (_excluded.Contains(segment.Id) || owner.Waiting(segment.Id, now) || AgedOut(segment, mark))
                    {
                        // Passed over: kept, or already in the window as aged out.
                    }
                    else if (IsProtectedForDays(segment, mark))
                    {
                        // Protected: in the window only so that a whole walk shows everything; it never counts against the bound.
                        if (protectedTaken < owner._options.MaxSnapshotSegments)
                        {
                            walk.Taken.Add(segment);
                            protectedTaken++;
                        }
                        else
                        {
                            walk.Lossy = true;
                        }
                    }
                    else
                    {
                        double key = (_now - EndTicks(segment)) * scale;
                        pending.Enqueue(new Item(segment, key, Countable: true), -key);
                    }

                    double frontier = Frontier(heads);
                    if (stopAt is null)
                    {
                        // Everything ranked at or above the frontier has been read: what it holds is known exactly.
                        while (pending.TryPeek(out Item? top, out _) && top.Key >= frontier)
                        {
                            walk.Take(pending.Dequeue());
                        }

                        if (walk.CountedBytes >= needed)
                        {
                            stopAt = frontier;
                        }
                        else if (walk.CountedSegments >= limit)
                        {
                            walk.Truncate(needed);
                            return walk;
                        }
                    }

                    if (stopAt is { } at && frontier < at - slack)
                    {
                        break;
                    }
                }

                double bound = stopAt is { } reached ? reached - slack : double.NegativeInfinity;
                while (pending.TryPeek(out Item? top, out _) && top.Key >= bound)
                {
                    walk.Take(pending.Dequeue());
                }

                walk.Exhausted = heads.Count == 0 && stopAt is null && !walk.Lossy;
                return walk;
            }
            finally
            {
                foreach (Source source in sources)
                {
                    source.Dispose();
                }
            }
        }

        /// <summary>
        /// The figures the space strategy plans on: the index is read once, at the first round of the pass (its rates held for an
        /// hour), and what each round deletes is taken off in memory, so a pass costs one read of the streams however many rounds it makes.
        /// </summary>
        private List<StreamFigure>? _figures;

        /// <summary>The streams a round deleted from: their oldest footage is asked again at the end.</summary>
        private readonly HashSet<(string Camera, StreamRole Stream)> _touched = [];

        private StreamFigure Figure(StreamUsage usage) => new(usage.CameraId, usage.Stream)
        {
            UsedBytes = usage.Bytes,
            BytesWindow = usage.WindowBytes,
            SpanWindow = usage.WindowFirst is { } first ? TimeSpan.FromTicks(Math.Clamp((now - first).Ticks, 0, (now - WindowStart(usage.CameraId)).Ticks)) : TimeSpan.Zero,
            CoveredWindow = TimeSpan.FromTicks(Math.Clamp(usage.WindowCovered.Ticks, 0, (now - WindowStart(usage.CameraId)).Ticks)),
            OldestUtc = usage.Oldest,
            NewestEndUtc = usage.NewestEnd,
            LiveBytesPerDay = owner._streamBitsPerSecond(usage.CameraId, usage.Stream) is { } bits ? bits / 8 * 86_400 : null,
        };

        private List<StreamFigure> Measure() =>
            [
                .. owner._smoother.Apply(
                    now,
                    [.. owner._index.StreamUsage((camera, stream) => owner._smoother.Holds(now, camera, stream) ? null : WindowStart(camera)).Select(Figure)]),
            ];

        /// <summary>The start of a camera's rate window: a week back, or its switch to Events only when later.</summary>
        private DateTimeOffset WindowStart(string camera) => SpaceBudgets.WindowStart(RetentionOf(camera), now);

        /// <summary>A deleted segment's bytes off its stream's figure, so the next round and the end of the pass need not read the index again.</summary>
        private void Forget(Deletion deletion)
        {
            if (_figures is null)
            {
                return;
            }

            int at = _figures.FindIndex(figure => figure.Stream == deletion.Segment.Stream && string.Equals(figure.CameraId, deletion.Segment.CameraId, StringComparison.Ordinal));
            if (at >= 0)
            {
                _figures[at] = _figures[at] with { UsedBytes = Math.Max(0, _figures[at].UsedBytes - deletion.Bytes) };
                _touched.Add((deletion.Segment.CameraId, deletion.Segment.Stream));
            }
        }

        /// <summary>
        /// Reads what one plan of the space strategy is shown. The planner is given the figures of every stream, and the
        /// segments that can matter: what is past its regular cell (the stream's days or the age limit, cut by its regular cap);
        /// the oldest footage of every stream over its budget, as much as it holds over it; and the oldest footage across all
        /// streams, as many bytes as must be freed. Whatever else is on
        /// the volume is counted as kept and left outside. A deletion for the limit alone, the last resort, is carried out only
        /// when it ends before the end of what was read across the streams, so that nothing older is unseen.
        /// </summary>
        private Round BuildSpace()
        {
            bool complete = owner._index.IsComplete;
            long? limit = Limit;
            _spaceSkipped |= !complete && limit is not null;
            bool space = complete && limit is not null;
            List<StreamFigure> figures = _figures ??= Measure();
            int max = owner._options.MaxSnapshotSegments;
            var window = new Dictionary<SegmentId, IndexedSegment>();
            bool capped = false;
            long? frontierMain = null;
            long? frontierSub = null;
            _mainsRead = false;

            // Past the stream's regular cell (its days, or the age limit retention.max_days, either cut by its regular cap), or the hold
            // window of Events only: the planner decides which has really aged out, event footage by its longer event cell.
            foreach (StreamFigure stream in figures)
            {
                foreach (IndexedSegment segment in AgedReads(stream.CameraId, stream.Stream))
                {
                    // In Events only the read reaches back to the hold window: event footage younger than its regular cell is not in it.
                    Mark mark = _marks.Classify(segment);
                    if (_excluded.Contains(segment.Id) || owner.Waiting(segment.Id, now) || mark is Mark.Locked or Mark.Held || !AgedOut(segment, mark))
                    {
                        continue;
                    }

                    window[segment.Id] = segment;
                    if (window.Count >= max)
                    {
                        capped = true;
                        break;
                    }
                }

                if (capped)
                {
                    break;
                }
            }

            long closed = figures.Sum(figure => figure.UsedBytes);
            if (space && !capped && closed > limit!.Value)
            {
                SpaceBudgetResult budgets = SpaceBudgets.Compute(figures, policy with { SpaceLimitBytes = _configuredLimit ?? NoLimit }, limit.Value, now);
                // The newest hour of the sub stream of a camera that is still there; a removed camera writes no more and keeps none.
                Dictionary<string, DateTimeOffset> protectedFrom = figures
                    .Where(figure => figure.Stream == StreamRole.Sub && figure.NewestEndUtc is not null && !RetentionPlanner.IsRemoved(policy, figure.CameraId))
                    .ToDictionary(figure => figure.CameraId, figure => figure.NewestEndUtc!.Value - RetentionPlanner.SubMinimum, StringComparer.Ordinal);

                // The oldest footage of each stream over its budget, as much as it holds over it: the removed cameras' first, all of it,
                // since it goes before anything of a camera that is still there and a read cut short must not leave any of it unseen.
                foreach (StreamBudget budget in budgets.Streams.OrderBy(budget => budget.Removed ? 0 : 1))
                {
                    long excess = budget.UsedBytes - budget.BudgetBytes;
                    long covered = 0;
                    if (excess <= 0)
                    {
                        continue;
                    }

                    // Young event footage goes last of its stream: it is shown to the planner only when the stream is read to its end.
                    var young = new List<IndexedSegment>();
                    bool whole = true;
                    foreach (IndexedSegment segment in owner._index.ClosedBefore(budget.CameraId, budget.Stream, DateTimeOffset.MaxValue))
                    {
                        if (IsKeptAsNewestHour(segment, protectedFrom))
                        {
                            // Rows are read oldest first, so everything after this one is in the newest hour too.
                            break;
                        }

                        if (_excluded.Contains(segment.Id) || owner.Waiting(segment.Id, now))
                        {
                            continue;
                        }

                        Mark mark = _marks.Classify(segment);
                        if (mark is Mark.Locked or Mark.Held)
                        {
                            continue;
                        }

                        if (mark == Mark.Event && IsYoungEvent(segment))
                        {
                            young.Add(segment);
                            continue;
                        }

                        // Event footage its mode may protect is not counted as freed: the planner may keep it (a share's cap).
                        window[segment.Id] = segment;
                        covered += mark == Mark.None || !EventFootageRules.Covers(RetentionOf(segment.Id.CameraId), segment.Id.Stream) ? segment.SizeBytes : 0;
                        if (covered >= excess)
                        {
                            whole = false;
                            break;
                        }

                        if (window.Count >= max)
                        {
                            capped = true;
                            whole = false;
                            break;
                        }
                    }

                    if (whole)
                    {
                        foreach (IndexedSegment segment in young)
                        {
                            window[segment.Id] = segment;
                        }
                    }

                    if (capped)
                    {
                        break;
                    }
                }

                // The last resort takes every main stream before any sub stream, oldest first. So the main streams are read first, each
                // up to the bytes to free; a sub stream is read only when the main streams, read whole, cannot free them. A read cut short
                // leaves unread footage, so only what ends before its end is proven to go first.
                if (!capped)
                {
                    long needed = closed - limit.Value;
                    long mainCovered = 0;
                    bool mainsRead = true;
                    foreach (StreamFigure main in figures.Where(figure => figure.Stream == StreamRole.Main))
                    {
                        (long covered, long? cut) = ReadForLastResort(main.CameraId, StreamRole.Main, needed, protectedFrom, window, max, ref capped);
                        mainCovered += covered;
                        if (cut is { } at)
                        {
                            mainsRead = false;
                            frontierMain = frontierMain is { } earlier ? Math.Min(earlier, at) : at;
                        }

                        if (capped)
                        {
                            break;
                        }
                    }

                    _mainsRead = mainsRead && !capped;
                    if (_mainsRead && mainCovered < needed)
                    {
                        foreach (StreamFigure sub in figures.Where(figure => figure.Stream == StreamRole.Sub))
                        {
                            (_, long? cut) = ReadForLastResort(sub.CameraId, StreamRole.Sub, needed - mainCovered, protectedFrom, window, max, ref capped);
                            if (cut is { } at)
                            {
                                frontierSub = frontierSub is { } earlier ? Math.Min(earlier, at) : at;
                            }

                            if (capped)
                            {
                                break;
                            }
                        }
                    }
                }
            }

            long inWindow = window.Values.Sum(segment => segment.SizeBytes);
            var snapshot = new RetentionSnapshot
            {
                Segments = [.. window.Values.Select(segment => new RecordedSegment(segment.Id, TimeSpan.FromTicks(segment.DurationTicks * 1000 / 9), segment.SizeBytes))],
                Events = marks.Events,
                Locked = marks.Locked,
                FilesystemCapacityBytes = space ? _capacityLimit : null,
                Streams = figures,
                OutsideBytes = Math.Max(0, closed - inWindow),
            };
            RetentionPolicy limited = policy with { SpaceLimitBytes = space && _configuredLimit is { } configured ? configured : NoLimit };
            RetentionPlan plan = RetentionPlanner.Plan(snapshot, limited, now);

            var deletions = new List<Deletion>(plan.Deletions.Count);
            foreach (Deletion deletion in plan.Deletions)
            {
                // A second of leeway: a segment ends where the next begins, to the millisecond its start is rounded to. No sub stream
                // goes before every main stream is known to be read whole.
                if (deletion.Reason == DeletionReason.SpacePressure)
                {
                    bool sub = deletion.Segment.Stream == StreamRole.Sub;
                    long? cut = sub ? frontierSub : frontierMain;
                    if ((sub && !_mainsRead) || (cut is { } at && window[deletion.Segment].EndUtc.UtcTicks > at + TimeSpan.TicksPerSecond))
                    {
                        continue;
                    }
                }

                deletions.Add(deletion);
            }

            bool partial = capped || frontierMain is not null || frontierSub is not null;
            IReadOnlyList<RetentionAlert> alerts = space && !partial
                ? plan.Alerts
                : [.. plan.Alerts.Where(alert => alert.Kind is not (RetentionAlertKind.LimitNotMet or RetentionAlertKind.LockedExceedsLimit or RetentionAlertKind.LimitUnreachable or RetentionAlertKind.EventTargetNotMet))];
            return new Round(deletions, window, alerts, partial);
        }

        /// <summary>True when the last resort read every main stream whole, so that no unread main footage can come before a sub stream's.</summary>
        private bool _mainsRead;

        /// <summary>
        /// Whether a segment of event footage (its mark says so) is protected by its camera's days mode, younger than its stream's event
        /// days, which the space strategy deletes only once its stream has nothing else to give. The window holds such a segment only when
        /// its stream was read to its end, so that no younger footage of the stream that could go first is left unseen. A removed camera's
        /// footage is never protected.
        /// </summary>
        private bool IsYoungEvent(IndexedSegment segment)
        {
            string camera = segment.Id.CameraId;
            if (policy.Strategy != RetentionStrategy.Space || (policy.ConfiguredCameras is { } configured && !configured.Contains(camera)))
            {
                return false;
            }

            CameraRetention retention = RetentionOf(camera);
            return retention.EventMode == EventFootageMode.Days && EventFootageRules.Protects(retention, segment.Id.Stream, _now - EndTicks(segment));
        }

        /// <summary>
        /// Whether a segment the walk of the days strategy meets may only go after every regular segment: locked or held footage, and event
        /// footage its camera's mode protects. Event footage the mode does not protect, or a share's beyond its cap, is
        /// regular footage there.
        /// </summary>
        private bool IsProtectedForDays(IndexedSegment segment, Mark mark) => mark switch
        {
            Mark.None => false,
            Mark.Event => EventFootageRules.Protects(RetentionOf(segment.Id.CameraId), segment.Id.Stream, _now - EndTicks(segment))
                && !(_shareBase is { } shares && shares.TryGetValue((segment.Id.CameraId, segment.Id.Stream), out ShareBase share) && share.Horizon is { } horizon && EndTicks(segment) <= horizon),
            _ => true,
        };

        /// <summary>
        /// Under the days strategy, for every stream of a camera that keeps a share of the space, as the pass found it at its start: what
        /// the stream keeps, the bytes of its event footage within the share, and the end of the newest event segment beyond it (event
        /// footage ending at or before it is regular footage; absent when the share holds all of it). Fixed for the pass, as a plan of
        /// everything at its start would have it: what a round deletes never moves the cap.
        /// </summary>
        private Dictionary<(string Camera, StreamRole Stream), ShareBase>? _shareBase;

        private readonly record struct ShareBase(long Used, long Within, long? Horizon);


        /// <summary>
        /// Reads every stream of every camera that keeps a share of the space, oldest first, as the planner given everything would see it:
        /// what the stream keeps (not locked, held or aged out) and the event footage the share covers. The cap is the planner's
        /// (<see cref="EventFootageRules.ShareCaps"/> of what the streams keep), and the oldest event footage beyond it is regular.
        /// </summary>
        private Dictionary<(string Camera, StreamRole Stream), ShareBase> ShareHorizons(IReadOnlyList<(string CameraId, StreamRole Stream)> streams)
        {
            var result = new Dictionary<(string Camera, StreamRole Stream), ShareBase>();
            foreach (string camera in streams.Select(stream => stream.CameraId).Distinct(StringComparer.Ordinal))
            {
                CameraRetention retention = RetentionOf(camera);
                if (retention.EventMode != EventFootageMode.Share)
                {
                    continue;
                }

                var kept = new Dictionary<StreamRole, long>();
                var events = new Dictionary<StreamRole, List<(long End, long Size)>>();
                foreach ((_, StreamRole role) in streams.Where(stream => string.Equals(stream.CameraId, camera, StringComparison.Ordinal)))
                {
                    long used = 0;
                    var covered = new List<(long End, long Size)>();
                    foreach (IndexedSegment segment in owner._index.ClosedBefore(camera, role, DateTimeOffset.MaxValue))
                    {
                        Mark mark = _marks.Classify(segment);
                        if (mark is Mark.Locked or Mark.Held || AgedOut(segment, mark))
                        {
                            continue;
                        }

                        used += segment.SizeBytes;
                        if (mark == Mark.Event && EventFootageRules.Covers(retention, role))
                        {
                            covered.Add((EndTicks(segment), segment.SizeBytes));
                        }
                    }

                    kept[role] = used;
                    events[role] = covered;
                }

                (long mainCap, long subCap) = EventFootageRules.ShareCaps(retention, kept.GetValueOrDefault(StreamRole.Main), kept.GetValueOrDefault(StreamRole.Sub));
                foreach ((StreamRole role, List<(long End, long Size)> covered) in events)
                {
                    long cap = role == StreamRole.Main ? mainCap : subCap;
                    long held = covered.Sum(item => item.Size);
                    long? horizon = null;
                    foreach ((long end, long size) in covered)
                    {
                        if (held <= cap)
                        {
                            break;
                        }

                        held -= size;
                        horizon = end;
                    }

                    result[(camera, role)] = new ShareBase(kept[role], held, horizon);
                }
            }

            return result;
        }

        /// <summary>
        /// The figures a round's plan caps the share by: what each stream kept at the start of the pass, and as its event footage the part
        /// within the share plus the event footage beyond it that the window holds. The planner then turns exactly the window's event
        /// footage beyond the share into regular footage, as the walk counted it.
        /// </summary>
        private List<StreamFigure> ShareFigures(IEnumerable<IndexedSegment> window)
        {
            var beyond = new Dictionary<(string Camera, StreamRole Stream), long>();
            foreach (IndexedSegment segment in window)
            {
                (string, StreamRole) key = (segment.Id.CameraId, segment.Id.Stream);
                if (_shareBase!.TryGetValue(key, out ShareBase share) && share.Horizon is { } horizon && EndTicks(segment) <= horizon)
                {
                    Mark mark = _marks.Classify(segment);
                    if (mark == Mark.Event && !AgedOut(segment, mark) && EventFootageRules.Covers(RetentionOf(segment.Id.CameraId), segment.Id.Stream))
                    {
                        beyond[key] = beyond.GetValueOrDefault(key) + segment.SizeBytes;
                    }
                }
            }

            return
            [
                .. _shareBase!.Select(entry => new StreamFigure(entry.Key.Camera, entry.Key.Stream)
                {
                    UsedBytes = entry.Value.Used,
                    EventBytes = entry.Value.Within + beyond.GetValueOrDefault(entry.Key),
                }),
            ];
        }

        /// <summary>
        /// Reads one stream, oldest first, into the window until the footage that may go holds <paramref name="needed"/> bytes (the
        /// newest hour of a sub stream does not count), and one row more, so that the last one counted ends before the cut. Returns the
        /// bytes that may go and, when the read stopped with rows unread, the start of the last row read.
        /// </summary>
        private (long Covered, long? Cut) ReadForLastResort(
            string camera,
            StreamRole role,
            long needed,
            Dictionary<string, DateTimeOffset> protectedFrom,
            Dictionary<SegmentId, IndexedSegment> window,
            int max,
            ref bool capped)
        {
            long covered = 0;
            long last = 0;
            bool enough = false;

            // Young event footage goes last of its stream: it frees nothing until the stream is read to its end, and only then is shown.
            var young = new List<IndexedSegment>();
            foreach (IndexedSegment segment in owner._index.ClosedBefore(camera, role, DateTimeOffset.MaxValue))
            {
                if (IsKeptAsNewestHour(segment, protectedFrom))
                {
                    return (covered, null);
                }

                last = segment.Id.StartUtc.UtcTicks;
                Mark mark = _marks.Classify(segment);
                if (!(_excluded.Contains(segment.Id) || owner.Waiting(segment.Id, now) || mark is Mark.Locked or Mark.Held))
                {
                    if (mark == Mark.Event && IsYoungEvent(segment))
                    {
                        young.Add(segment);
                        continue;
                    }

                    window[segment.Id] = segment;
                    covered += segment.SizeBytes;
                }

                if (window.Count >= max)
                {
                    capped = true;
                    return (covered, last);
                }

                if (enough)
                {
                    return (covered, last);
                }

                enough = covered >= needed;
            }

            foreach (IndexedSegment segment in young)
            {
                window[segment.Id] = segment;
                covered += segment.SizeBytes;
            }

            return (covered, null);
        }

        /// <summary>
        /// Whether a segment is in the newest hour of its sub stream, which space never takes: it ends after <paramref name="protectedFrom"/> of its
        /// camera. A removed camera is not in <paramref name="protectedFrom"/>: its footage goes first for space, its newest hour included.
        /// </summary>
        private static bool IsKeptAsNewestHour(IndexedSegment segment, Dictionary<string, DateTimeOffset> protectedFrom) =>
            segment.Id.Stream == StreamRole.Sub && protectedFrom.TryGetValue(segment.Id.CameraId, out DateTimeOffset from) && segment.EndUtc > from;

        /// <summary>
        /// The budgets and estimates after the pass, and the cameras whose low quality history is short. A camera enters the
        /// short list when its estimate falls under one day and leaves it above one and a half (hysteresis), so the alert does not
        /// flap around the line. Under days, the streams' rates only (the settings page shows what event footage costs
        /// under either strategy), with no budget and no short list. Empty with no limit under the space strategy, and while the index
        /// does not account for everything.
        /// </summary>
        private (IReadOnlyList<StreamBudget> Streams, IReadOnlyList<string> ShortHistory) SpaceFigures()
        {
            if (policy.Strategy != RetentionStrategy.Space)
            {
                owner._shortHistory.Clear();
                return (owner._index.IsComplete ? DaysFigures() : [], []);
            }

            if (Limit is not { } limit || _figures is null || !owner._index.IsComplete)
            {
                return ([], [.. owner._shortHistory.Order(StringComparer.Ordinal)]);
            }

            RefreshOldest(_figures);
            SpaceBudgetResult budgets = SpaceBudgets.Compute(_figures, policy with { SpaceLimitBytes = _configuredLimit ?? NoLimit }, limit, now);
            StreamBudget[] streams = [.. budgets.Streams];
            for (int i = 0; i < streams.Length; i++)
            {
                // A share is of the space the camera's streams are given: their budgets.
                streams[i] = WithEventFootage(
                    WithContinuousOldest(WithEventRate(streams[i])),
                    budgets.Find(streams[i].CameraId, StreamRole.Main)?.BudgetBytes ?? 0,
                    budgets.Find(streams[i].CameraId, StreamRole.Sub)?.BudgetBytes ?? 0);
            }

            streams = [.. SpaceBudgets.WithProvisionalEventRates(streams)];
            var subs = streams.Where(budget => budget.Stream == StreamRole.Sub).ToDictionary(budget => budget.CameraId, StringComparer.Ordinal);
            owner._shortHistory.RemoveWhere(camera => !subs.ContainsKey(camera));
            foreach ((string camera, StreamBudget budget) in subs)
            {
                // An early estimate from the live bitrate raises nothing: the hour of measurement says whether the history is short.
                if (budget.Settled || budget.Provisional || budget.EstimatedDays is not { } days)
                {
                    continue;
                }

                if (days < 1)
                {
                    owner._shortHistory.Add(camera);
                }
                else if (days > 1.5)
                {
                    owner._shortHistory.Remove(camera);
                }
            }

            return (streams, [.. owner._shortHistory.Order(StringComparer.Ordinal)]);
        }

        /// <summary>
        /// Under the days strategy: every stream's figures as the space strategy reports them, but for the budget, which days have none
        /// (zero), and the estimate that follows from it (none). The rate is measured as the space strategy measures it: the live bitrate,
        /// provisional, while the stream has less than an hour of data. Ordered by camera id, main before sub.
        /// </summary>
        private StreamBudget[] DaysFigures()
        {
            List<StreamFigure> figures = _figures ??= Measure();
            RefreshOldest(figures);

            // A share is of what the camera's streams hold: the space recordings take once the disk is full.
            long Holds(string camera, StreamRole stream) =>
                Math.Max(0, figures.Find(figure => figure.Stream == stream && string.Equals(figure.CameraId, camera, StringComparison.Ordinal))?.UsedBytes ?? 0);

            StreamBudget Figures(StreamFigure figure)
            {
                bool writes = SpaceBudgets.Writes(figure, now);
                double? measured = writes && SpaceBudgets.RateSpan(figure, RetentionOf(figure.CameraId)) is { } span && span >= SpaceBudgets.MinimumData
                    ? figure.BytesWindow / span.TotalDays
                    : null;
                (double? perDay, _, bool provisional) = writes ? SpaceBudgets.Rate(measured, figure, 0) : (null, null, false);
                return new StreamBudget(figure.CameraId, figure.Stream)
                {
                    BudgetBytes = 0,
                    UsedBytes = Math.Max(0, figure.UsedBytes),
                    Settled = !writes,
                    BytesPerDay = perDay,
                    Provisional = provisional,
                    OldestUtc = figure.OldestUtc,
                    NewestEndUtc = figure.NewestEndUtc,
                };
            }

            return
            [
                .. SpaceBudgets.WithProvisionalEventRates(
                [
                    .. figures
                        .OrderBy(figure => figure.CameraId, StringComparer.Ordinal)
                        .ThenBy(figure => figure.Stream)
                        .Select(figure => WithEventFootage(
                            WithContinuousOldest(WithEventRate(Figures(figure))),
                            Holds(figure.CameraId, StreamRole.Main),
                            Holds(figure.CameraId, StreamRole.Sub))),
                ]),
            ];
        }

        /// <summary>How much footage one read of the search for the oldest continuous footage covers.</summary>
        private static readonly TimeSpan ContinuousSearchStep = TimeSpan.FromDays(1);

        /// <summary>The oldest footage of a stream that lost some is asked of the index by a search of its key, not by a read of its rows.</summary>
        private void RefreshOldest(List<StreamFigure> figures)
        {
            foreach ((string camera, StreamRole stream) in _touched)
            {
                DateTimeOffset? oldest = owner._index.Extent(camera).Where(found => found.Stream == stream).Select(found => (DateTimeOffset?)found.Oldest).FirstOrDefault();
                int at = figures.FindIndex(figure => figure.Stream == stream && string.Equals(figure.CameraId, camera, StringComparison.Ordinal));
                if (at >= 0)
                {
                    figures[at] = figures[at] with { OldestUtc = oldest };
                }
            }
        }

        /// <summary>
        /// A stream's figures with the event footage it writes a day: what is left of the week's events over the calendar time the week's
        /// footage spans, never more than the stream's rate. A week, as its rate, so that a day without events does not empty the figure.
        /// Over time, not as a part of the footage that is left: continuous footage goes before the events in it, so the days it is gone
        /// from would read as events alone. What keeping event footage costs, which the settings page shows; measured whatever the event
        /// mode is, so that the page can show the cost of a mode before it is saved. No deletion is decided by it.
        /// </summary>
        private StreamBudget WithEventRate(StreamBudget budget)
        {
            if (budget.BytesPerDay is not { } perDay || !_marks.HasEvents)
            {
                return budget;
            }

            StreamFigure? figure = _figures?.Find(each => each.Stream == budget.Stream && string.Equals(each.CameraId, budget.CameraId, StringComparison.Ordinal));
            if (figure is not { BytesWindow: > 0 } || figure.SpanWindow <= TimeSpan.Zero)
            {
                return budget;
            }

            long events = EventSegments(budget.CameraId, budget.Stream, WindowStart(budget.CameraId)).Sum(segment => segment.SizeBytes);

            // Under an hour of footage the rate is the live bitrate: the event part of what there is, applied to it.
            double eventsPerDay = budget.Provisional ? perDay * events / figure.BytesWindow : events / figure.SpanWindow.TotalDays;
            return budget with { EventBytesPerDay = Math.Min(perDay, eventsPerDay) };
        }

        /// <summary>The segments of the stream that a counted event overlaps and that end after <paramref name="from"/>, each once: one read of each event range.</summary>
        private IEnumerable<IndexedSegment> EventSegments(string camera, StreamRole stream, DateTimeOffset from)
        {
            var seen = new HashSet<SegmentId>();
            foreach ((long start, long end) in _marks.EventRanges(camera))
            {
                if (end < from.UtcTicks || start > _now)
                {
                    continue;
                }

                foreach (IndexedSegment segment in owner._index.Segments(
                    camera,
                    stream,
                    new DateTimeOffset(Math.Max(start, from.UtcTicks), TimeSpan.Zero),
                    new DateTimeOffset(Math.Min(end, _now) + 1, TimeSpan.Zero)))
                {
                    if (!segment.Open && EndTicks(segment) > from.UtcTicks && seen.Add(segment.Id))
                    {
                        yield return segment;
                    }
                }
            }
        }

        /// <summary>
        /// A stream's figures with the start of its oldest continuous footage. Read a day at a time from the stream's oldest footage: past
        /// the days that hold only event and locked footage, few rows each, the first continuous segment ends the search.
        /// </summary>
        private StreamBudget WithContinuousOldest(StreamBudget budget)
        {
            if (budget.OldestUtc is not { } oldest)
            {
                return budget;
            }

            for (DateTimeOffset from = oldest; from <= now; from += ContinuousSearchStep)
            {
                foreach (IndexedSegment segment in owner._index.Segments(budget.CameraId, budget.Stream, from, from + ContinuousSearchStep))
                {
                    if (_marks.Classify(segment) == Mark.None)
                    {
                        return budget with { ContinuousOldestUtc = segment.Id.StartUtc };
                    }
                }
            }

            return budget;
        }

        /// <summary>
        /// A stream's figures with the event footage it keeps now as its camera's mode counts it, which the storage view
        /// shows: in fixed days the covered event footage younger than the stream's days (one read of those days); in a share the newest
        /// covered event footage within the stream's cap of <paramref name="mainSpace"/> and <paramref name="subSpace"/>, the oldest beyond
        /// it counted as regular as the planner counts it (one read of each event range). Locked and held footage is not event footage
        /// here, nor is footage aged out. Untouched, so null, when the mode keeps none of the stream's or the camera was removed, whose
        /// event footage nothing protects.
        /// </summary>
        private StreamBudget WithEventFootage(StreamBudget budget, long mainSpace, long subSpace)
        {
            string camera = budget.CameraId;
            StreamRole stream = budget.Stream;
            CameraRetention retention = RetentionOf(camera);
            if ((policy.ConfiguredCameras is { } configured && !configured.Contains(camera)) || !EventFootageRules.Covers(retention, stream))
            {
                return budget;
            }

            var kept = new List<IndexedSegment>();
            if (_marks.HasEvents)
            {
                IEnumerable<IndexedSegment> read = retention.EventMode == EventFootageMode.Days
                    ? owner._index.Segments(camera, stream, new DateTimeOffset(Math.Max(0, _now - EventFootageRules.DaysTicks(retention, stream)), TimeSpan.Zero), now)
                    : _marks.EventRanges(camera).SelectMany(range => owner._index.Segments(
                        camera,
                        stream,
                        new DateTimeOffset(range.From, TimeSpan.Zero),
                        new DateTimeOffset(Math.Min(range.To, _now) + 1, TimeSpan.Zero)));
                var seen = new HashSet<SegmentId>();
                foreach (IndexedSegment segment in read)
                {
                    if (!segment.Open
                        && seen.Add(segment.Id)
                        && _marks.Classify(segment) == Mark.Event
                        && EventFootageRules.Protects(retention, stream, _now - EndTicks(segment))
                        && !AgedOut(segment, Mark.Event))
                    {
                        kept.Add(segment);
                    }
                }
            }

            kept.Sort(static (x, y) => x.Id.StartUtc.CompareTo(y.Id.StartUtc));
            long held = kept.Sum(segment => segment.SizeBytes);
            int first = 0;
            if (retention.EventMode == EventFootageMode.Share)
            {
                (long mainCap, long subCap) = EventFootageRules.ShareCaps(retention, mainSpace, subSpace);
                long cap = stream == StreamRole.Main ? mainCap : subCap;
                while (held > cap && first < kept.Count)
                {
                    held -= kept[first++].SizeBytes;
                }
            }

            return budget with { EventUsedBytes = held, EventOldestUtc = first < kept.Count ? kept[first].Id.StartUtc : null };
        }

        private static double Frontier(PriorityQueue<Source, double> heads) => heads.TryPeek(out Source? head, out _) ? head.Head : double.NegativeInfinity;

        private CameraRetention RetentionOf(string camera) =>
            policy.Cameras.TryGetValue(camera, out CameraRetention? retention) ? retention : EventFootageRules.Unconfigured(policy.Global);

        private bool AnyShare() =>
            policy.Global.EventMode == EventFootageMode.Share || policy.Cameras.Values.Any(camera => camera.EventMode == EventFootageMode.Share);

        /// <summary>
        /// How long regular footage of the stream is kept, in ticks: its regular cell, the very target the planner decides by
        /// (<see cref="EventFootageRules.RegularTarget"/>). Under the days strategy the stream's days, under the space strategy the age
        /// limit or no age at all, either shortened by the stream's regular cap (<c>retention.cap_regular_hq</c>, <c>cap_regular_lq</c>),
        /// which is read under both strategies.
        /// </summary>
        private long RegularTarget(string camera, StreamRole stream) =>
            EventFootageRules.RegularTarget(RetentionOf(camera), stream, policy.Strategy);

        /// <summary>
        /// How long footage of the stream that no kept event overlaps, starting at <paramref name="startTicks"/>, is kept, in ticks: its
        /// regular target, cut at the hold window when its camera records Events only and it was recorded since (<see cref="EventFootageRules.Held"/>).
        /// </summary>
        private long UncoveredTarget(string camera, StreamRole stream, long startTicks) =>
            EventFootageRules.Held(RetentionOf(camera), RegularTarget(camera, stream), startTicks);

        /// <summary>
        /// The closed segments of the stream old enough to have aged out, with a second to spare (the planner decides which really has):
        /// those past the regular target, oldest first, and in Events only those recorded since the switch and past the hold window. Footage
        /// recorded before the switch and younger than its target is not read, however long the camera has been in Events only.
        /// </summary>
        private IEnumerable<IndexedSegment> AgedReads(string camera, StreamRole stream)
        {
            long regular = RegularTarget(camera, stream);
            long regularCut = regular == long.MaxValue ? long.MinValue : _now - regular + ExpiryMargin.Ticks;
            if (regular != long.MaxValue)
            {
                foreach (IndexedSegment segment in owner._index.ClosedBefore(camera, stream, new DateTimeOffset(Math.Max(0, regularCut), TimeSpan.Zero)))
                {
                    yield return segment;
                }
            }

            if (RetentionOf(camera) is not { EventsOnlyHold: { } hold, EventsOnlySince: { } since })
            {
                yield break;
            }

            long from = Math.Max(since.UtcTicks, regularCut);
            long to = _now - Math.Max(0, hold.Ticks) + ExpiryMargin.Ticks;
            if (to <= from)
            {
                yield break;
            }

            foreach (IndexedSegment segment in owner._index.Segments(camera, stream, new DateTimeOffset(from, TimeSpan.Zero), new DateTimeOffset(to, TimeSpan.Zero)))
            {
                // The range is what touches it: a segment that starts before it was read above, or was recorded before the switch.
                long start = segment.Id.StartUtc.UtcTicks;
                if (!segment.Open && start >= from && start < to)
                {
                    yield return segment;
                }
            }
        }

        /// <summary>
        /// The planner's expiry: the segment's age from its end has reached its target. Regular footage has its stream's
        /// target (cut at the hold window in Events only), event footage the target its camera's mode gives it
        /// (<see cref="EventFootageRules.Target"/>), locked or held-back footage none.
        /// </summary>
        private bool AgedOut(IndexedSegment segment, Mark mark)
        {
            long target;
            switch (mark)
            {
                case Mark.Locked or Mark.Held:
                    return false;
                case Mark.Event:
                    target = EventFootageRules.Target(RetentionOf(segment.Id.CameraId), segment.Id.Stream, RegularTarget(segment.Id.CameraId, segment.Id.Stream), policy.Strategy);
                    break;
                default:
                    target = UncoveredTarget(segment.Id.CameraId, segment.Id.Stream, segment.Id.StartUtc.UtcTicks);
                    break;
            }

            return _now - EndTicks(segment) >= target;
        }

        /// <summary>
        /// Whether the footage of <paramref name="deletion"/>, ending at <paramref name="endTicks"/>, has aged out by the marks as they are
        /// now: event footage by the target its camera's mode gives it, whatever class the plan gave it.
        /// </summary>
        private bool HasAgedOut(Deletion deletion, long endTicks)
        {
            SegmentId id = deletion.Segment;
            long target = _marks.IsEvent(id.CameraId, id.StartUtc.UtcTicks, endTicks)
                ? EventFootageRules.Target(RetentionOf(id.CameraId), id.Stream, RegularTarget(id.CameraId, id.Stream), policy.Strategy)
                : UncoveredTarget(id.CameraId, id.Stream, id.StartUtc.UtcTicks);

            return _now - endTicks >= target;
        }

        private async Task DeleteAsync(Round round)
        {
            foreach (Deletion[] batch in round.Deletions.Chunk(owner._options.DeleteBatch))
            {
                cancellation.ThrowIfCancellationRequested();
                var ready = new List<Deletion>(batch.Length);
                foreach (Deletion deletion in batch)
                {
                    if (Check(deletion, round.Window[deletion.Segment]))
                    {
                        ready.Add(deletion);
                    }
                }

                if (ready.Count == 0)
                {
                    continue;
                }

                var outcome = new BatchOutcome();
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken token = cancellation;
                ISegmentStore store = owner._store;
                SegmentIndex index = owner._index;
                bool queued = owner._post(() =>
                {
                    try
                    {
                        foreach (Deletion deletion in ready)
                        {
                            if (token.IsCancellationRequested)
                            {
                                break;
                            }

                            // Left out of the lists from before the file goes until its row has gone: a clip that finds the file
                            // missing meanwhile is told retention removed it, not that footage the box keeps is gone.
                            index.Removing(deletion.Segment);
                            try
                            {
                                // Deleting what is not there is not an error, so a row whose file is gone goes too.
                                store.Delete(deletion.Segment);
                                outcome.Gone.Add(deletion);
                            }
                            catch (SegmentStoreException error)
                            {
                                index.NotRemoving(deletion.Segment);
                                outcome.Failed.Add((deletion, CauseOf(error.Failure), error));
                            }
#pragma warning disable CA1031 // A store that breaks its contract must cost a segment, not the writing thread.
                            catch (Exception error)
#pragma warning restore CA1031
                            {
                                index.NotRemoving(deletion.Segment);
                                outcome.Failed.Add((deletion, "other", error));
                            }
                        }
                    }
                    finally
                    {
                        done.TrySetResult();
                    }
                });

                if (!queued)
                {
                    // The writing thread takes no more: the process is ending.
                    _aborted = true;
                    return;
                }

                await done.Task.WaitAsync(cancellation).ConfigureAwait(false);
                foreach ((Deletion deletion, string cause, Exception error) in outcome.Failed)
                {
                    Failed(deletion, cause);
                    if (++_failureLines <= MaxFailureLines)
                    {
                        HostLog.RetentionDeleteFailed(owner._logger, error, deletion.Segment.CameraId, StreamName(deletion.Segment.Stream), SegmentPath.For(deletion.Segment), cause);
                    }
                }

                if (outcome.Gone.Count == 0)
                {
                    continue;
                }

                cancellation.ThrowIfCancellationRequested();
                try
                {
                    owner._index.Removed([.. outcome.Gone.Select(deletion => deletion.Segment)]);
                }
                catch (Exception error) when (error is SqliteException or ObjectDisposedException)
                {
                    // The files are gone and their rows stay: the next pass plans them again, finds no file and removes the rows.
                    // Nothing more is deleted in this pass, for these rows would be counted as kept and more would go for them.
                    HostLog.RetentionRowsNotRemoved(owner._logger, error, outcome.Gone.Count);
                    foreach (Deletion deletion in outcome.Gone)
                    {
                        _failures++;
                        owner._deleteFailures.Add(1, Tags(deletion.Segment, "index"));
                    }

                    _aborted = true;
                    return;
                }

                foreach (Deletion deletion in outcome.Gone)
                {
                    Gone(deletion, round.Window[deletion.Segment]);
                }
            }
        }

        /// <summary>
        /// Whether the file may go as planned. A segment being written never does. A file of the row's size, or none, does.
        /// A file of another size is not what the row describes: it is read for its real length, and footage that the
        /// file shows to be younger than its days is kept. Run off the writing thread.
        /// </summary>
        private bool Check(Deletion deletion, IndexedSegment row)
        {
            if (owner._store.IsWriting(deletion.Segment))
            {
                Failed(deletion, "in_use");
                return false;
            }

            long? length;
            try
            {
                using Stream? file = owner._store.OpenRead(deletion.Segment);
                length = file?.Length;
            }
            catch (SegmentStoreException)
            {
                // The store will say what is wrong when it is asked to delete it.
                return true;
            }

            // A row of no length is what a reconcile writes for a file it could not read: its end is its start, which is
            // too early by up to a whole segment, so the file is asked how long it really is.
            if (length is not { } bytes || (bytes == row.SizeBytes && row.DurationTicks > 0))
            {
                return true;
            }

            if (deletion.Reason == DeletionReason.Expired)
            {
                long fileTicks = SegmentIndex.DurationInFile(owner._store, deletion.Segment) ?? 0;
                long end = deletion.Segment.StartUtc.UtcTicks + (Math.Max(row.DurationTicks, fileTicks) * 1000 / 9);
                if (!HasAgedOut(deletion, end))
                {
                    Failed(deletion, "disagrees");
                    HostLog.RetentionRowDisagrees(owner._logger, deletion.Segment.CameraId, StreamName(deletion.Segment.Stream), SegmentPath.For(deletion.Segment), row.SizeBytes, bytes);
                    return false;
                }
            }

            return true;
        }

        private void Failed(Deletion deletion, string cause)
        {
            _failures++;
            _excluded.Add(deletion.Segment);
            owner._failedAt[deletion.Segment] = now;
            owner._deleteFailures.Add(1, Tags(deletion.Segment, cause));
        }

        private void Gone(Deletion deletion, IndexedSegment row)
        {
            _deleted++;
            _deletedBytes += deletion.Bytes;
            if (deletion.Reason != DeletionReason.Expired)
            {
                (string, StreamRole, FootageClass) stream = (deletion.Segment.CameraId, deletion.Segment.Stream, deletion.Class);
                if (!owner._spaceReach.TryGetValue(stream, out DateTimeOffset reach) || row.EndUtc > reach)
                {
                    owner._spaceReach[stream] = row.EndUtc;
                }
            }

            Forget(deletion);
            _excluded.Add(deletion.Segment);
            owner._failedAt.Remove(deletion.Segment);
            string reason = deletion.Reason switch
            {
                DeletionReason.Expired => "expired",
                DeletionReason.OverBudget => "over_budget",
                _ => "space_pressure",
            };
            string footage = deletion.Class == FootageClass.Event ? "event" : "regular";
            TagList tags = new()
            {
                { "camera", deletion.Segment.CameraId },
                { "stream", StreamName(deletion.Segment.Stream) },
                { "reason", reason },
                { "class", footage },
            };
            owner._segmentsDeleted.Add(1, tags);
            owner._bytesFreed.Add(deletion.Bytes, tags);
            var key = (deletion.Segment.CameraId, StreamName(deletion.Segment.Stream), deletion.Reason, deletion.Class);
            DateTimeOffset end = row.EndUtc;
            if (_groups.TryGetValue(key, out Group? group))
            {
                group.Add(deletion.Bytes, deletion.Segment.StartUtc, end);
            }
            else
            {
                _groups[key] = new Group(deletion.Bytes, deletion.Segment.StartUtc, end);
            }
        }

        private static TagList Tags(SegmentId id, string cause) => new()
        {
            { "camera", id.CameraId },
            { "stream", StreamName(id.Stream) },
            { "cause", cause },
        };
    }

    /// <summary>Whether a segment that failed lately is still to be left alone.</summary>
    private bool Waiting(SegmentId id, DateTimeOffset now)
    {
        if (!_failedAt.TryGetValue(id, out DateTimeOffset at))
        {
            return false;
        }

        if (now - at >= _options.RetryFailedAfter || now < at)
        {
            _failedAt.Remove(id);
            return false;
        }

        return true;
    }

    private sealed record Round(IReadOnlyList<Deletion> Deletions, Dictionary<SegmentId, IndexedSegment> Window, IReadOnlyList<RetentionAlert> Alerts, bool Partial);

    private sealed record Item(IndexedSegment Segment, double Key, bool Countable);

    private sealed class BatchOutcome
    {
        public List<Deletion> Gone { get; } = [];

        public List<(Deletion Deletion, string Cause, Exception Error)> Failed { get; } = [];
    }

    private sealed class Group(long bytes, DateTimeOffset from, DateTimeOffset to)
    {
        public int Count { get; private set; } = 1;

        public long Bytes { get; private set; } = bytes;

        public DateTimeOffset From { get; private set; } = from;

        public DateTimeOffset To { get; private set; } = to;

        public void Add(long bytes, DateTimeOffset from, DateTimeOffset to)
        {
            Count++;
            Bytes += bytes;
            From = from < From ? from : From;
            To = to > To ? to : To;
        }
    }

    /// <summary>One ordered read of rows for the walk, with the key of the row it holds.</summary>
    private sealed class Source(IEnumerator<IndexedSegment> rows, double scale, HashSet<string>? skipMainsOf) : IDisposable
    {
        public double Scale { get; } = scale;

        public IndexedSegment? Current { get; private set; }

        /// <summary>The key by start of the row held: no row after it in this read has a larger one, and the row's own key by end is no larger.</summary>
        public double Head { get; private set; }

        public bool Advance(long now)
        {
            while (rows.MoveNext())
            {
                IndexedSegment segment = rows.Current;
                if (skipMainsOf is not null && segment.Id.Stream == StreamRole.Main && skipMainsOf.Contains(segment.Id.CameraId))
                {
                    continue;
                }

                Current = segment;
                Head = (now - segment.Id.StartUtc.UtcTicks) * Scale;
                return true;
            }

            Current = null;
            return false;
        }

        public void Dispose() => rows.Dispose();
    }

    /// <summary>What the walk took into the window, and which of it may go for space.</summary>
    private sealed class Walk
    {
        private readonly List<Item> _counted = [];
        private HashSet<SegmentId>? _allowed;

        public List<IndexedSegment> Taken { get; } = [];

        public long CountedBytes { get; private set; }

        public int CountedSegments => _counted.Count;

        /// <summary>
        /// Every segment was read and is in the window, protected footage too: the planner's choice stands as it is,
        /// event footage for space included.
        /// </summary>
        public bool Exhausted { get; set; }

        /// <summary>Protected footage met on the walk was more than the window holds, so some of it is outside: the walk is never exhausted.</summary>
        public bool Lossy { get; set; }

        /// <summary>The walk reached its bound before the bytes to free: only a part of the deletions for space is proven.</summary>
        public bool Truncated { get; private set; }

        public void Take(Item item)
        {
            Taken.Add(item.Segment);
            if (item.Countable)
            {
                _counted.Add(item);
                CountedBytes += item.Segment.SizeBytes;
            }
        }

        /// <summary>
        /// Allows, of the regular footage counted, in the planner's order, the part that comes before <paramref name="needed"/>
        /// bytes: that much goes for space whatever else is on the volume. With anything to free, that is never nothing.
        /// </summary>
        public void Truncate(long needed)
        {
            Truncated = true;
            _allowed = [];
            long before = 0;
            foreach (Item item in _counted)
            {
                if (before >= needed)
                {
                    break;
                }

                _allowed.Add(item.Segment.Id);
                before += item.Segment.SizeBytes;
            }
        }

        public bool Allows(Deletion deletion)
        {
            if (Exhausted)
            {
                return true;
            }

            // Event footage goes for space only once no regular footage is left anywhere, which only a whole walk can show.
            if (deletion.Class == FootageClass.Event)
            {
                return false;
            }

            _allowed ??= [.. _counted.Select(item => item.Segment.Id)];
            return _allowed.Contains(deletion.Segment);
        }
    }

    /// <summary>What protects a segment beyond its days, as the planner judges it.</summary>
    internal enum Mark
    {
        /// <summary>Nothing: regular footage.</summary>
        None,

        /// <summary>A counted event's protected range shares an instant with it: kept for the event days.</summary>
        Event,

        /// <summary>A locked range shares an instant with it: never deleted.</summary>
        Locked,

        /// <summary>Its camera has an event or lock row that makes no sense: nothing of the camera is deleted.</summary>
        Held,
    }

    /// <summary>
    /// Events and locks by camera, judged the planner's way: a segment's [start, end) (one of no length counts as the
    /// instant at its start) shares an instant with a closed range [start − pre-roll, end + post-roll] or [start, end].
    /// </summary>
    internal sealed class MarkIndex
    {
        private readonly Dictionary<string, Merged> _locks = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Merged> _events = new(StringComparer.Ordinal);
        private readonly HashSet<string> _heldCameras = new(StringComparer.Ordinal);
        private readonly bool _holdAll;

        public MarkIndex(RetentionMarks marks)
        {
            var locks = new Dictionary<string, List<(long From, long To)>>(StringComparer.Ordinal);
            var events = new Dictionary<string, List<(long From, long To)>>(StringComparer.Ordinal);
            foreach (LockedRange locked in marks.Locked ?? [])
            {
                if (locked.CameraId is null)
                {
                    _holdAll = true;
                }
                else if (locked.EndUtc.UtcTicks < locked.StartUtc.UtcTicks)
                {
                    _heldCameras.Add(locked.CameraId);
                }
                else
                {
                    Add(locks, locked.CameraId, locked.StartUtc.UtcTicks, locked.EndUtc.UtcTicks);
                }
            }

            foreach (RecordedEvent recorded in marks.Events ?? [])
            {
                if (!recorded.Counted)
                {
                    continue;
                }

                if (recorded.CameraId is null)
                {
                    _holdAll = true;
                }
                else if (recorded.PreRoll < TimeSpan.Zero || recorded.PostRoll < TimeSpan.Zero || (recorded.EndUtc is { } end && end.UtcTicks < recorded.StartUtc.UtcTicks))
                {
                    _heldCameras.Add(recorded.CameraId);
                }
                else
                {
                    long start = recorded.StartUtc.UtcTicks;
                    long from = start < recorded.PreRoll.Ticks ? 0 : start - recorded.PreRoll.Ticks;
                    long to = recorded.EndUtc is { } until ? Capped(until.UtcTicks, recorded.PostRoll.Ticks) : long.MaxValue;
                    Add(events, recorded.CameraId, from, to);
                }
            }

            // Sorted and merged once, so a segment is judged by a binary search however many ranges there are.
            foreach ((string camera, List<(long From, long To)> list) in locks)
            {
                _locks[camera] = new Merged(list);
            }

            foreach ((string camera, List<(long From, long To)> list) in events)
            {
                _events[camera] = new Merged(list);
            }

        }

        /// <summary>Whether any camera has event footage.</summary>
        public bool HasEvents => _events.Count > 0;

        /// <summary>A camera's counted event ranges, merged and oldest first; an open one ends at <see cref="long.MaxValue"/>.</summary>
        public IEnumerable<(long From, long To)> EventRanges(string camera) =>
            _events.TryGetValue(camera, out Merged? merged) ? merged.Ranges() : [];

        /// <summary>Whether a segment shares an instant with the range of a counted event (locked or not).</summary>
        public bool IsEvent(IndexedSegment segment) => IsEvent(segment.Id.CameraId, segment.Id.StartUtc.UtcTicks, EndTicks(segment));

        /// <summary>Whether [start, end) of a camera's footage shares an instant with the range of a counted event.</summary>
        public bool IsEvent(string camera, long start, long end) => Overlaps(_events, camera, start, end > start ? end : Capped(start, 1));

        public Mark Classify(IndexedSegment segment)
        {
            string camera = segment.Id.CameraId;
            long start = segment.Id.StartUtc.UtcTicks;
            long end = EndTicks(segment);
            end = end > start ? end : Capped(start, 1);
            if (Overlaps(_locks, camera, start, end))
            {
                return Mark.Locked;
            }

            if (_holdAll || _heldCameras.Contains(camera))
            {
                return Mark.Held;
            }

            return Overlaps(_events, camera, start, end) ? Mark.Event : Mark.None;
        }

        private static bool Overlaps(Dictionary<string, Merged> ranges, string camera, long start, long end) =>
            ranges.TryGetValue(camera, out Merged? merged) && merged.Overlaps(start, end);

        /// <summary>One camera's closed ranges, sorted and merged into disjoint ones.</summary>
        private sealed class Merged
        {
            private readonly long[] _from;
            private readonly long[] _to;

            public Merged(List<(long From, long To)> ranges)
            {
                ranges.Sort(static (x, y) => x.From != y.From ? x.From.CompareTo(y.From) : x.To.CompareTo(y.To));
                var from = new List<long>(ranges.Count);
                var to = new List<long>(ranges.Count);
                foreach ((long rangeFrom, long rangeTo) in ranges)
                {
                    if (to.Count > 0 && rangeFrom <= to[^1])
                    {
                        to[^1] = Math.Max(to[^1], rangeTo);
                    }
                    else
                    {
                        from.Add(rangeFrom);
                        to.Add(rangeTo);
                    }
                }

                _from = [.. from];
                _to = [.. to];
            }

            /// <summary>Whether [start, end) shares an instant with a range: the first range that ends at or after start must begin before end.</summary>
            public bool Overlaps(long start, long end)
            {
                int low = 0;
                int high = _to.Length;
                while (low < high)
                {
                    int middle = low + ((high - low) / 2);
                    if (_to[middle] >= start)
                    {
                        high = middle;
                    }
                    else
                    {
                        low = middle + 1;
                    }
                }

                return low < _to.Length && _from[low] < end;
            }

            /// <summary>The disjoint ranges, oldest first.</summary>
            public IEnumerable<(long From, long To)> Ranges()
            {
                for (int i = 0; i < _from.Length; i++)
                {
                    yield return (_from[i], _to[i]);
                }
            }
        }

        private static long Capped(long value, long add) => value > long.MaxValue - add ? long.MaxValue : value + add;

        private static void Add(Dictionary<string, List<(long From, long To)>> ranges, string camera, long from, long to)
        {
            if (!ranges.TryGetValue(camera, out List<(long From, long To)>? list))
            {
                ranges[camera] = list = [];
            }

            list.Add((from, to));
        }
    }
}
