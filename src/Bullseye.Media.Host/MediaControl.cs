using System.Diagnostics.Metrics;
using System.Globalization;
using Bullseye.Diagnostics;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>What the media core knew of its own start that its status reports: the saved configuration that could not be read, the index that was moved aside.</summary>
/// <param name="SavedConfigurationUnreadable">The saved configuration was there and could not be used, so the core started with nothing.</param>
/// <param name="IndexSetAside">Where the index that could not be used was moved; null when none was.</param>
public sealed record ServeStart(bool SavedConfigurationUnreadable, string? IndexSetAside)
{
    public static ServeStart Clean { get; } = new(false, null);
}

/// <summary>
/// The answer to a request that is right but cannot be answered now: the core is stopping, the index keeps no answer
/// yet. The gRPC service makes it UNAVAILABLE, which the control plane asks again after.
/// </summary>
public sealed class MediaCoreNotReadyException(string message) : Exception(message);

/// <summary>
/// What the control plane can ask of the media core, without the transport. The gRPC service is a thin shell over this,
/// so all of it is tested without a socket. A request that cannot be used throws <see cref="ArgumentException"/> whose
/// message is the reason, in plain words without an address or a login, and changes nothing; one that cannot be
/// answered now throws <see cref="MediaCoreNotReadyException"/>.
/// <para>
/// A configuration that is applied is saved, as it runs (<see cref="MediaCore.Configuration"/>, with what was refused or
/// kept as it ran), read inside the save's own lock so a later configuration is never overwritten by an earlier one.
/// </para>
/// </summary>
public sealed class MediaControl
{
    /// <summary>Two ranges of footage closer than this are one in the coverage.</summary>
    private static readonly TimeSpan JoinWithin = TimeSpan.FromSeconds(1);

    /// <summary>The most ranges one footage lookup answers.</summary>
    internal const int MaxFootageCount = 10;

    /// <summary>The most reads of the index one footage lookup makes past ranges that drops took whole.</summary>
    internal const int FootagePasses = 4;

    /// <summary>How long a slow disk or failing writes are still said after the last time they were seen.</summary>
    internal static readonly TimeSpan AlertLinger = TimeSpan.FromMinutes(5);

    /// <summary>How long a rebuilt index is said, at least, after the start: until it accounts for everything, and an hour.</summary>
    internal static readonly TimeSpan IndexRebuiltShown = TimeSpan.FromHours(1);

    private readonly MediaCore _core;
    private readonly AppliedConfigurationFile _saved;
    private readonly PreviewStreams _previews;
    private readonly Func<RetentionReport?> _retention;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ServeStart _start;
    private readonly DateTimeOffset _startedAt;
    private readonly Lock _saveGate = new();
    private readonly EventFootageFile _eventFootageFile;
    private readonly Lock _eventFootageGate = new();
    private readonly CpuMeter _cpu;
    private readonly Counter<long> _pushes;
    private readonly Counter<long> _saves;

    // What the status remembers between two calls: since when each alert has been, and when each stream's writes last failed.
    private readonly Lock _statusGate = new();
    private Dictionary<(string Kind, string Camera), DateTimeOffset> _since = [];
    private Dictionary<(string What, string Camera, StreamRole Role), (long Count, DateTimeOffset At, DateTimeOffset Since)> _growing = [];
    private bool _savedUnreadable;
    private bool _saveFailing;

    public MediaControl(MediaCore core, AppliedConfigurationFile saved, PreviewStreams previews, Func<RetentionReport?> retention, ILogger logger)
        : this(core, saved, previews, retention, logger, TimeProvider.System, ServeStart.Clean)
    {
    }

    public MediaControl(MediaCore core, AppliedConfigurationFile saved, PreviewStreams previews, Func<RetentionReport?> retention, ILogger logger, TimeProvider time, ServeStart start)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(previews);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(start);
        _core = core;
        _saved = saved;
        _previews = previews;
        _retention = retention;
        _logger = logger;
        _time = time;
        _start = start;
        _startedAt = time.GetUtcNow();
        _cpu = new CpuMeter(time);
        _savedUnreadable = start.SavedConfigurationUnreadable;
        _eventFootageFile = EventFootageFile.Beside(saved, logger);

