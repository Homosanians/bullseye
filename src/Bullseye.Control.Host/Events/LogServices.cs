using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Objects;
using Bullseye.Control.Host.Sharing;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Runs the background parts of the logs and of what is built on them as one hosted service: the audit writer, the mark of the event journal, the daily purges
/// of the event log and of old share links, the notification dispatcher, the objects of Profile M events, the camera events' wake of the detector, the watch that turns the media link into system events, the recording gaps watch, the watch of the access tokens about to expire, and the watch that takes the cameras' own events. They start
/// together and stop together, in the reverse order, so that the audit writer is the last to stop and flushes what the others
/// wrote on the way out, and the dispatcher and the objects are listening before the watch can publish anything.
/// <para>
/// One registration, so that a test that counts the clock's timers (the media link's tests do) can leave the whole
/// set out of the host and put it back only where it wants the real thing.
/// </para>
/// </summary>
public sealed class LogServices(AuditLog audit, EventJournalMark journal, EventLogPurge purge, ShareLinkPurge shares, NotificationDispatcher notifications, ProfileMObjects objects, CameraEventWake wake, SystemEventWatch watch, CameraEventWatch cameraEvents, Health.HealthAlertEvents healthAlerts, Health.RecordingGapsWatch gaps, Tokens.TokenExpiryWatch tokens, TimeProvider time) : IHostedService, IStopsInParts
{
    private readonly PartsInTurn _parts = new(time);

    IReadOnlyList<(string Name, TimeSpan Took)> IStopsInParts.Stopped => _parts.Stopped;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await audit.StartAsync(cancellationToken).ConfigureAwait(false);
        await journal.StartAsync(cancellationToken).ConfigureAwait(false);
        await purge.StartAsync(cancellationToken).ConfigureAwait(false);
        await shares.StartAsync(cancellationToken).ConfigureAwait(false);
        await notifications.StartAsync(cancellationToken).ConfigureAwait(false);
        await objects.StartAsync(cancellationToken).ConfigureAwait(false);
        await wake.StartAsync(cancellationToken).ConfigureAwait(false);
        await watch.StartAsync(cancellationToken).ConfigureAwait(false);
        await healthAlerts.StartAsync(cancellationToken).ConfigureAwait(false);
        await gaps.StartAsync(cancellationToken).ConfigureAwait(false);
        await tokens.StartAsync(cancellationToken).ConfigureAwait(false);
        await cameraEvents.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) =>
        _parts.StopAsync([cameraEvents, tokens, gaps, healthAlerts, watch, wake, objects, notifications, shares, purge, journal, audit], cancellationToken);
}
