using Bullseye.Control.Host.Audit;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Runs the three background parts of the logs as one hosted service: the audit writer, the daily purge of the event log,
/// and the watch that turns the media link into system events. They start together and stop together, in the reverse
/// order, so that the audit writer is the last to stop and flushes what the others wrote on the way out.
/// <para>
/// One registration, so that a test that counts the clock's timers (the media link's tests do) can leave the whole
/// set out of the host and put it back only where it wants the real thing.
/// </para>
/// </summary>
public sealed class LogServices(AuditLog audit, EventLogPurge purge, SystemEventWatch watch) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await audit.StartAsync(cancellationToken).ConfigureAwait(false);
        await purge.StartAsync(cancellationToken).ConfigureAwait(false);
        await watch.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await watch.StopAsync(cancellationToken).ConfigureAwait(false);
        await purge.StopAsync(cancellationToken).ConfigureAwait(false);
        await audit.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}
