using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// A project decision, the facts backfill: the filters the filters copy made from the alert rules get the facts they lacked, by
/// id, once, after that copy (it waits for its key): each rule filter whose rule is still there takes the rule's conditions of the moment with
/// the facts (<see cref="FilterMigrationMap.WithFacts"/>), and its revision goes up by one where they changed. A filter whose rule is gone is
/// left as it is, for the filters sync. In one transaction of the control database with the <c>meta</c> key <see cref="DoneKey"/>; a failure leaves
/// everything as it was, for the next start.
/// </summary>
public sealed class FilterFactsBackfill(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the backfill writes when it has run. It was raised (<c>_2</c>) when the least score moved into the fact conditions, so
    /// a box that ran the first backfill fills once more, and only the filters whose conditions changed take a new revision.</summary>
    public const string DoneKey = "filters_facts_backfill_2";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } filled)
            {
                ControlLog.FiltersBackfilled(logger, filled);
            }
        }
#pragma warning disable CA1031 // A failed backfill changes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.FiltersBackfillFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the backfill unless it ran already, or the filters copy has not.</summary>
    /// <returns>How many filters changed; null when it had run, or the copy has not (the next start tries again).</returns>
    public int? Run() => database.Write((connection, transaction) =>
    {
        if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, FilterMigration.DoneKey))
        {
            return (int?)null;
        }

        int filled = Fill(connection, transaction, time.GetUtcNow());
        using SqliteCommand done = connection.CreateCommand();
        done.Transaction = transaction;
        done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value);";
        done.Parameters.AddWithValue("$key", DoneKey);
        done.Parameters.AddWithValue("$value", time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        done.ExecuteNonQuery();
        return filled;
    });

    /// <summary>
    /// The backfill inside a caller's transaction: every public filter of a rule's id whose conditions differ from the rule's with the facts
    /// takes them, its revision raised. Run again, it changes nothing. Returns how many changed.
    /// </summary>
    public static int Fill(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        int filled = 0;
        foreach (AlertRule rule in AlertRuleStore.List(connection, transaction))
        {
            if (!filters.TryGetValue(rule.Id, out Filter? filter) || filter.Visibility != FilterVisibility.Public || filter.BuiltIn is not null)
            {
                continue;
            }

            string conditions = FilterMigrationMap.WithFacts(rule).ToJson();
            if (filter.Conditions?.ToJson() == conditions)
            {
                continue;
            }

            using SqliteCommand update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE filters SET conditions = $conditions, revision = revision + 1, updated_ms = $now WHERE id = $id;";
            update.Parameters.AddWithValue("$conditions", conditions);
            update.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            update.Parameters.AddWithValue("$id", rule.Id);
            filled += update.ExecuteNonQuery();
        }

        return filled;
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
