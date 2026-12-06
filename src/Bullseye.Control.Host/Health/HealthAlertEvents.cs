using System.Collections.Frozen;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Microsoft.Extensions.Hosting;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// Keeps the health alerts as system events, so a problem that has cleared still leaves a trace: every <see cref="MediaLink.Interval"/>
/// it reads <see cref="HealthReport.Now"/> as <c>GET health</c> does, and each alert of a kind and camera is one open event (kind
/// <see cref="SystemEventKinds.OfHealthAlert"/>, keyed by the alert kind), ended when the alert is gone. These events tell no one.
/// <list type="bullet">
/// <item>Nothing is opened or ended while the media core does not answer, nor until it has answered for <see cref="SettleTime"/>: a deploy or a
/// restart of the media core makes alerts come and go, and they would be kept as a burst of short events.</item>
/// <item>An alert that is gone ends its event only once its source has measured again since this process started
/// (<see cref="AlertSourcesKnown"/>): much of what the alerts say is held in memory and refills slowly after a restart (a camera's clock is
/// read minutes later, mail fails only when one is sent), and an event must not be split by every deploy.</item>
/// <item>An open event is written and published again only when its severity changes. A message that changes with the same severity
/// (a drifting clock's offset, read every 10 minutes) is brought up to date at most once an hour.</item>
/// </list>
/// </summary>
public sealed class HealthAlertEvents : BackgroundService
{
    /// <summary>How long the media core must have answered before its alerts are kept: the recorder's own grace.</summary>
    public static readonly TimeSpan SettleTime = SystemEventWatch.RecorderGrace;

    /// <summary>The longest an open event's message lags behind its alert's while the severity stays.</summary>
    public static readonly TimeSpan MessageRefresh = TimeSpan.FromHours(1);

    /// <summary>The name in <see cref="BoxEvent.Data"/> that marks an event as kept from an alert: what this service ends.</summary>
    internal const string FromAlert = "from_alert";

    /// <summary>The name in <see cref="BoxEvent.Data"/> of the module an AI module's alert is of: two modules are two events.</summary>
    internal const string FromModule = "module";

    /// <summary>The event's key: the alert's kind, then its module's id after a slash when it is of a module, so each module's is its own.</summary>
    internal static string KeyOf(string kind, string? module) => module is null ? kind : $"{kind}/{module}";

    /// <summary>
    /// Alerts that are events already: the recorder not answering, the storage alerts (<c>storage_problem</c>), the camera health kinds,
    /// and a camera reconnecting, which the stream-down and flapping problems keep without one event per drop. A corrected camera clock
    /// is no problem with a span: <see cref="ClockRateEntries"/> logs it once per stream.
    /// </summary>
    internal static readonly FrozenSet<string> Skipped = FrozenSet.Create(
        StringComparer.Ordinal,
        [
            AlertKinds.MediaCoreUnreachable,
            .. SystemEventWatch.StorageAlerts,
            AlertKinds.CameraOffline,
            AlertKinds.CameraStreamDown,
            AlertKinds.CameraStreamFlapping,
            AlertKinds.RecordingDegraded,
            AlertKinds.RecordingGaps,
            AlertKinds.CamerasDownTogether,
            AlertKinds.CameraReconnecting,
            AlertKinds.CameraClockRateCorrected,
        ]);

