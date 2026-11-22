using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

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
    public HealthFiltersMade? Run(Action? fail = null)
    {
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, SubscriptionMigration.DoneKey))
            {
                return (HealthFiltersMade?)null;
            }

            HashSet<string> present = [.. FilterStore.All(connection, transaction).Select(filter => filter.Id)];
            int filters = 0;
            foreach (string trigger in Triggers.Where(trigger => !present.Contains(SystemFilters.IdOf(trigger))))
            {
                FilterStore.Insert(connection, transaction, new Filter(SystemFilters.IdOf(trigger), SystemFilters.NameOf(trigger), null, FilterVisibility.Public,
                    SystemFilters.BuiltInOf(trigger), SystemFilters.ConditionsOf(trigger), 1, null, now, now));
                filters++;
            }

            fail?.Invoke();
            int subscriptions = 0;
            HashSet<string> only = new(Triggers, StringComparer.Ordinal);
            foreach (string admin in Admins(connection, transaction))
            {
                subscriptions += SubscriptionSync.User(connection, transaction, admin, isAdmin: true, now, onlyTriggers: only);
            }

            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
                done.Parameters.AddWithValue("$key", DoneKey);
                done.ExecuteNonQuery();
            }

            return new HealthFiltersMade(filters, subscriptions);
        });
    }

    private static List<string> Admins(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, role FROM users ORDER BY created_ms, id;";
        using SqliteDataReader reader = command.ExecuteReader();
        var admins = new List<string>();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), nameof(Domain.Access.Role.Admin), StringComparison.OrdinalIgnoreCase))
            {
                admins.Add(reader.GetString(0));
            }
        }

        return admins;
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
