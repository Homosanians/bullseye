using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The system filter of the row for an access token about to expire, on a server that moved to subscriptions before the row existed: made
/// once, with the admins subscribed as the row's defaults say (<see cref="LateSystemFilters"/>). A failure writes nothing, is logged, and is
/// tried again at the next start.
/// </summary>
public sealed class TokenExpirySystemFilter(ControlDatabase database, TimeProvider time, ILogger logger, IAuditLog? audit = null) : IHostedService
{
    /// <summary>The <c>meta</c> key the run writes when it has run.</summary>
    public const string DoneKey = "token_expiry_system_filter";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Run();
            _ = audit;
        }
#pragma warning disable CA1031 // A failed run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.TokenExpiryFilterFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>True when it ran now: not when it ran before, nor before the move to subscriptions.</summary>
    public bool Run() => LateSystemFilters.Make(database, time.GetUtcNow(), DoneKey, [NotificationTriggers.AccessTokenExpiring]) is not null;
}