    private readonly Func<IReadOnlyList<HealthAlertModel>> _alerts;
    private readonly Func<bool> _reachable;
    private readonly OpenEvents _events;
    private readonly Func<string, string?, bool> _known;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ClockRateEntries? _clockRates;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Kind, string? Camera, string? Module), long> _messageAt = [];
    private long? _answeringSince;

    public HealthAlertEvents(HealthReport report, MediaLink link, OpenEvents events, Func<ApplyOutcome?> analysis, AlertSourcesKnown known, TimeProvider time, ILoggerFactory loggers, ClockRateEntries? clockRates = null)
        : this(
            () => (report ?? throw new ArgumentNullException(nameof(report))).Now((analysis ?? throw new ArgumentNullException(nameof(analysis)))()).Alerts,
            () => (link ?? throw new ArgumentNullException(nameof(link))).Snapshot.Reachable,
            events,
            (known ?? throw new ArgumentNullException(nameof(known))).Known,
            time,
            loggers,
            clockRates)
    {
    }

    /// <param name="alerts">The alerts now, as <c>GET health</c> has them.</param>
    /// <param name="reachable">Whether the media core answers.</param>
    /// <param name="events">Where the events are kept.</param>
    /// <param name="known">Whether the source of an alert of this kind and camera has measured again since this process started.</param>
    /// <param name="time">The clock.</param>
    /// <param name="loggers">The loggers.</param>
    /// <param name="clockRates">Where a corrected camera clock is logged once per stream; none in a test of the other alerts.</param>
    public HealthAlertEvents(Func<IReadOnlyList<HealthAlertModel>> alerts, Func<bool> reachable, OpenEvents events, Func<string, string?, bool> known, TimeProvider time, ILoggerFactory loggers, ClockRateEntries? clockRates = null)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(reachable);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _alerts = alerts;
        _reachable = reachable;
        _events = events;
        _known = known;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _clockRates = clockRates;
    }

    /// <summary>One look at the alerts. Passes run one at a time; the loop calls this, and a test may too.</summary>
    public void Pass()
    {
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            if (!_reachable())
            {
                _answeringSince = null;
                return;
            }

            _answeringSince ??= now;
            if (_time.GetElapsedTime(_answeringSince.Value, now) < SettleTime)
            {
                return;
            }

            // A corrected camera clock is no open problem: one entry per stream, and a span opened before that ends
            // where it began, so the row of nothing it made stops lasting.
            foreach (BoxEvent span in _events.Open().Where(e => e.Source == EventSources.System && e.Data.GetValueOrDefault(FromAlert) == AlertKinds.CameraClockRateCorrected))
            {
                _events.Close(EventSources.System, span.Kind, span.CameraId, AlertKinds.CameraClockRateCorrected, span.StartUtc);
            }

            _clockRates?.Pass();

            HashSet<(string Kind, string? Camera, string? Module)> present = [];
            foreach (HealthAlertModel alert in _alerts().Where(alert => !Skipped.Contains(alert.Kind)))
            {
                if (present.Add((alert.Kind, alert.CameraId, alert.ModuleId)))
                {
                    Keep(alert, now);
                }
            }

            foreach (BoxEvent open in _events.Open().Where(e => e.Source == EventSources.System && e.Data.ContainsKey(FromAlert)))
            {
                string kind = open.Data[FromAlert];
                string? module = open.Data.GetValueOrDefault(FromModule);
                if (!present.Contains((kind, open.CameraId, module)) && _known(kind, open.CameraId))
                {
                    _events.Close(EventSources.System, open.Kind, open.CameraId, KeyOf(kind, module));
                    _messageAt.Remove((kind, open.CameraId, module));
                }
            }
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
#pragma warning disable CA1031 // A pass that fails must not end the loop: the next one looks again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.SystemEventWatchFailed(_logger, error.GetType().Name);
            }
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

    private static EventSeverity SeverityOf(HealthAlertModel alert) => alert.Severity switch
    {
        "error" => EventSeverity.Error,
        "info" => EventSeverity.Info,
        _ => EventSeverity.Warning,
    };

    /// <summary>Opens the alert's event, or brings an open one up to date when its severity changed or its message is an hour behind.</summary>
    private void Keep(HealthAlertModel alert, long now)
    {
        string kind = SystemEventKinds.OfHealthAlert(alert.Kind);
        EventSeverity severity = SeverityOf(alert);
        var key = (alert.Kind, alert.CameraId, alert.ModuleId);
        string eventKey = KeyOf(alert.Kind, alert.ModuleId);
        if (_events.Find(EventSources.System, kind, alert.CameraId, eventKey) is { } open)
        {
            long since = _messageAt.TryGetValue(key, out long at) ? at : _messageAt[key] = now;
            bool stale = open.Message != alert.Message && _time.GetElapsedTime(since, now) >= MessageRefresh;
            if (open.Severity == severity && !stale)
            {
                return;
            }
        }

        _events.Ensure(
            EventSources.System,
            kind,
            alert.CameraId,
            eventKey,
            severity,
            alert.Message,
            startUtc: alert.Since,
            data: alert.ModuleId is null
                ? new Dictionary<string, string>(StringComparer.Ordinal) { [FromAlert] = alert.Kind }
                : new Dictionary<string, string>(StringComparer.Ordinal) { [FromAlert] = alert.Kind, [FromModule] = alert.ModuleId });
        _messageAt[key] = now;
    }
}
