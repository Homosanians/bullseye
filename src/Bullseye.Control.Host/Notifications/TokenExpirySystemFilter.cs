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
        (int Filters, int Subscriptions)? made;
        try
        {
            made = Make();
        }
#pragma warning disable CA1031 // A failed run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.TokenExpiryFilterFailed(logger, error.GetType().Name);
            return Task.CompletedTask;
        }

        // A server that moved to subscriptions with this notice already has its filter: nothing to say.
        if (made is not { Filters: > 0, Subscriptions: int subscriptions })
        {
            return Task.CompletedTask;
        }

        ControlLog.TokenExpiryFilterMade(logger, subscriptions);
        try
        {
            audit?.Write(new AuditEntry(AuditActions.FilterChanged, "done", "system", null, null, null, null,
                FormattableString.Invariant($"Made the system filter for access tokens about to expire, and {subscriptions} subscriptions of the admins to it."),
                null));
        }
#pragma warning disable CA1031 // The filter is made; an audit that fails must not undo or hide that.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.TokenExpiryFilterAuditFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>True when it ran now: not when it ran before, nor before the move to subscriptions.</summary>
    public bool Run() => Make() is not null;

    private (int Filters, int Subscriptions)? Make() =>
        LateSystemFilters.Make(database, time.GetUtcNow(), DoneKey, [NotificationTriggers.AccessTokenExpiring]);
}