        // On the core's meter: no tag holds an address, a login or anything a camera said.
        _pushes = core.Meter.CreateCounter<long>("bullseye.serve.pushes", unit: "{configuration}", description: "Configurations the control plane sent, by what became of each: applied, superseded, older_version, refused (whole) or not_ready.");
        _saves = core.Meter.CreateCounter<long>("bullseye.serve.saves", unit: "{save}", description: "Saves of the configuration that runs, by outcome: saved or failed.");
        core.Meter.CreateObservableGauge("bullseye.serve.previews", () => (long)previews.Count, unit: "{preview}", description: "The wizard's previews that run.");
    }

    /// <summary>Why the analysis feed cannot be had now (its socket, the AI host's key), for the status's alert; null when it can, or for no feed.</summary>
    internal Func<string?>? FeedProblem { get; init; }

    /// <summary>The run journal whose pending outages the status offers and AcknowledgeOutages drops; null where none is kept.</summary>
    internal RunJournalService? Journal { get; init; }
    /// <summary>The live audio transcodes, whose figures each stream's status carries; none are listed without them.</summary>
    internal AudioTranscodes? AudioTranscodes { get; init; }

    /// <summary>
    /// Where the analysis feed finds a camera's stream: whether the configuration that runs has the camera
    /// and the stream, and the hub of the pipeline that runs it now. A stream that is started again is a new pipeline with
    /// a new hub, so the feed asks again each time its subscription ends. Reads only; subscribes to nothing.
    /// </summary>
    internal FeedStream FeedStreamOf(string cameraId, StreamRole role)
    {
        CoreCamera? camera = _core.Configuration.Cameras.FirstOrDefault(candidate => string.Equals(candidate.Id, cameraId, StringComparison.Ordinal));
        if (camera is null)
        {
            return new FeedStream(FeedStreamState.NoCamera);
        }

        if (!camera.Streams.Any(stream => stream.Role == role))
        {
            return new FeedStream(FeedStreamState.NoStream);
        }

        StreamPipeline? pipeline = _core.Streams.FirstOrDefault(candidate => string.Equals(candidate.CameraId, cameraId, StringComparison.Ordinal) && candidate.Role == role);
        return pipeline is null ? new FeedStream(FeedStreamState.NotRunning) : new FeedStream(FeedStreamState.Running, pipeline.Hub);
    }

    /// <summary>
    /// The picture size of a camera's main stream as its running pipeline last saw it, null when it runs no main stream or
    /// has shown no keyframe yet: the shape the analysis gives the camera's sub stream. Reads only; subscribes to nothing.
    /// </summary>
    internal PictureSize? MainPictureOf(string cameraId)
    {
        StreamPipeline? pipeline = _core.Streams.FirstOrDefault(candidate => string.Equals(candidate.CameraId, cameraId, StringComparison.Ordinal) && candidate.Role == StreamRole.Main);
        return pipeline?.Picture is { } picture ? new PictureSize(picture.Width, picture.Height) : null;
    }

    /// <summary>
    /// Applies <paramref name="desired"/> and, when it was applied, saves what runs. A configuration whose shared part
    /// cannot be run is refused whole (<see cref="ArgumentException"/>); a camera that cannot be run is refused alone, in
    /// the reply. A save that fails is logged and does not undo the apply: the configuration runs.
    /// </summary>
    /// <exception cref="ArgumentException">Refused whole; nothing was changed.</exception>
    /// <exception cref="MediaCoreNotReadyException">The core is not running, or stopped meanwhile: whether it runs is not known, and the control plane pushes again at the next start.</exception>
    public async Task<Wire.ApplyReply> ApplyAsync(Wire.DesiredConfiguration desired)
    {
        ArgumentNullException.ThrowIfNull(desired);
        Wire.ContractLog.Configuration(_logger, desired);
        CoreConfiguration wanted = WireMapping.ToCore(desired, _core.Configuration.GopCacheBytes, out IReadOnlyList<string> problems, out IReadOnlyList<CameraHold> holds);
        if (problems.Count > 0)
        {
            throw Refused(desired.Version, string.Join(" ", problems));
        }

        ApplyResult result;
        try
        {
            result = await _core.ApplyAsync(wanted, holds).ConfigureAwait(false);
        }
        catch (ArgumentException error)
        {
            throw Refused(desired.Version, ReasonOf(error));
        }
        catch (InvalidOperationException)
        {
            Count(_pushes, "not_ready");
            throw new MediaCoreNotReadyException("The media core is not running; the configuration may not have been applied.");
        }

        Count(_pushes, result.Outcome switch
        {
            ApplyOutcome.Applied => "applied",
            ApplyOutcome.Superseded => "superseded",
            _ => "older_version",
        });

        if (result.Outcome == ApplyOutcome.Applied)
        {
            Save();
        }

        var reply = new Wire.ApplyReply
        {
            AppliedVersion = result.Version,
            Outcome = result.Outcome switch
            {
                ApplyOutcome.Applied => Wire.ApplyOutcome.Applied,
                ApplyOutcome.Superseded => Wire.ApplyOutcome.Superseded,
                _ => Wire.ApplyOutcome.OlderVersion,
            },
            StreamsStarted = result.Started,
            StreamsStopped = result.Stopped,
            StreamsRestarted = result.Restarted,
        };
        reply.Refused.AddRange(result.Refused.Select(refusal => new Wire.CameraRefusal { CameraId = refusal.CameraId, Reason = refusal.Reason }));
        return reply;
    }

    /// <summary>
    /// Holds <paramref name="footage"/> as the event footage set, whole, for the next retention pass, and saves it beside the
    /// configuration. A set that cannot be used is refused whole (<see cref="ArgumentException"/>) and the set held before
    /// stays. A save that fails is logged and does not undo the set: it holds until the process ends, and a core started
    /// again from the file saved before reports that set's digest, so the control plane sends this one again.
    /// </summary>
    /// <exception cref="ArgumentException">Refused whole; nothing was changed.</exception>
    public Wire.EventFootageReply SetEventFootage(Wire.EventFootage footage)
    {
        ArgumentNullException.ThrowIfNull(footage);
        if (WireMapping.ToCore(footage, out string? problem) is not { } set)
        {
            HostLog.EventFootageRefused(_logger, problem!);
            throw new ArgumentException(problem);
        }

        lock (_eventFootageGate)
        {
            _core.HoldEventFootage(set);
            HostLog.EventFootageHeld(_logger, set.Cameras.Count, set.Events.Count);
            try
            {
                _eventFootageFile.Save(set, _core.DroppedEventFootage());
            }
#pragma warning disable CA1031 // The set holds whatever the save did: the answer is success, and the failure is told.
            catch (Exception error)
#pragma warning restore CA1031
            {
                HostLog.EventFootageNotSaved(_logger, error, _eventFootageFile.FilePath);
            }
        }

        return new Wire.EventFootageReply();
    }

    /// <summary>
    /// Connects again to the streams of a camera that stopped for good (<see cref="MediaCore.RetryAsync"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The id is not a camera id.</exception>
    /// <exception cref="MediaCoreNotReadyException">The core is not running.</exception>
    public async Task<Wire.RetryCameraReply> RetryCameraAsync(Wire.RetryCameraRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!SegmentPath.IsValidCameraId(request.CameraId))
        {
            throw new ArgumentException("The camera id is missing or is not a camera id.");
        }

        try
        {
            return new Wire.RetryCameraReply { StreamsRestarted = await _core.RetryAsync(request.CameraId).ConfigureAwait(false) };
        }
        catch (InvalidOperationException)
        {
            throw new MediaCoreNotReadyException("The media core is not running.");
        }
    }

    /// <summary>
    /// Deletes the footage of a deleted camera (<see cref="RetentionExecutor.DeleteCameraFootageAsync"/>); null where the
    /// media core keeps no recordings.
    /// </summary>
    internal Func<string, IReadOnlyList<LockedRange>, bool, CancellationToken, Task<CameraFootageDeletion>>? CameraFootage { get; init; }

    /// <summary>
    /// Deletes the footage of a camera the configuration does not have, except the kept ranges; with dry_run, says what
    /// would go. Refused (<see cref="ArgumentException"/>) for an id that is not a camera id, for a camera the configuration
    /// has, running, kept as it runs or refused, and for a kept range of another camera or of no length.
    /// </summary>
    public async Task<Wire.DeleteCameraFootageReply> DeleteCameraFootageAsync(Wire.DeleteCameraFootageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cameraId = request.CameraId;
        if (!SegmentPath.IsValidCameraId(cameraId))
        {
            throw new ArgumentException("The camera id is missing or is not a camera id.");
        }

        if (_core.Configuration.Cameras.Any(camera => string.Equals(camera.Id, cameraId, StringComparison.Ordinal))
            || _core.Cameras.Any(camera => string.Equals(camera.CameraId, cameraId, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The camera is configured: only the footage of a deleted camera can be deleted.");
        }

        var keep = new List<LockedRange>(request.Keep.Count);
        foreach (Wire.LockedRange range in request.Keep)
        {
            if (!string.Equals(range.CameraId, cameraId, StringComparison.Ordinal))
            {
                throw new ArgumentException("A kept range names another camera.");
            }

            if (range.StartUnixMs < 0 || range.EndUnixMs <= range.StartUnixMs || range.EndUnixMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                throw new ArgumentException("A kept range must be a time that ends after it starts.");
            }

            // The wire's end is exclusive; a kept range ends at the last millisecond kept, as a lock does.
            keep.Add(new LockedRange(cameraId, DateTimeOffset.FromUnixTimeMilliseconds(range.StartUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(range.EndUnixMs).AddMilliseconds(-1)));
        }

        if (CameraFootage is not { } delete)
        {
            throw new MediaCoreNotReadyException("This media core keeps no recordings to delete.");
        }

        CameraFootageDeletion done = await delete(cameraId, keep, request.DryRun, cancellation).ConfigureAwait(false);
        return new Wire.DeleteCameraFootageReply
        {
            Segments = done.Segments,
            DeletedBytes = done.DeletedBytes,
            KeptSegments = done.KeptSegments,
            KeptBytes = done.KeptBytes,
            DeleteFailures = done.Failures,
            LeftSegments = done.LeftSegments,
            LeftBytes = done.LeftBytes,
            Stopped = done.Stopped,
        };
    }

    /// <summary>Drops the outages with these ids from the status for good; an id that is not held is ignored.</summary>
    public Wire.AcknowledgeOutagesReply AcknowledgeOutages(Wire.AcknowledgeOutagesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Journal?.Acknowledge([.. request.Ids]);
        return new Wire.AcknowledgeOutagesReply();
    }

    /// <summary>What runs, every stream's state and measurements, the storage figures and what is wrong now.</summary>
    public Wire.StatusReply Status()
    {
        DateTimeOffset now = _time.GetUtcNow();
        var reply = new Wire.StatusReply
        {
            AppliedVersion = _core.Configuration.Version,
            WorkingSetBytes = Environment.WorkingSet,
            ContractRevision = Wire.ContractRevision.Current,
            StartedUnixMs = _core.StartedAt.ToUnixTimeMilliseconds(),
            EventFootageDigest = Google.Protobuf.ByteString.CopyFrom(_core.EventFootage.Digest),
        };
        if (Journal is { } journal)
        {
            foreach (Outage outage in journal.Pending)
            {
                reply.Outages.Add(new Wire.Outage
                {
                    Id = outage.Id,
                    StartUnixMs = outage.StartUtc.ToUnixTimeMilliseconds(),
                    EndUnixMs = outage.EndUtc.ToUnixTimeMilliseconds(),
                    Reason = outage.Reason switch
                    {
                        OutageReason.Stopped => Wire.OutageReason.Stopped,
                        OutageReason.Updated => Wire.OutageReason.Updated,
                        OutageReason.LostPower => Wire.OutageReason.LostPower,
                        OutageReason.StoppedUnexpectedly => Wire.OutageReason.StoppedUnexpectedly,
                        _ => Wire.OutageReason.Unspecified,
                    },
                    FromVersion = outage.FromVersion ?? string.Empty,
                    ToVersion = outage.ToVersion ?? string.Empty,
                });
            }
        }

        WriteQueueUsage queue = _core.Budget.Snapshot();
        reply.WriteQueueUsedBytes = queue.UsedBytes;
        reply.WriteQueueBudgetBytes = queue.TotalBytes;
        DiskWriteTotals writes = _core.DiskWrites.Snapshot();
        reply.DiskWrites = writes.Writes;
        reply.DiskWriteSeconds = writes.Seconds;

        (double? processCpu, double? systemCpu) = _cpu.Read();
        if (processCpu is { } process)
        {
            reply.ProcessCpuPercent = process;
        }

        if (systemCpu is { } machine)
        {
            reply.SystemCpuPercent = machine;
        }

        var alerts = new List<(Wire.Alert Alert, DateTimeOffset? Since)>();
        IReadOnlyList<StreamStatus> streams = _core.Status(AudioTranscodes);
        Dictionary<(string What, string Camera, StreamRole Role), DateTimeOffset?> growing = Growing(streams, now);
        foreach (StreamStatus stream in streams)
        {
            reply.Streams.Add(Wired(stream));
            string role = stream.Role == StreamRole.Main ? "main" : "sub";
            if (stream.StoppedReason is { } stopped)
            {
                // The reason may carry what the camera said, and the control plane shows it as it is: plain text, never
                // markup, and masked like an address in a log line in case a camera ever puts a login in what it says.
                alerts.Add((Alert("stream-stopped", Wire.AlertSeverity.Error, $"The {role} stream stopped and is not received until its address or login changes or it is tried again: {SecretRedactor.RedactAddress(stopped)}", stream.CameraId), null));
            }

            if (growing[("storage", stream.CameraId, stream.Role)] is { } failingSince)
            {
                alerts.Add((Alert("storage-failing", Wire.AlertSeverity.Error, $"Segments of the {role} stream could not be written to the recordings location.", stream.CameraId), failingSince));
            }

            if (stream.ClockCorrection.IsActive)
            {
                // Info: nothing is wrong with the recording, the camera's clock is. Raised for as long as the correction goes on, for the
                // camera's health; the control plane logs it once per stream from the stream's clock fields, never as an open problem.
                string what = stream.ClockCorrection.Mode == ClockCorrectionMode.ArrivalStamped
                    ? $"{stream.CameraId}/{role}: the camera's clock does not keep a steady rate, so its frames are stamped by the time they arrive."
                    : string.Create(CultureInfo.InvariantCulture, $"{stream.CameraId}/{role}: the camera's clock runs at {stream.ClockCorrection.MediaRate:0.00}× real time; its timestamps are corrected so the footage keeps pace with real time.");
                alerts.Add((Alert("camera-clock-rate-corrected", Wire.AlertSeverity.Info, what, stream.CameraId), null));
            }

            if (growing[("budget", stream.CameraId, stream.Role)] is { } tooLargeSince)
            {
                alerts.Add((Alert("write-queue-budget-too-small", Wire.AlertSeverity.Warning, $"Frames of the {role} stream are larger than the write-queue budget can hold, so they are dropped: raise the write-queue budget in the recorder settings, or leave it unset.", stream.CameraId), tooLargeSince));
            }
        }

        foreach (IGrouping<string, StreamStatus> camera in streams.GroupBy(stream => stream.CameraId, StringComparer.Ordinal))
        {
            // Raised while a stream drops, and for a while after its last drop ended, so it does not flap on a disk at its limit.
            SlowDiskState[] slow = [.. camera.Select(stream => stream.SlowDisk).Where(state => state.Dropping || (state.LastDropEnded is { } ended && now - ended <= AlertLinger))];
            if (slow.Length > 0)
            {
                DateTimeOffset? since = slow.Select(state => state.SlowSince ?? state.DroppingSince).Where(at => at is not null).Min();
                alerts.Add((Alert("disk-too-slow", Wire.AlertSeverity.Warning, "The disk is too slow for this camera: frames were dropped, and the timeline marks where.", camera.Key), since));
            }
        }

        foreach (AppliedCamera camera in _core.Cameras)
        {
            var state = new Wire.CameraState { CameraId = camera.CameraId, RefusedReason = camera.RefusedReason ?? string.Empty };
            if (camera.RunsVersion is { } runs)
            {
                state.RunsVersion = runs;
            }

            reply.Cameras.Add(state);
        }

        SegmentIndex? index = _core.Index;
        if (_start.IndexSetAside is not null && (index is { IsComplete: false } || now - _startedAt < IndexRebuiltShown))
        {
            alerts.Add((Alert("index-rebuilt", Wire.AlertSeverity.Warning, "The index of the recordings could not be used and was moved aside; a new one is being made from the files.", string.Empty), _startedAt));
        }

        if (index is { IsComplete: false } && _core.IndexReconcileFailing)
        {
            alerts.Add((Alert("index-incomplete", Wire.AlertSeverity.Warning, "Part of the recordings location could not be listed, so the index of the recordings does not account for everything there; footage there is kept, and old footage is deleted by age only.", string.Empty), null));
        }

        if (FeedProblem?.Invoke() is { } feedProblem)
        {
            alerts.Add((Alert("analysis-feed-unavailable", Wire.AlertSeverity.Warning, $"The recorder records as before, but cannot pass video to detection: {feedProblem}. The installation guide says what to check.", string.Empty), null));
        }

        if (Volatile.Read(ref _saveFailing))
        {
            alerts.Add((Alert("configuration-not-saved", Wire.AlertSeverity.Warning, "The recorder runs the newest settings but could not save them, so it would start with older ones.", string.Empty), null));
        }

        if (Volatile.Read(ref _savedUnreadable))
        {
            alerts.Add((Alert("saved-configuration-unreadable", Wire.AlertSeverity.Error, "The configuration the recorder saved could not be read at its start, so it recorded nothing until the control plane sent its configuration.", string.Empty), _startedAt));
        }

        if (_retention() is { } report)
        {
            Storage(reply, report, index);
            alerts.AddRange(RetentionAlerts(report));
        }

        Since(reply, alerts, now);
        return reply;
    }

    /// <summary>Where footage of one camera is, per stream, and where it was dropped, in Unix milliseconds.</summary>
    /// <exception cref="ArgumentException">The camera id or the range cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index.</exception>
    public Wire.CoverageReply Coverage(Wire.CoverageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (SegmentIndex index, DateTimeOffset from, DateTimeOffset to) = Range(request.CameraId, request.FromUnixMs, request.ToUnixMs);
        var reply = new Wire.CoverageReply();

        // Clipped to the range asked, like the footage. A drop is a hole in its stream's footage, also where the segment
        // around it went on (a drop inside one segment) or the joining of neighbours bridged it.
        IReadOnlyList<DropRange> drops = [.. index.Drops(request.CameraId, from, to)
            .Select(drop => drop with { Start = drop.Start < from ? from : drop.Start, End = drop.End > to ? to : drop.End })
            .Where(drop => drop.End > drop.Start)];
        foreach (StreamRole role in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
        {
            var stream = new Wire.StreamCoverage { Role = WireMapping.ToWire(role) };
            IReadOnlyList<TimeRange> footage = index.Coverage(request.CameraId, role, from, to, JoinWithin);
            stream.Ranges.AddRange(Without(footage, drops.Where(drop => drop.Stream == role).Select(drop => new TimeRange(drop.Start, drop.End))).Select(Wired));
            reply.Streams.Add(stream);
        }

        // A stall is a hole in its stream's footage (cut out above), not a drop: it is not told as one.
        reply.Drops.AddRange(drops.Where(drop => drop.Cause != DropCause.Stall).Select(drop => new Wire.DroppedRange
        {
            Role = WireMapping.ToWire(drop.Stream),
            Range = Wired(new TimeRange(drop.Start, drop.End)),
            Cause = drop.Cause switch
            {
                DropCause.StorageFailure => Wire.DropCause.StorageFailure,
                DropCause.WriterBehind => Wire.DropCause.WriterBehind,
                DropCause.GroupRefused => Wire.DropCause.GroupRefused,
                DropCause.GroupOversize => Wire.DropCause.GroupOversize,
                DropCause.LoneKeyframe => Wire.DropCause.LoneKeyframe,
                _ => Wire.DropCause.Unspecified,
            },
        }));
        return reply;
    }

    /// <summary>
    /// Where footage of one stream is next from a moment on, in Unix milliseconds: one bounded read of the index
    /// (<see cref="SegmentIndex.NextFootage"/>), joined and with drops cut out as in <see cref="Coverage"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The camera id, the role, the moment or the count cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index.</exception>
    public Wire.FootageReply NextFootage(Wire.NextFootageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (SegmentIndex index, StreamRole role, DateTimeOffset after) = Lookup(request.CameraId, request.Role, request.AfterUnixMs, request.Count);
        return Footage(index, request.CameraId, role, request.Count, after, nearestLast: false, (from, count) => index.NextFootage(request.CameraId, role, from, count, JoinWithin));
    }

    /// <summary>Where footage of one stream was last before a moment, in Unix milliseconds: the mirror of <see cref="NextFootage"/>.</summary>
    /// <exception cref="ArgumentException">The camera id, the role, the moment or the count cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index.</exception>
    public Wire.FootageReply PreviousFootage(Wire.PreviousFootageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (SegmentIndex index, StreamRole role, DateTimeOffset before) = Lookup(request.CameraId, request.Role, request.BeforeUnixMs, request.Count);
        return Footage(index, request.CameraId, role, request.Count, before, nearestLast: true, (from, count) => index.PreviousFootage(request.CameraId, role, from, count, JoinWithin));
    }

    /// <summary>The oldest start and the newest end of each stream's footage of one camera, in Unix milliseconds, from the index.</summary>
    /// <exception cref="ArgumentException">The camera id cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index.</exception>
    public Wire.ExtentReply Extent(Wire.ExtentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (SegmentIndex index, _, _) = Range(request.CameraId, 0, 0);
        var reply = new Wire.ExtentReply();
        reply.Streams.AddRange(index.Extent(request.CameraId).Select(extent => new Wire.StreamExtent
        {
            Role = WireMapping.ToWire(extent.Stream),
            Range = Wired(new TimeRange(extent.Oldest, extent.Newest)),
        }));
        return reply;
    }

    /// <summary>The most boundaries (so one fewer buckets) <see cref="FootageDays"/> takes.</summary>
    internal const int MaxDayBoundaries = 32;

    /// <summary>
    /// The footage of one camera per bucket of time, both streams, from one pass over the index's rows of each stream
    /// (<see cref="SegmentIndex.Days"/>). The buckets come from the caller: this core knows no time zone.
    /// </summary>
    /// <exception cref="ArgumentException">The camera id or the boundaries cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index.</exception>
    public Wire.FootageDaysReply FootageDays(Wire.FootageDaysRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        int count = request.BoundariesUnixMs.Count;
        if (count is < 2 or > MaxDayBoundaries)
        {
            throw new ArgumentException("There must be 2 to 32 boundaries.");
        }

        long max = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
        for (int i = 0; i < count; i++)
        {
            long at = request.BoundariesUnixMs[i];
            if (at < 0 || at > max || (i > 0 && at <= request.BoundariesUnixMs[i - 1]))
            {
                throw new ArgumentException("The boundaries must be times that are not negative and strictly ascending.");
            }
        }

        (SegmentIndex index, _, _) = Range(request.CameraId, 0, 0);
        DateTimeOffset[] boundaries = [.. request.BoundariesUnixMs.Select(DateTimeOffset.FromUnixTimeMilliseconds)];
        long begun = _time.GetTimestamp();
        var reply = new Wire.FootageDaysReply();
        for (int day = 0; day < count - 1; day++)
        {
            reply.Days.Add(new Wire.FootageDay());
        }

        foreach (StreamRole role in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
        {
            IReadOnlyList<DayStream> days = index.Days(request.CameraId, role, boundaries, JoinWithin);
            for (int day = 0; day < days.Count; day++)
            {
                DayStream stream = days[day];
                reply.Days[day].Streams.Add(new Wire.FootageDayStream
                {
                    Role = WireMapping.ToWire(role),
                    RecordedMs = stream.RecordedMs,
                    Holes = stream.Holes,
                    DroppedMs = stream.DroppedMs,
                    FirstUnixMs = stream.First?.ToUnixTimeMilliseconds() ?? 0,
                    LastUnixMs = stream.Last?.ToUnixTimeMilliseconds() ?? 0,
                });
            }
        }

        long milliseconds = (long)_time.GetElapsedTime(begun).TotalMilliseconds;
        HostLog.FootageDaysRead(_logger, request.CameraId, count - 1, milliseconds);
        return reply;
    }

    /// <summary>
    /// The segments of one stream that overlap the range, oldest first, the one being written included. While the index
    /// does not yet account for everything on the volume, a caller that set <c>accept_incomplete</c> (playback) gets the
    /// segments indexed so far with <c>index_incomplete</c> set; any other caller gets no answer
    /// (<see cref="MediaCoreNotReadyException"/>), never an empty one: the control plane gives a deleted camera's id out
    /// again on an empty answer.
    /// </summary>
    /// <exception cref="ArgumentException">The camera id, the role or the range cannot be used.</exception>
    /// <exception cref="MediaCoreNotReadyException">This core keeps no index, or the index is not complete yet and a partial list was not accepted.</exception>
    public Wire.SegmentsReply Segments(Wire.SegmentsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (WireMapping.ToDomain(request.Role) is not { } role)
        {
            throw new ArgumentException("The role of the stream must be main or sub.");
        }

        (SegmentIndex index, DateTimeOffset from, DateTimeOffset to) = Range(request.CameraId, request.FromUnixMs, request.ToUnixMs);
        if (!index.IsComplete && !request.AcceptIncomplete)
        {
            throw new MediaCoreNotReadyException("The index of the recordings does not yet account for everything on the volume; ask again later.");
        }

        // A range that ends before the moment the index lacks nothing before is whole while the reconcile still runs: a clip
        // of earlier footage is not held up by a listing of the whole volume. Only for a caller that takes a partial list
        // (playback, a clip): one that does not (the release of a deleted camera's id) still waits for the whole index.
        bool complete = index.IsComplete || (index.WholeBefore is { } whole && to <= whole);

        var reply = new Wire.SegmentsReply { IndexIncomplete = !complete };
        IReadOnlyDictionary<DateTimeOffset, SegmentAudioSummary> audio = index.AudioIn(request.CameraId, role, from, to);
        foreach (IndexedSegment segment in index.Segments(request.CameraId, role, from, to))
        {
            // A reader of footage (it takes a partial list) is not given a segment retention is deleting: its file may be gone
            // while its row stays. The release of an id (it does not) sees every row, as long as one stays.
            if (request.AcceptIncomplete && index.IsRemoving(segment.Id))
            {
                continue;
            }

            var listed = new Wire.Segment
            {
                StartUnixMs = segment.Id.StartUtc.ToUnixTimeMilliseconds(),
                DurationMs = segment.DurationTicks / 90,
                SizeBytes = segment.SizeBytes,
                Open = segment.Open,
            };
            if (audio.TryGetValue(segment.Id.StartUtc, out SegmentAudioSummary? sound))
            {
                listed.AudioCodec = sound.Format.Codec;
                listed.AudioSampleRate = sound.Format.SampleRate;
                listed.AudioChannels = sound.Format.Channels;
                if (sound.ExpiredAt is { } expired)
                {
                    listed.AudioExpiredUnixMs = expired.ToUnixTimeMilliseconds();
                }
            }

            reply.Segments.Add(listed);
        }

        return reply;
    }

    /// <summary>Starts the streams of a camera that is being adopted and answers with what each showed within the wait.</summary>
    /// <exception cref="ArgumentException">The preview id or a stream cannot be used.</exception>
    public async Task<Wire.PreviewReply> StartPreviewAsync(Wire.PreviewRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        Wire.ContractLog.Preview(_logger, request);
        if (!SegmentPath.IsValidCameraId(request.PreviewId))
        {
            throw new ArgumentException("The preview id is missing or is not spelled like a camera id.");
        }

        if (WireMapping.Streams(request.Streams, out string? problem) is not { } streams)
        {
            throw new ArgumentException(problem);
        }

        bool login = request.UserName.Length > 0;
        var camera = new CoreCamera(request.PreviewId, login ? request.UserName : null, login ? request.Password : null, streams, CoreConfiguration.DefaultRetention);
        if (CoreRules.ProblemOf(camera) is { } unusable)
        {
            throw new ArgumentException(unusable);
        }

        IReadOnlyList<StreamPipeline> pipelines = await _previews.StartAsync(
            request.PreviewId,
            camera,
            TimeSpan.FromSeconds(Math.Clamp(request.WaitSeconds, 1, 60)),
            TimeSpan.FromSeconds(Math.Clamp(request.LifetimeSeconds, 10, 3600)),
            cancellation).ConfigureAwait(false);

        var reply = new Wire.PreviewReply();
        foreach (StreamPipeline pipeline in pipelines)
        {
            (string Codec, int Width, int Height)? picture = pipeline.Picture;
            StreamMeasurement measured = pipeline.Meter.Read();
            bool connected = picture is not null;
            var stream = new Wire.PreviewStream
            {
                Role = WireMapping.ToWire(pipeline.Role),
                Connected = connected,
                Codec = picture?.Codec ?? string.Empty,
                Width = picture?.Width ?? 0,
                Height = picture?.Height ?? 0,
                Problem = connected ? string.Empty : Explain(pipeline.StoppedReason ?? pipeline.LastSessionEnd),
            };
            if (measured.FramesPerSecond is { } frames)
            {
                stream.FramesPerSecond = frames;
            }

            if (measured.GopSeconds is { } gop)
            {
                stream.GopSeconds = gop;
            }

            if (measured.BitsPerSecond is { } bits)
            {
                stream.BitsPerSecond = bits;
            }

            reply.Streams.Add(stream);
        }

        return reply;
    }

    public Task StopPreviewAsync(string previewId) => _previews.StopAsync(previewId ?? string.Empty);

    /// <summary>
    /// How the backchannel probe runs: <see cref="RtspDescribeProbe.ProbeBackchannelAsync(RtspStreamOptions, TimeProvider, ILogger, CancellationToken)"/>
    /// unless a test stands in for it.
    /// </summary>
    internal Func<RtspStreamOptions, CancellationToken, Task<BackchannelFinding>>? Prober { get; init; }

    /// <summary>
    /// Whether a stream address offers an ONVIF audio backchannel (talk): a session of its own that only asks for the description,
    /// never the recording session, and never SETUP or PLAY. The address is dialled under the rule every stream connect is
    /// (<see cref="StreamPipelineServices.MayConnectTo"/>). A camera that was not reached answers <c>answered</c> false, not an error.
    /// </summary>
    /// <exception cref="ArgumentException">The address is missing, is not rtsp://, or holds a login.</exception>
    public async Task<Wire.BackchannelProbeReply> ProbeBackchannelAsync(Wire.BackchannelProbeRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(request.Address, UriKind.Absolute, out Uri? address)
            || !string.Equals(address.Scheme, "rtsp", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(address.Host)
            || !string.IsNullOrEmpty(address.UserInfo))
        {
            throw new ArgumentException("The address is missing, is not an rtsp:// address, or holds a login.");
        }

        bool login = request.UserName.Length > 0;
        StreamPipelineServices services = _core.Services();
        var options = new RtspStreamOptions
        {
            CameraId = "backchannel-probe",
            Role = StreamRole.Main,
            Address = address,
            UserName = login ? request.UserName : null,
            Password = login ? request.Password : null,
            ReceiveAudio = false,
            MayConnectTo = services.MayConnectTo,
            DigestOffers = services.DigestOffers,
        };
        BackchannelFinding found = Prober is { } prober
            ? await prober(options, cancellation).ConfigureAwait(false)
            : await RtspDescribeProbe.ProbeBackchannelAsync(options, _time, _logger, cancellation).ConfigureAwait(false);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            string ended = found.Ended.ToString();
            HostLog.BackchannelProbed(_logger, found.Answered, found.Track is not null, found.Track?.Codec ?? "none", found.Track?.ClockRate ?? 0, ended);
        }

        return ReplyOf(found);
    }

    /// <summary>The contract's answer to what a backchannel probe found.</summary>
    public static Wire.BackchannelProbeReply ReplyOf(BackchannelFinding found)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (!found.Answered)
        {
            return new Wire.BackchannelProbeReply { Answered = false, Problem = ExplainProbe(found.Ended) };
        }

        return found.Track is { } track
            ? new Wire.BackchannelProbeReply
            {
                Answered = true,
                HasBackchannel = true,
                Codec = track.IsSupported ? track.Codec : track.Codec[AudioTrackDescription.UnsupportedPrefix.Length..],
                AudioSampleRate = track.ClockRate,
            }
            : new Wire.BackchannelProbeReply { Answered = true };
    }

    /// <summary>Why a backchannel probe learnt nothing, in words for the user that hold no address and no login.</summary>
    private static string ExplainProbe(RtspEndReason reason) => reason switch
    {
        RtspEndReason.AuthenticationFailed => "The camera refused the login for this stream.",
        RtspEndReason.Timeout => "The camera did not answer in time.",
        RtspEndReason.Unusable => "The camera's description of the stream could not be used.",
        RtspEndReason.Canceled => "The check was stopped.",
        _ => "The stream could not be opened.",
    };

    /// <summary>Saves what runs now. Read inside the lock: of two callers, whichever comes second saves the newer.</summary>
    private void Save()
    {
        lock (_saveGate)
        {
            (CoreConfiguration running, IReadOnlyList<AppliedCamera> cameras) = _core.Snapshot();
            try
            {
                _saved.Save(running, cameras);
                Volatile.Write(ref _savedUnreadable, false);
                Volatile.Write(ref _saveFailing, false);
                Count(_saves, "saved");
            }
#pragma warning disable CA1031 // The configuration runs whatever the save did: the answer is Applied, and the failure is told.
            catch (Exception error)
#pragma warning restore CA1031
            {
                Volatile.Write(ref _saveFailing, true);
                Count(_saves, "failed");
                HostLog.ConfigurationNotSaved(_logger, error, running.Version, _saved.FilePath);
            }
        }
    }

    private static void Count(Counter<long> counter, string outcome) => counter.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    private ArgumentException Refused(long version, string problems)
    {
        Count(_pushes, "refused");
        HostLog.ConfigurationRefused(_logger, version, problems);
        return new ArgumentException(problems);
    }

    /// <summary>The core's own reason, without the parameter name .NET adds to the message.</summary>
    private static string ReasonOf(ArgumentException error) =>
        error.ParamName is { } name ? error.Message.Replace($" (Parameter '{name}')", string.Empty, StringComparison.Ordinal) : error.Message;

    internal static Wire.StreamStatus Wired(StreamStatus stream)
    {
        var status = new Wire.StreamStatus
        {
            CameraId = stream.CameraId,
            Role = WireMapping.ToWire(stream.Role),
            State = WireMapping.ToWire(stream.State),
            Codec = stream.Codec ?? string.Empty,
            Width = stream.Width,
            Height = stream.Height,
            Reconnects = stream.Reconnects,
            FramesDropped = stream.FramesDropped,
            StorageFailures = stream.StorageFailures,
            StoppedReason = stream.StoppedReason is { } stopped ? SecretRedactor.RedactAddress(stopped) : string.Empty,
            FramesReceived = stream.FramesReceived,
            FramesWritten = stream.FramesWritten,
            LiveViewers = stream.LiveViewers,
            LiveWaitingBytes = stream.LiveWaitingBytes,
            LiveViewersTooSlow = stream.LiveViewersTooSlow,
            AudioCodec = stream.AudioCodec,
            AudioSampleRate = stream.AudioSampleRate,
            AudioChannels = stream.AudioChannels,
            AudioFramesDropped = stream.AudioFramesDropped,
            AudioFramesReceived = stream.AudioFramesReceived,
            AudioFramesFilled = stream.AudioFramesFilled,
            AudioRecorded = stream.AudioRecorded,
            AudioListeners = stream.AudioListeners,
            FramesDroppedSlowDisk = stream.SlowDisk.FramesDroppedSlowDisk,
            FramesDroppedTooLarge = stream.SlowDisk.FramesDroppedTooLarge,
            FramesDroppedWriterStopped = stream.SlowDisk.FramesDroppedWriterStopped,
        };
        if (stream.ClockDriftMilliseconds is { } drift)
        {
            status.ClockDriftMs = drift;
        }

        if (stream.ClockCorrection.Mode == ClockCorrectionMode.RateCorrected)
        {
            status.ClockCorrection = Wire.StreamClockCorrection.RateCorrected;
            status.ClockMediaSecondsPerSecond = stream.ClockCorrection.MediaRate;
        }
        else if (stream.ClockCorrection.Mode == ClockCorrectionMode.ArrivalStamped)
        {
            status.ClockCorrection = Wire.StreamClockCorrection.ArrivalStamped;
        }

        if (stream.LastStall is { } stall)
        {
            status.LastStallUnixMs = stall.Start.ToUnixTimeMilliseconds();
            status.LastStallMs = (long)stall.Length.TotalMilliseconds;
        }

        StreamMeasurement measured = stream.Measured;
        if (measured.FramesPerSecond is { } frames)
        {
            status.FramesPerSecond = frames;
        }

        if (measured.GopSeconds is { } gop)
        {
            status.GopSeconds = gop;
        }

        if (measured.BitsPerSecond is { } bits)
        {
            status.BitsPerSecond = bits;
        }

        if (measured.LastFrame is { } last)
        {
            status.LastFrameUnixMs = last.ToUtc().ToUnixTimeMilliseconds();
        }

        if (stream.AudioBitsPerSecond is { } audioBits)
        {
            status.AudioBitsPerSecond = audioBits;
        }

        foreach (AudioTranscodeStats transcode in stream.AudioTranscodes)
        {
            var wired = new Wire.AudioTranscodeStatus
            {
                Target = transcode.Target,
                AudioSampleRate = transcode.SampleRate,
                AudioChannels = transcode.Channels,
                Listeners = transcode.Listeners,
                CpuSeconds = transcode.Cpu.TotalSeconds,
                RunningMs = (long)transcode.Running.TotalMilliseconds,
            };
            if (transcode.BitsPerSecond is { } made)
            {
                wired.BitsPerSecond = made;
            }

            status.AudioTranscodes.Add(wired);
        }

        return status;
    }

    /// <summary>
    /// For each stream and each count that means trouble while it grows (<c>storage</c>: writes that failed; <c>budget</c>:
    /// frames larger than the write-queue budget), since when it has been growing, while it grew within
    /// <see cref="AlertLinger"/>; null otherwise. The counts only grow while a pipeline lives, so a growth since the last
    /// look is new trouble; at the first look, what was already counted (in this process) is taken as new.
    /// </summary>
    private Dictionary<(string What, string Camera, StreamRole Role), DateTimeOffset?> Growing(IReadOnlyList<StreamStatus> streams, DateTimeOffset now)
    {
        var answer = new Dictionary<(string What, string Camera, StreamRole Role), DateTimeOffset?>();
        lock (_statusGate)
        {
            var kept = new Dictionary<(string What, string Camera, StreamRole Role), (long Count, DateTimeOffset At, DateTimeOffset Since)>();
            foreach (StreamStatus stream in streams)
            {
                foreach ((string what, long count) in (ReadOnlySpan<(string, long)>)[("storage", stream.StorageFailures), ("budget", stream.SlowDisk.FramesDroppedTooLarge)])
                {
                    (string, string, StreamRole) key = (what, stream.CameraId, stream.Role);
                    (long Count, DateTimeOffset At, DateTimeOffset Since) seen = _growing.GetValueOrDefault(key, (0, DateTimeOffset.MinValue, now));
                    if (count > seen.Count)
                    {
                        bool episode = now - seen.At <= AlertLinger;
                        seen = (count, now, episode ? seen.Since : now);
                    }
                    else if (count < seen.Count)
                    {
                        // A new pipeline of the stream counts from zero again; when the count last grew is still known.
                        seen = seen with { Count = count };
                    }

                    kept[key] = seen;
                    answer[key] = now - seen.At <= AlertLinger ? seen.Since : null;
                }
            }

            _growing = kept;
        }

        return answer;
    }

    private void Storage(Wire.StatusReply reply, RetentionReport report, SegmentIndex? index)
    {
        // Without a limit (only a percent is set and the volume's size was never read) there are no figures to give;
        // filesystem-unreadable says why.
        if (report.LimitBytes is not { } limit)
        {
            return;
        }

        var storage = new Wire.StorageStatus
        {
            LimitBytes = limit,
            UsedBytes = report.UsedBytes,
            SpaceSkipped = report.SpaceSkipped,
            MarginCapped = report.MarginCapped,
            LimitCapped = report.LimitCapped,
            DeleteFailures = report.DeleteFailures,
        };
        if (report.FilesystemBytes is { } filesystem)
        {
            storage.FilesystemBytes = filesystem;
        }

        if (report.AudioSpaceFreed is { } freed)
        {
            storage.AudioSpaceFreed = freed;
        }

        storage.LockedBytes = report.LockedBytes;
        if (report.CasesOnlyBytes is { } casesOnly)
        {
            storage.CasesOnlyBytes = casesOnly;
        }

        try
        {
            storage.Segments = index?.Totals().Segments ?? 0;
        }
        catch (SegmentIndexException)
        {
            // The totals row is gone: the count is not said, the rest is.
        }

        double bytesPerDay = _core.RecordedBitsPerSecond() / 8 * 86_400;
        if (bytesPerDay > 0)
        {
            storage.ReachDays = limit / bytesPerDay;
        }

        storage.Strategy = report.Strategy == RetentionStrategy.Space ? Wire.RetentionStrategy.Space : Wire.RetentionStrategy.Days;
        foreach (StreamBudget budget in report.Streams)
        {
            var estimate = new Wire.StreamEstimate
            {
                CameraId = budget.CameraId,
                Role = budget.Stream == StreamRole.Main ? Wire.StreamRole.Main : Wire.StreamRole.Sub,
                BudgetBytes = budget.BudgetBytes,
                UsedBytes = budget.UsedBytes,
                Settled = budget.Settled,
                Provisional = budget.Provisional,
            };
            if (budget.BytesPerDay is { } perDay && double.IsFinite(perDay))
            {
                estimate.DailyBytes = perDay;
            }

            if (budget.EstimatedDays is { } days && double.IsFinite(days))
            {
                estimate.EstimatedDays = days;
            }

            if (budget.EventBytesPerDay is { } eventPerDay && double.IsFinite(eventPerDay))
            {
                estimate.EventDailyBytes = eventPerDay;
            }

            if (budget.EventUsedBytes is { } eventUsed)
            {
                estimate.EventUsedBytes = eventUsed;
            }

            if (budget.EventOldestUtc is { } eventOldest)
            {
                estimate.EventOldestUnixMs = eventOldest.ToUnixTimeMilliseconds();
            }

            if (budget.ContinuousOldestUtc is { } continuousOldest)
            {
                estimate.ContinuousOldestUnixMs = continuousOldest.ToUnixTimeMilliseconds();
            }

            if (budget.OldestUtc is { } oldest)
            {
                estimate.OldestUnixMs = oldest.ToUnixTimeMilliseconds();
            }

            storage.Estimates.Add(estimate);
        }

        reply.Storage = storage;
        if (report.CamerasWithFootage is { } cameras && index is { IsComplete: true })
        {
            reply.CamerasWithFootage.AddRange(cameras);
            reply.CamerasWithFootageKnown = true;
        }
    }

    /// <summary>The retention pass's alerts, by the kinds the contract lists.</summary>
    /// <summary>
    /// Says how much less space there is than asked for: "The space limit is 90% of the disk (1.80 TB), but this disk holds
    /// at most 410 GB of recordings, so 405 GB is used." The figure held is what the location holds beside its other data and
    /// the reserve; the used one is the effective limit, less the margin kept for what is written before the next pass.
    /// </summary>
    internal static string LimitUnreachableMessage(RetentionReport report)
    {
        if (report.ConfiguredLimitBytes is not { } configured || report.FilesystemBytes is not { } holds || report.LimitBytes is not { } limit)
        {
            return "The space limit is more than the recordings location can hold, so the smaller figure is used.";
        }

        if (holds == 0)
        {
            return "The disk has no room for recordings beside its other data and the space kept free.";
        }

        string asked = report.ConfiguredLimitPercent is { } percent
            ? string.Create(CultureInfo.InvariantCulture, $"{percent:0.##}% of the disk ({Bytes(configured)})")
            : Bytes(configured);
        return string.Create(CultureInfo.InvariantCulture, $"The space limit is {asked}, but this disk holds at most {Bytes(holds)} of recordings, so {Bytes(limit)} is used.");
    }

    /// <summary>Bytes in decimal units, as the web app shows them: 950 GB, 1.80 TB, 12.3 GB.</summary>
    internal static string Bytes(long bytes)
    {
        string[] units = ["B", "kB", "MB", "GB", "TB", "PB", "EB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }

        string format = unit == 0 || value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00";
        return string.Create(CultureInfo.InvariantCulture, $"{value.ToString(format, CultureInfo.InvariantCulture)} {units[unit]}");
    }

    /// <summary>
    /// How far short of its target a camera's event footage is, stream by stream, from the plan's <see cref="RetentionAlertKind.EventTargetNotMet"/>
    /// alerts of that camera: "high quality about 4.5 days of the 7 asked, 2.5 days short" in days mode, "high quality reaches about 4.5 days"
    /// within a share of the space.
    /// </summary>
    internal static string EventTargetMessage(IReadOnlyList<RetentionAlert> alerts)
    {
        var parts = new List<string>();
        bool share = false;
        foreach (RetentionAlert alert in alerts.OrderBy(alert => alert.Stream ?? StreamRole.Main))
        {
            string quality = alert.Stream == StreamRole.Sub ? "low quality" : "high quality";
            double reach = Math.Max(0, alert.EventReachDays ?? 0);
            if (alert.MinimumDays is { } minimum)
            {
                reach = Math.Min(reach, minimum);
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{quality} about {reach:0.#} days of the {minimum:0.#} asked, {minimum - reach:0.#} days short"));
            }
            else
            {
                share = true;
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{quality} reaches about {reach:0.#} days"));
            }
        }

        string what = share ? "within its share of the space " : string.Empty;
        string fix = share ? "Add disk space or lower the share of the space." : "Add disk space or keep event footage fewer days.";
        return $"Event footage target not met: event footage of this camera {what}had to go, because nothing else was left to give up for space; {string.Join("; ", parts)}. {fix}";
    }

    private static IEnumerable<(Wire.Alert Alert, DateTimeOffset? Since)> RetentionAlerts(RetentionReport report)
    {
        bool filesystem = report.FilesystemUnreadable || report.Alerts.Any(alert => alert.Kind == RetentionAlertKind.FilesystemFigureInvalid);
        if (filesystem)
        {
            yield return (Alert("filesystem-unreadable", Wire.AlertSeverity.Warning, "The size and free space of the recordings location could not be read; the configured space limit is used alone.", string.Empty), null);
        }

        foreach (string camera in report.ShortHistoryCameras)
        {
            yield return (Alert("retention-short-history", Wire.AlertSeverity.Info, "The low quality recording history of this camera is under a day, because the disk is small for what the cameras record. Add disk space, lower the quality, or move the slider toward longer history.", camera), null);
        }

        if (report.DeleteFailures > 0)
        {
            yield return (Alert("retention-delete-failed", Wire.AlertSeverity.Error, string.Create(CultureInfo.InvariantCulture, $"{report.DeleteFailures} segment(s) could not be deleted in the last retention pass; they are tried again later."), string.Empty), null);
        }

        foreach (RetentionAlert alert in report.Alerts.DistinctBy(alert => (alert.Kind, alert.CameraId)))
        {
            (string Kind, Wire.AlertSeverity Severity, string Message)? said = alert.Kind switch
            {
                RetentionAlertKind.PolicyInvalid => ("retention-policy-invalid", Wire.AlertSeverity.Error, "The retention settings make no sense, so nothing is deleted, by age or for space, until they are corrected."),
                RetentionAlertKind.LockedExceedsLimit => ("retention-locked-exceeds-limit", Wire.AlertSeverity.Error, "Locked footage alone is over the space limit, so the limit cannot be kept."),
                RetentionAlertKind.LimitNotMet => ("retention-limit-not-met", Wire.AlertSeverity.Error, "What is kept is over the space limit, because what remains may not be deleted."),
                RetentionAlertKind.LimitUnreachable => ("retention-limit-unreachable", Wire.AlertSeverity.Warning, LimitUnreachableMessage(report)),

                // A row of the index that makes no sense holds back deletion, and the index is in doubt.
                RetentionAlertKind.SnapshotRowInvalid => ("index-row-invalid", Wire.AlertSeverity.Warning, "A row of the index of the recordings makes no sense, so footage it concerns is not deleted."),
                RetentionAlertKind.EventTargetNotMet => (
                    "retention-event-target-not-met",
                    Wire.AlertSeverity.Warning,
                    EventTargetMessage([.. report.Alerts.Where(other => other.Kind == RetentionAlertKind.EventTargetNotMet && other.CameraId == alert.CameraId)])),
                _ => null,
            };
            if (said is { } known)
            {
                yield return (Alert(known.Kind, known.Severity, known.Message, alert.CameraId ?? string.Empty), null);
            }
        }
    }

    /// <summary>Puts the alerts in the reply, each with since when it has been so: its own time, or when it was first seen without a break.</summary>
    private void Since(Wire.StatusReply reply, List<(Wire.Alert Alert, DateTimeOffset? Since)> alerts, DateTimeOffset now)
    {
        lock (_statusGate)
        {
            var seen = new Dictionary<(string Kind, string Camera), DateTimeOffset>();
            foreach ((Wire.Alert alert, DateTimeOffset? since) in alerts)
            {
                (string, string) key = (alert.Kind, alert.CameraId);
                if (reply.Alerts.Any(said => said.Kind == alert.Kind && said.CameraId == alert.CameraId))
                {
                    continue;
                }

                DateTimeOffset first = since ?? (_since.TryGetValue(key, out DateTimeOffset before) ? before : now);
                seen[key] = first;
                alert.SinceUnixMs = first.ToUnixTimeMilliseconds();
                reply.Alerts.Add(alert);
            }

            _since = seen;
        }
    }

    /// <summary>
    /// Why a stream showed no picture, in words for the person at the wizard, from how it stopped or how its last session ended. A camera
    /// that answers a request with an error is quoted, method and status, so a refused SETUP is not mistaken for a slow camera.
    /// </summary>
    private static string Explain(string? stoppedReason) => stoppedReason switch
    {
        null or "" => NoPictureInTime,
        { } reason when reason.StartsWith(nameof(RtspEndReason.Timeout), StringComparison.Ordinal) => NoPictureInTime,
        { } reason when reason.StartsWith(nameof(RtspEndReason.Refused) + ": ", StringComparison.Ordinal) => ExplainRefusal(reason[(nameof(RtspEndReason.Refused).Length + 2)..]),
        { } reason when reason.StartsWith(nameof(RtspEndReason.AuthenticationFailed), StringComparison.Ordinal) => "The camera refused the login for this stream.",
        { } reason when reason.StartsWith(nameof(RtspEndReason.Unusable), StringComparison.Ordinal) => "The stream is not H.264 or H.265 video, or the camera's description of it could not be used.",
        _ => "The stream could not be opened.",
    };

    private const string NoPictureInTime = "The camera did not send a picture in time. A stream with a very long keyframe interval may need a second try.";

    /// <summary>A refusal in words: what the camera answered, or that it could not be reached. The camera's own words pass the redactor.</summary>
    private static string ExplainRefusal(string detail)
    {
        if (detail.StartsWith("could not connect", StringComparison.Ordinal))
        {
            return "Bullseye could not reach the camera at this address.";
        }

        const string Answered = " answered ";
        int at = detail.IndexOf(Answered, StringComparison.Ordinal);
        return at > 0
            ? $"The camera refused to open this stream: it answered {SecretRedactor.RedactAddress(detail[..at])} with {SecretRedactor.RedactAddress(detail[(at + Answered.Length)..])}."
            : "The stream could not be opened.";
    }

    private (SegmentIndex Index, DateTimeOffset From, DateTimeOffset To) Range(string cameraId, long fromUnixMs, long toUnixMs)
    {
        if (!SegmentPath.IsValidCameraId(cameraId) || fromUnixMs < 0 || toUnixMs < fromUnixMs || toUnixMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            throw new ArgumentException("The camera id or the time range cannot be used.");
        }

        SegmentIndex index = _core.Index ?? throw new MediaCoreNotReadyException("This media core keeps no index of its recordings.");
        return (index, DateTimeOffset.FromUnixTimeMilliseconds(fromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(toUnixMs));
    }

    private (SegmentIndex Index, StreamRole Role, DateTimeOffset At) Lookup(string cameraId, Wire.StreamRole wireRole, long atUnixMs, int count)
    {
        if (WireMapping.ToDomain(wireRole) is not { } role)
        {
            throw new ArgumentException("The role of the stream must be main or sub.");
        }

        if (count is < 1 or > MaxFootageCount)
        {
            throw new ArgumentException("The count of ranges must be 1 to 10.");
        }

        (SegmentIndex index, DateTimeOffset at, _) = Range(cameraId, atUnixMs, atUnixMs);
        return (index, role, at);
    }

    /// <summary>
    /// The footage nearest a moment one way, with the drops of the stream cut out as in coverage, at most
    /// <paramref name="count"/> ranges: the first ones for next footage, the last ones (the nearest) for previous.
    /// Ranges that drops take whole are read past, from the far edge of the last read, for up to
    /// <see cref="FootagePasses"/> reads, so that an empty answer means that no footage follows that way. Past that bound
    /// (a run of ranges that were all dropped, which no real recorder makes) the answer is UNAVAILABLE, never a false empty.
    /// </summary>
    /// <param name="read">The index's lookup from a moment, for so many ranges.</param>
    private static Wire.FootageReply Footage(SegmentIndex index, string cameraId, StreamRole role, int count, DateTimeOffset moment, bool nearestLast, Func<DateTimeOffset, int, IReadOnlyList<TimeRange>> read)
    {
        var kept = new List<TimeRange>();
        DateTimeOffset from = moment;
        for (int pass = 0; pass < FootagePasses; pass++)
        {
            // One range more than asked: a range that a drop takes whole leaves the next one to answer with.
            IReadOnlyList<TimeRange> found = read(from, count + 1);
            if (found.Count == 0)
            {
                break;
            }

            IEnumerable<TimeRange> holes = index.Drops(cameraId, found[0].Start, found[^1].End)
                .Where(drop => drop.Stream == role)
                .Select(drop => new TimeRange(drop.Start, drop.End));
            IReadOnlyList<TimeRange> left = Without(found, holes);
            if (nearestLast)
            {
                kept.InsertRange(0, left);
            }
            else
            {
                kept.AddRange(left);
            }

            if (kept.Count >= count)
            {
                break;
            }

            from = nearestLast ? found[0].Start : found[^1].End;
            if (pass == FootagePasses - 1 && kept.Count == 0)
            {
                throw new MediaCoreNotReadyException("The footage near this moment was dropped in more ranges than one lookup reads; ask again from further on.");
            }
        }

        // A read that went on from the far edge of the one before can begin where that one stopped: one range then.
        var joined = new List<TimeRange>(kept.Count);
        foreach (TimeRange range in kept)
        {
            if (joined.Count > 0 && range.Start <= joined[^1].End)
            {
                joined[^1] = joined[^1] with { End = range.End > joined[^1].End ? range.End : joined[^1].End };
            }
            else
            {
                joined.Add(range);
            }
        }

        var reply = new Wire.FootageReply();
        reply.Ranges.AddRange((nearestLast ? joined.Skip(Math.Max(0, joined.Count - count)) : joined.Take(count)).Select(Wired));
        return reply;
    }

    /// <summary>
    /// <paramref name="ranges"/> (oldest first, not overlapping) with every hole cut out of them: still oldest first and not
    /// overlapping, and a range that a hole covers whole is gone.
    /// </summary>
    internal static IReadOnlyList<TimeRange> Without(IReadOnlyList<TimeRange> ranges, IEnumerable<TimeRange> holes)
    {
        TimeRange[] cuts = [.. holes.Where(hole => hole.End > hole.Start).OrderBy(hole => hole.Start)];
        if (cuts.Length == 0)
        {
            return ranges;
        }

        var left = new List<TimeRange>(ranges.Count + cuts.Length);
        foreach (TimeRange range in ranges)
        {
            DateTimeOffset start = range.Start;
            foreach (TimeRange cut in cuts)
            {
                if (cut.End <= start || cut.Start >= range.End)
                {
                    continue;
                }

                if (cut.Start > start)
                {
                    left.Add(new TimeRange(start, cut.Start));
                }

                if (cut.End > start)
                {
                    start = cut.End;
                }
            }

            if (start < range.End)
            {
                left.Add(new TimeRange(start, range.End));
            }
        }

        return left;
    }

    private static Wire.TimeRange Wired(TimeRange range) => new() { StartUnixMs = range.Start.ToUnixTimeMilliseconds(), EndUnixMs = range.End.ToUnixTimeMilliseconds() };

    private static Wire.Alert Alert(string kind, Wire.AlertSeverity severity, string message, string cameraId) =>
        new() { Kind = kind, Severity = severity, Message = message, CameraId = cameraId };
}
