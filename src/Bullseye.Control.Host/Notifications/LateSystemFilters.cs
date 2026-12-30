using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// System filters of rows that came after a server moved to subscriptions: that move (<see cref="SubscriptionMigration"/>) made the filters of
/// its time, so the later rows have none. Once, in one transaction with a <c>meta</c> key of its own, the missing filters are made as the
/// move makes them, and each admin is subscribed as their matrix in effect sends, through <see cref="SubscriptionSync"/>. Nobody else is
/// subscribed: this is for rows that are off for them.
/// </summary>
internal static class LateSystemFilters
{
    /// <summary>Runs unless it ran already, or the move to subscriptions has not: a server that has not moved yet gets the filters from the move.</summary>
    /// <param name="doneKey">The <c>meta</c> key written when it has run.</param>
    /// <param name="fail">For tests: called inside the transaction after the filters are made, to show a failure leaves nothing.</param>
    /// <returns>How many filters it made, and how many of the admins' subscriptions; null when it did nothing.</returns>
    public static (int Filters, int Subscriptions)? Make(ControlDatabase database, DateTimeOffset now, string doneKey, IReadOnlyList<string> triggers, Action? fail = null) =>
        database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction, doneKey) || !Has(connection, transaction, SubscriptionMigration.DoneKey))
            {
                return ((int, int)?)null;
            }

            HashSet<string> present = [.. FilterStore.All(connection, transaction).Select(filter => filter.Id)];
            int filters = 0;
            foreach (string trigger in triggers.Where(trigger => !present.Contains(SystemFilters.IdOf(trigger))))
            {
                FilterStore.Insert(connection, transaction, new Filter(SystemFilters.IdOf(trigger), SystemFilters.NameOf(trigger), null, FilterVisibility.Public,
                    SystemFilters.BuiltInOf(trigger), SystemFilters.ConditionsOf(trigger), 1, null, now, now));
                filters++;
            }

            fail?.Invoke();
            int subscriptions = 0;
            HashSet<string> only = new(triggers, StringComparer.Ordinal);
            foreach (string admin in Admins(connection, transaction))
            {
                subscriptions += SubscriptionSync.User(connection, transaction, admin, isAdmin: true, now, onlyTriggers: only);
            }

            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
                done.Parameters.AddWithValue("$key", doneKey);
                done.ExecuteNonQuery();
            }

            return (filters, subscriptions);
        });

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
