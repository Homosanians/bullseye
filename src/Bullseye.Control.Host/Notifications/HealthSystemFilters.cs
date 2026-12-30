using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one run of <see cref="HealthSystemFilters"/> made.</summary>
/// <param name="Filters">The health system filters made (the ones not there yet).</param>
/// <param name="Subscriptions">The admins' subscriptions made or changed.</param>
public sealed record HealthFiltersMade(int Filters, int Subscriptions);

/// <summary>
/// The camera and recording health notices on a box that moved to subscriptions before they existed: its system filters were made by
/// <see cref="SubscriptionMigration"/> from the rows of that time, so the health triggers (<c>camera_stream_down</c>, its recovery and the rest)
/// have none. Once, in one transaction with the <c>meta</c> key <see cref="DoneKey"/>:
/// <list type="bullet">
/// <item>each missing system filter of the health triggers is made, as the migration makes one;</item>
/// <item>each admin is subscribed as their matrix in effect sends (<see cref="NotificationRules.Defaults"/>: errors by push and e-mail, warnings and
/// recoveries by push), through <see cref="SubscriptionSync"/>, so the rows are the ones an admin made from now on gets. Nobody else is
/// subscribed: the health notices are off for them by default.</item>
/// </list>
/// It waits for <see cref="SubscriptionMigration.DoneKey"/>: a box that has not moved yet gets the filters and subscriptions from that move.
/// A failure writes nothing, is logged, and is tried again at the next start.
/// </summary>
public sealed class HealthSystemFilters(ControlDatabase database, TimeProvider time, ILogger logger, IAuditLog? audit = null) : IHostedService
{
    /// <summary>The <c>meta</c> key the run writes when it has run.</summary>
    public const string DoneKey = "health_system_filters";

    /// <summary>The health triggers, in the matrix's order.</summary>
    public static IReadOnlyList<string> Triggers { get; } =
    [
        NotificationTriggers.CameraStreamDown,
        NotificationTriggers.CameraStreamDownEnded,
        NotificationTriggers.CameraStreamFlapping,
        NotificationTriggers.CameraStreamFlappingEnded,
        NotificationTriggers.RecordingDegraded,
        NotificationTriggers.RecordingDegradedEnded,
        NotificationTriggers.RecordingGaps,
        NotificationTriggers.RecordingGapsEnded,
        NotificationTriggers.CamerasDownTogether,
        NotificationTriggers.CamerasDownTogetherEnded,
    ];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        HealthFiltersMade? made;
        try
        {
            made = Run();
        }
#pragma warning disable CA1031 // A failed run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.HealthFiltersFailed(logger, error.GetType().Name);
            return Task.CompletedTask;
        }

        // A box that moved to subscriptions with the health notices already has their filters: nothing to say.
        if (made is not { Filters: > 0 })
        {
            return Task.CompletedTask;
        }

        ControlLog.HealthFiltersMade(logger, made.Filters, made.Subscriptions);
        try
        {
            audit?.Write(new AuditEntry(AuditActions.FilterChanged, "done", "system", null, null, null, null,
                FormattableString.Invariant($"Made {made.Filters} system filters for camera and recording health, and {made.Subscriptions} subscriptions of the admins to them."),
                null));
        }
#pragma warning disable CA1031 // The filters are made; an audit that fails must not undo or hide that.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.HealthFiltersAuditFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs unless it ran already, or the move to subscriptions has not (the next start tries again).</summary>
    /// <param name="fail">For tests: called inside the transaction after the filters are made, to show a failure leaves nothing.</param>
    /// <returns>What it made; null when it did nothing.</returns>
    public HealthFiltersMade? Run(Action? fail = null) =>
        LateSystemFilters.Make(database, time.GetUtcNow(), DoneKey, Triggers, fail) is { } made ? new HealthFiltersMade(made.Filters, made.Subscriptions) : null;
}
