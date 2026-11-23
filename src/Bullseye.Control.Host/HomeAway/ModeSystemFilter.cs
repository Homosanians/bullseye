using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.HomeAway;

/// <summary>
/// The system filter of the Mode changed row (<c>system:mode_changed</c>) on a server that moved to subscriptions before the row existed: that
/// move made the system filters of its time, so this one is missing. It is made at each start where it is missing, after that move; nobody is
/// subscribed, as the row is off for everyone. A server that has not moved yet gets it from the move. A failure writes nothing, is logged,
/// and is tried again at the next start.
/// </summary>
public sealed class ModeSystemFilter(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Run();
        }
#pragma warning disable CA1031 // A failed run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.ModeFilterFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Makes the filter when the move to subscriptions has run and the filter is not there. True when it made it.</summary>
    public bool Run()
    {
        DateTimeOffset now = time.GetUtcNow();
        string trigger = NotificationTriggers.ModeChanged;
        string id = SystemFilters.IdOf(trigger);
        return database.Write((connection, transaction) =>
        {
            if (!MovedToSubscriptions(connection, transaction) || FilterStore.All(connection, transaction).Any(filter => filter.Id == id))
            {
                return false;
            }

            FilterStore.Insert(connection, transaction, new Filter(id, SystemFilters.NameOf(trigger), null, FilterVisibility.Public,
                SystemFilters.BuiltInOf(trigger), SystemFilters.ConditionsOf(trigger), 1, null, now, now));
            return true;
        });
    }

    private static bool MovedToSubscriptions(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SubscriptionMigration.DoneKey);
        return command.ExecuteScalar() is not null;
    }
}
