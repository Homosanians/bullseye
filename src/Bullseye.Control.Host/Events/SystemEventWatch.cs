using System.Collections.Frozen;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Turns what the media link knows into the box's system events (source <c>system</c>), every
/// <see cref="MediaLink.Interval"/> on the injected clock:
/// <list type="number">
/// <item><b>The recorder.</b> Once the media core has not answered for <see cref="RecorderGrace"/>, one
/// <c>recorder_unreachable</c> event is open. While the media core does not answer at all, no camera is judged: what
/// it last said is old, and every camera would look the same. When it answers again, every camera gets a fresh
/// delay, so an outage of the recorder is one event and never one per camera.</item>
/// <item><b>A camera</b> is seen when any of its streams receives. Not seen for its own offline delay
/// (<c>health.stream_down_after</c>, global with a per-camera override, read at every pass), it has one
/// <c>camera_offline</c> event, dated when it was last seen; seen again, the event ends. The delay is
/// the camera's own: nothing is shared between cameras. A camera that is deleted has its event ended.
/// At start every camera counts as seen now, and an offline event left open by a restart ends when the camera is seen.</item>
/// <item><b>Storage.</b> Each of the media core's storage alerts is one <c>storage_problem</c> event, kept as long as the alert is.</item>
/// <item><b>Outages.</b> Each outage of the recorder the media core reports becomes one finished <c>bullseye_offline</c> event (<see cref="OutageRecorder"/>),
/// before the <c>recorder_unreachable</c> event is ended, so that one the outage covers ends where the outage did.</item>
/// </list>
/// Messages name a camera by its name and never hold an address.
/// </summary>
public sealed class SystemEventWatch : BackgroundService
{
    /// <summary>How long the media core must be silent before the box says so.</summary>
    public static readonly TimeSpan RecorderGrace = TimeSpan.FromSeconds(60);

    /// <summary>The media core's alerts about the recordings location that become <c>storage_problem</c> events.</summary>
    internal static readonly FrozenSet<string> StorageAlerts = FrozenSet.Create(
        StringComparer.Ordinal,
        AlertKinds.DiskTooSlow,
        AlertKinds.StorageFailing,
        AlertKinds.FilesystemUnreadable,
        AlertKinds.RetentionPolicyInvalid,
        AlertKinds.RetentionLockedExceedsLimit,
        AlertKinds.RetentionLimitUnreachable,
        AlertKinds.IndexIncomplete);

    private const string RecorderKey = "recorder";
    private const string CameraKey = "camera";

