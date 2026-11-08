using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one run of <see cref="QuietHoursMigration"/> did.</summary>
/// <param name="Moved">Users whose subscriptions' quiet hours became their delivery settings' quiet hours.</param>
/// <param name="Merged">Of those, the users whose subscriptions had different quiet hours: their settings keep the strictest (every hour any was quiet).</param>
public sealed record QuietHoursMove(int Moved, IReadOnlyList<(string UserId, int Count)> Merged);

/// <summary>
/// The delivery settings replace each subscription's quiet hours. Once, in one transaction with the <c>meta</c> key
/// <see cref="DoneKey"/>: each user whose subscriptions have quiet hours gets them as their delivery settings' quiet hours, on the box's clock as
/// before (time zone left unset: the box's). One set, or all alike: taken as it is. Different ones: the strictest, every hour any of them was
/// quiet, and logged per user. A user who already set quiet hours of their own keeps them. The subscriptions' stored quiet hours are left as
/// they are (add-only), and nothing that sends reads them. It never stops the host: a failure writes nothing, is logged, and is tried again at the
/// next start.
/// </summary>
public sealed class QuietHoursMigration(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "delivery_quiet_hours_from_subscriptions";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } move)
            {
                foreach ((string userId, int count) in move.Merged)
                {
                    ControlLog.QuietHoursMerged(logger, userId, count);
                }

                ControlLog.QuietHoursMoved(logger, move.Moved);
            }
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.QuietHoursFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already.</summary>
    /// <returns>What it did; null when it had run before.</returns>
    public QuietHoursMove? Run()
    {
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction))
            {
                return (QuietHoursMove?)null;
            }

            int moved = 0;
            var merged = new List<(string, int)>();
            foreach (IGrouping<string, Subscription> user in SubscriptionStore.All(connection, transaction)
                .Where(subscription => subscription.QuietHours is not null)
                .GroupBy(subscription => subscription.UserId, StringComparer.Ordinal)
                .OrderBy(user => user.Key, StringComparer.Ordinal))
            {
                DeliverySettings current = DeliverySettingsStore.Of(connection, transaction, user.Key);
                if (current.QuietHours is not null)
                {
                    continue;
                }

                WeekSchedule?[] all = [.. user.Select(subscription => subscription.QuietHours)];
                (WeekSchedule? hours, bool wasMerged) = DeliverySettings.QuietOf(all);
                DeliverySettingsStore.Save(connection, transaction, user.Key, current with { QuietHours = hours }, now);
                moved++;
                if (wasMerged)
                {
                    merged.Add((user.Key, all.Select(one => string.Join(",", one!.Days)).Distinct(StringComparer.Ordinal).Count()));
                }
            }

            using SqliteCommand done = connection.CreateCommand();
            done.Transaction = transaction;
            done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
            done.Parameters.AddWithValue("$key", DoneKey);
            done.ExecuteNonQuery();
            return new QuietHoursMove(moved, merged);
        });
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", DoneKey);
        return command.ExecuteScalar() is not null;
    }
}
