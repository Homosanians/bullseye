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
/// <para>
/// Nothing is opened or ended while the media core does not answer, nor until it has answered for <see cref="SettleTime"/>: a deploy or a
/// restart of the media core makes alerts come and go, and they would be kept as a burst of short events.
/// </para>
/// </summary>
public sealed class HealthAlertEvents : BackgroundService
{
    /// <summary>How long the media core must have answered before its alerts are kept: the recorder's own grace.</summary>
    public static readonly TimeSpan SettleTime = SystemEventWatch.RecorderGrace;

    /// <summary>The name in <see cref="BoxEvent.Data"/> that marks an event as kept from an alert: what this service ends.</summary>
    internal const string FromAlert = "from_alert";

    /// <summary>
    /// Alerts that are events already: the recorder not answering, the storage alerts (<c>storage_problem</c>), the camera health kinds,
    /// and a camera reconnecting, which the stream-down and flapping problems keep without one event per drop.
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
        ]);

    private readonly HealthReport _report;
    private readonly MediaLink _link;
    private readonly OpenEvents _events;
    private readonly Func<ApplyOutcome?> _analysis;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private long? _answeringSince;

    public HealthAlertEvents(HealthReport report, MediaLink link, OpenEvents events, Func<ApplyOutcome?> analysis, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _report = report;
        _link = link;
        _events = events;
        _analysis = analysis;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
    }

    /// <summary>One look at the alerts. Passes run one at a time; the loop calls this, and a test may too.</summary>
    public void Pass()
    {
        lock (_gate)
        {
            long now = _time.GetTimestamp();
            if (!_link.Snapshot.Reachable)
            {
                _answeringSince = null;
                return;
            }

            _answeringSince ??= now;
            if (_time.GetElapsedTime(_answeringSince.Value, now) < SettleTime)
            {
                return;
            }

            HashSet<(string Kind, string? Camera)> present = [];
            foreach (HealthAlertModel alert in _report.Now(_analysis()).Alerts.Where(alert => !Skipped.Contains(alert.Kind)))
            {
                if (!present.Add((alert.Kind, alert.CameraId)))
                {
                    continue;
                }

                EventSeverity severity = alert.Severity switch
                {
                    "error" => EventSeverity.Error,
                    "info" => EventSeverity.Info,
                    _ => EventSeverity.Warning,
                };
                _events.Ensure(
                    EventSources.System,
                    SystemEventKinds.OfHealthAlert(alert.Kind),
                    alert.CameraId,
                    alert.Kind,
                    severity,
                    alert.Message,
                    startUtc: alert.Since,
                    data: new Dictionary<string, string>(StringComparer.Ordinal) { [FromAlert] = alert.Kind });
            }

            foreach (BoxEvent open in _events.Open().Where(e => e.Source == EventSources.System && e.Data.ContainsKey(FromAlert)))
            {
                string kind = open.Data[FromAlert];
                if (!present.Contains((kind, open.CameraId)))
                {
                    _events.Close(EventSources.System, open.Kind, open.CameraId, kind);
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
}