    private readonly MediaLink _link;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly OpenEvents _events;
    private readonly OutageRecorder _outages;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);
    private DateTimeOffset? _unreachableFrom;
    private bool _wasUnreachable;

    /// <summary>
    /// When this process started, on the monotonic clock (<see cref="TimeProvider.GetTimestamp"/>): a recorder silent since then is one of our
    /// own processes starting with it. Never the wall clock, which an NTP step at boot can move back and so stretch the planned start.
    /// </summary>
    private readonly long _started;

    /// <summary>True once the media core has answered since this process started.</summary>
    private bool _answered;

    public SystemEventWatch(MediaLink link, CameraStore cameras, SettingsStore settings, OpenEvents events, OutageRecorder outages, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(outages);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _link = link;
        _cameras = cameras;
        _settings = settings;
        _events = events;
        _outages = outages;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _started = time.GetTimestamp();
    }

    /// <summary>
    /// How long after this process starts a recorder that has not answered yet is a planned restart of Bullseye's own processes (an update, a
    /// start; found on the box, 2026-11-05: after an update it takes about 65 s): its <c>recorder_unreachable</c> is recorded marked
    /// <see cref="OutageData.Quiet"/> and told to no one. Still silent past this, it is an outage: the quiet event ends and a loud one starts.
    /// </summary>
    public static readonly TimeSpan PlannedStartLimit = TimeSpan.FromMinutes(5);

    /// <summary>A test hook, called when a pass of the loop is over.</summary>
    internal Action? Passed { get; set; }

    /// <summary>One look at the media link. Passes run one at a time; the loop calls this, and a test may too.</summary>
    public void Pass()
    {
        lock (_gate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            MediaLinkSnapshot snapshot = _link.Snapshot;
            if (!snapshot.Reachable)
            {
                Unreachable(now, snapshot);
                return;
            }

            Reachable(now, snapshot);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start, like the media link: nothing here may delay the listener.
        await Task.Yield();
        using var timer = new PeriodicTimer(MediaLink.Interval, _time);
        do
        {
            try
            {
                Pass();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A pass that fails must not end the watch: the next one looks again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.SystemEventWatchFailed(_logger, error.GetType().Name);
            }

            Passed?.Invoke();
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private void Unreachable(DateTimeOffset now, MediaLinkSnapshot snapshot)
    {
        _wasUnreachable = true;

        // A media core that never answered since this process started is silent from the first look.
        DateTimeOffset since = snapshot.UnreachableSince ?? (_unreachableFrom ??= now);
        if (now - since >= RecorderGrace)
        {
            bool planned = !_answered && _time.GetElapsedTime(_started) < PlannedStartLimit;
            if (!planned && _events.Find(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey) is { } open
                && open.Data.ContainsKey(OutageData.Quiet))
            {
                // The planned start is past and the recorder is still silent: no longer ours, so it is told from now.
                _events.Close(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey, now);
            }

            bool known = _events.OpenOf(EventSources.System, SystemEventKinds.RecorderUnreachable).Count > 0;
            _events.Ensure(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey, EventSeverity.Error, "The recorder process does not answer.",
                data: planned ? new Dictionary<string, string>(StringComparer.Ordinal) { [OutageData.Quiet] = "true" } : null);
            if (!known)
            {
                ControlLog.RecorderUnreachableEvent(_logger, (int)(now - since).TotalSeconds);
            }
        }
    }

    private void Reachable(DateTimeOffset now, MediaLinkSnapshot snapshot)
    {
        _answered = true;
        _unreachableFrom = null;

        // First the outages: one that covers the recorder_unreachable event ends it where the outage ended, not now.
        if (snapshot.Status is { } reported)
        {
            _outages.Pass(now, reported);
        }

        if (_events.Close(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey) is not null)
        {
            ControlLog.RecorderAnswersAgain(_logger);
        }

        IReadOnlyList<CameraRecord> cameras = _cameras.List();
        StoredSettings stored = _settings.Snapshot();
        HashSet<string> ids = [.. cameras.Select(camera => camera.Id)];
        if (_wasUnreachable)
        {
            // The outage was the recorder's, not the cameras': each one starts its delay again.
            foreach (string id in _lastSeen.Keys.ToList())
            {
                _lastSeen[id] = now;
            }

            _wasUnreachable = false;
        }

        Wire.StatusReply? status = snapshot.Status;
        HashSet<string> receiving = status is null
            ? []
            : [.. status.Streams.Where(stream => stream.State == Wire.StreamStatusState.Receiving).Select(stream => stream.CameraId)];
        foreach (CameraRecord camera in cameras)
        {
            // A camera first met (the start, or one just added) counts as seen now.
            _lastSeen.TryAdd(camera.Id, now);
            if (receiving.Contains(camera.Id))
            {
                _lastSeen[camera.Id] = now;
                if (_events.Close(EventSources.System, SystemEventKinds.CameraOffline, camera.Id, CameraKey) is not null)
                {
                    _announced.Remove(camera.Id);
                    ControlLog.CameraCameBack(_logger, camera.Id);
                }

                continue;
            }

            DateTimeOffset seen = _lastSeen[camera.Id];
            TimeSpan delay = stored.Resolve(camera.Id).Settings.StreamDownAfter;
            if (now - seen >= delay)
            {
                _events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, camera.Id, CameraKey, EventSeverity.Warning, $"{camera.Name} stopped sending video.", startUtc: seen);
                if (_announced.Add(camera.Id))
                {
                    ControlLog.CameraWentOffline(_logger, camera.Id, (int)(now - seen).TotalSeconds);
                }
            }
        }

        EndEventsOfDeletedCameras(ids);
        if (status is not null)
        {
            Storage(status);
        }
    }

    private void EndEventsOfDeletedCameras(HashSet<string> ids)
    {
        foreach (string id in _lastSeen.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            _lastSeen.Remove(id);
            _announced.Remove(id);
        }

        // Also an event a restart left open for a camera that was deleted meanwhile, which never was in _lastSeen.
        foreach ((string key, BoxEvent open) in _events.OpenOf(EventSources.System, SystemEventKinds.CameraOffline))
        {
            if (open.CameraId is null || !ids.Contains(open.CameraId))
            {
                _events.Close(EventSources.System, SystemEventKinds.CameraOffline, open.CameraId, key);
            }
        }
    }

    private void Storage(Wire.StatusReply status)
    {
        HashSet<string> present = new(StringComparer.Ordinal);
        foreach (Wire.Alert alert in status.Alerts.Where(alert => StorageAlerts.Contains(alert.Kind) && !SpaceLimitAlerts.Hidden(alert, status, _settings)))
        {
            if (!present.Add(alert.Kind))
            {
                continue;
            }

            string message = alert.Message.Length > 0 ? alert.Message : "The recorder reports a problem with the recordings location.";
            EventSeverity severity = alert.Severity == Wire.AlertSeverity.Error ? EventSeverity.Error : EventSeverity.Warning;
            _events.Ensure(EventSources.System, SystemEventKinds.StorageProblem, null, alert.Kind, severity, message);
        }

        foreach ((string key, _) in _events.OpenOf(EventSources.System, SystemEventKinds.StorageProblem))
        {
            if (!present.Contains(key))
            {
                _events.Close(EventSources.System, SystemEventKinds.StorageProblem, null, key);
            }
        }
    }
}
