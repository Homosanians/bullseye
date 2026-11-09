using System.Globalization;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one run of <see cref="RetiredSystemFilters"/> removed.</summary>
/// <param name="Filters">The retired system filters.</param>
/// <param name="Subscriptions">Their subscriptions.</param>
/// <param name="Places">Their places in the users' lists.</param>
public sealed record RetiredFilters(int Filters, int Subscriptions, int Places);

/// <summary>
/// Removes the system filters that can never fire: our detector's old rows,
/// <c>system:server_analytics.&lt;label&gt;</c> (<see cref="SystemFilters.IsRetired"/>). Every alert of the detector names its rule and is told
/// through the rule's filter, so these filters and their subscriptions are dead leftovers of the matrix. Once, in one transaction with the
/// <c>meta</c> key <see cref="DoneKey"/>: each filter goes with its subscriptions, places, rules and audience. It waits for nothing: since
/// <see cref="SystemFilters.Triggers"/> leaves them out, nothing makes them again. A failure writes nothing, is logged, and is tried again at the
/// next start.
/// </summary>
public sealed class RetiredSystemFilters(ControlDatabase database, ILogger logger, IAuditLog? audit = null) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "retired_system_filters";

    // Every table that names a filter; each is cleared by hand, whatever the foreign keys' pragma.
    private static readonly string[] Children = ["filter_places", "filter_rules", "filter_audiences", "filter_audience_leaves"];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        RetiredFilters? removed;
        try
        {
            removed = Run();
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.RetiredFiltersFailed(logger, error.GetType().Name);
            return Task.CompletedTask;
        }

        if (removed is not { Filters: > 0 })
        {
            return Task.CompletedTask;
        }

        // The removal is stored: what follows can fail only on its own, never as "nothing was changed".
        ControlLog.RetiredFiltersRemoved(logger, removed.Filters, removed.Subscriptions, removed.Places);
        try
        {
            audit?.Write(new AuditEntry(AuditActions.FilterChanged, "done", "system", null, null, null, null,
                string.Create(CultureInfo.InvariantCulture,
                    $"Removed {removed.Filters} system filters of Bullseye's detector that could never notify, with their {removed.Subscriptions} subscriptions; its alerts are told through their alert rules' filters."),
                null));
        }
#pragma warning disable CA1031 // The filters are removed; an audit that fails must not undo or hide that.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.RetiredFiltersAuditFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already.</summary>
    /// <param name="fail">For tests: called inside the transaction after the subscriptions are removed, to show a failure leaves nothing.</param>
    /// <returns>What it removed; null when it had run already.</returns>
    public RetiredFilters? Run(Action? fail = null)
    {
        return database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction))
            {
                return (RetiredFilters?)null;
            }

            int filters = 0, subscriptions = 0, places = 0;
            foreach (Filter filter in FilterStore.All(connection, transaction).Where(filter => SystemFilters.IsRetired(filter.BuiltIn)))
            {
                subscriptions += Execute(connection, transaction, "DELETE FROM subscriptions WHERE filter_id = $id;", filter.Id);
                foreach (string table in Children)
                {
                    int gone = Execute(connection, transaction, $"DELETE FROM {table} WHERE filter_id = $id;", filter.Id);
                    places += table == "filter_places" ? gone : 0;
                }

                fail?.Invoke();
                // The guard that keeps a system filter is for the box's own rows: these lose their built-in mark first, here only (as
                // Camera alarms retires the cameras' rows).
                Execute(connection, transaction, "UPDATE filters SET built_in = NULL WHERE id = $id;", filter.Id);
                FilterStore.Delete(connection, transaction, filter.Id);
                filters++;
            }

            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
                done.Parameters.AddWithValue("$key", DoneKey);
                done.ExecuteNonQuery();
            }

            return new RetiredFilters(filters, subscriptions, places);
        });
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteNonQuery();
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
