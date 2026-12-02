using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>The filters, the subscriptions and the rules on filters as one read saw them, with the stamp they were read at.</summary>
public sealed record FilterSnapshot(
    long Stamp,
    IReadOnlyDictionary<string, Filter> Filters,
    IReadOnlyList<Subscription> Subscriptions,
    IReadOnlyList<FilterRule> Rules);

/// <summary>
/// The filters, subscriptions and rules on filters in memory for the readers at event time (a precondition of the subscriptions and rules copies):
/// read again only when <c>filter_stamp</c> has moved, which every write of any of them raises (the control database's triggers), whatever
/// path wrote it. One read of the stamp per call; one snapshot read in one transaction when it moved. May be used from several threads at once.
/// </summary>
public sealed class FilterCache(ControlDatabase database)
{
    private readonly Lock _gate = new();
    private FilterSnapshot? _current;

    /// <summary>How many times the snapshot was read (a test's look at the cache).</summary>
    public int Reads { get; private set; }

    /// <summary>The snapshot as of now: the kept one when the stamp has not moved.</summary>
    public FilterSnapshot Current()
    {
        using SqliteConnection connection = database.Connect();
        long stamp = Stamp(connection, null);
        lock (_gate)
        {
            if (_current is { } kept && kept.Stamp == stamp)
            {
                return kept;
            }
        }

        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        long read = Stamp(connection, transaction);
        var snapshot = new FilterSnapshot(
            read,
            FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal),
            SubscriptionStore.All(connection, transaction),
            FilterRuleStore.All(connection, transaction));
        transaction.Commit();
        lock (_gate)
        {
            if (_current is null || _current.Stamp <= read)
            {
                _current = snapshot;
            }

            Reads++;
            return snapshot;
        }
    }

    private static long Stamp(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT stamp FROM filter_stamp WHERE id = 1;";
        return command.ExecuteScalar() is long stamp ? stamp : -1;
    }
}
