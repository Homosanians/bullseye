using System.Collections.Frozen;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Health;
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
/// delay (<see cref="CameraHealthPass.Restart"/>), so an outage of the recorder is one event and never one per camera. A media link that
/// still counts as answering but has read no fresh status for <see cref="RecorderGrace"/> is treated the same way.</item>
/// <item><b>Cameras</b> are judged by <see cref="CameraHealthPass"/>: each stream's frames and session ends, the down rule
/// (<c>health.stream_down_after</c>, global with a per-camera override, read at every pass), and at most one open problem a
/// camera (<c>camera_offline</c> when every stream is down), merged within <c>health.merge_within</c>. A camera that is deleted
/// has its problems ended without a word. At start every stream gets a fresh delay, and a problem left open by a restart is
/// cleared only by a frame that really arrives.</item>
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

    /// <summary>The recorder event's words when the media core does not answer.</summary>
    private const string RecorderSilent = "The recorder process does not answer.";

    /// <summary>The recorder event's words when the link still counts the media core as answering but has read no fresh status for over a minute.</summary>
    private const string RecorderStale = "The recorder has given no fresh status for over a minute.";

    private readonly MediaLink _link;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly OpenEvents _events;
    private readonly OutageRecorder _outages;
    private readonly CameraHealthPass _health;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private DateTimeOffset? _unreachableFrom;
    private bool _wasUnreachable;

    /// <summary>
    /// When this process started, on the monotonic clock (<see cref="TimeProvider.GetTimestamp"/>): a recorder silent since then is one of our
    /// own processes starting with it. Never the wall clock, which an NTP step at boot can move back and so stretch the planned start.
    /// </summary>
    private readonly long _started;

    /// <summary>True once the media core has answered since this process started.</summary>
    private bool _answered;

    /// <summary>When the last pass ran, on the monotonic clock: a pass later than a poll and a call after it woke from a freeze of its own.</summary>
    private long? _lastPass;

    /// <summary>Since when this watch has seen the status stale on passes that ran on time; null while it is fresh.</summary>
    private long? _staleSeenSince;

    public SystemEventWatch(MediaLink link, CameraStore cameras, SettingsStore settings, OpenEvents events, OutageRecorder outages, CameraHealthPass health, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(outages);
        ArgumentNullException.ThrowIfNull(health);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _link = link;
        _cameras = cameras;
        _settings = settings;
        _events = events;
        _outages = outages;
        _health = health;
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
            long stamp = _time.GetTimestamp();
            bool onTime = _lastPass is { } last && _time.GetElapsedTime(last, stamp) <= StreamFactsTracker.StaleAfter;
            _lastPass = stamp;
            MediaLinkSnapshot snapshot = _link.Snapshot;
            if (!snapshot.Reachable)
            {
                _staleSeenSince = null;
                Unreachable(now, snapshot.UnreachableSince, RecorderSilent);
                return;
            }

            // Answering once, but no fresh status: as good as silent once this watch has itself seen it stale for the grace, on passes that ran
            // on time. A watch that just woke from a freeze of its own starts counting again, so the link gets a tick to read first.
            TimeSpan age = snapshot.StatusReadAt > 0 ? _time.GetElapsedTime(snapshot.StatusReadAt) : TimeSpan.Zero;
            if (age > StreamFactsTracker.StaleAfter)
            {
                _staleSeenSince = onTime ? (_staleSeenSince ?? stamp) : stamp;
                if (_time.GetElapsedTime(_staleSeenSince.Value, stamp) >= RecorderGrace)
                {
                    // One recorder event, never one a camera.
                    Unreachable(now, now - age, RecorderStale);
                    return;
                }
            }
            else
            {
                _staleSeenSince = null;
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

    private void Unreachable(DateTimeOffset now, DateTimeOffset? silentSince, string message)
    {
        _wasUnreachable = true;

        // A media core that never answered since this process started is silent from the first look.
        DateTimeOffset since = silentSince ?? (_unreachableFrom ??= now);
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
            _events.Ensure(EventSources.System, SystemEventKinds.RecorderUnreachable, null, RecorderKey, EventSeverity.Error, message,
                data: planned ? new Dictionary<string, string>(StringComparer.Ordinal) { [OutageData.Quiet] = "true" } : null);
            if (!known && message == RecorderStale)
            {
                ControlLog.RecorderStaleEvent(_logger, (int)(now - since).TotalSeconds);
            }
            else if (!known)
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
            // The outage was the recorder's, not the cameras': each stream starts its delay again, and nothing open clears on the wait alone.
            _health.Restart();
            _wasUnreachable = false;
        }

        // No status yet: nothing is known of the streams, so no camera is judged (and none is taken for missing).
        Wire.StatusReply? status = snapshot.Status;
        if (status is not null)
        {
            _health.Run(now, status, cameras, stored, snapshot.StatusReadAt > 0 ? snapshot.StatusReadAt : null);
        }

        // Also a problem a restart left open for a camera that was deleted meanwhile.
        _health.EndDeleted(ids);
        if (status is not null)
        {
            Storage(status);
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
