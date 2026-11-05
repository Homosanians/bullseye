using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>What the copy did: the rules and views it copied, those it found copied already, and the places it made.</summary>
public sealed record FilterCopy(int Rules, int Views, int AlreadyThere, int Places);

/// <summary>
/// A project decision, filters rework F1: today's alert rules and feed views become filters, once, at the first start of a release that has filters,
/// after day one (which makes the rules on a box that had none; the copy waits until day one's key is there) and before anything reads filters. In one transaction of the control database:
/// <list type="bullet">
/// <item>each <c>alert_rules</c> row becomes a public filter of the same id, revision 1, belonging to the box (<c>created_by</c> null: a rule kept
/// no creator), its conditions by <see cref="FilterMigrationMap.FromRule"/>;</item>
/// <item>each <c>feed_views</c> row becomes a private filter of its owner, of the same id;</item>
/// <item>every user gets places in today's order: All events, Detections, the rules in their order, then their own views in theirs;</item>
/// <item>a check that every rule and view is there as a filter, else nothing is written.</item>
/// </list>
/// The old tables stay as they are, read by their routes until F5. Keeping the ids keeps <c>rule_mutes</c>, <c>alert_matches</c>,
/// <c>alert_marks</c> and the matrix rows (<c>alert_rule.&lt;id&gt;</c>) naming the filter. The copy skips what is there already, so F5 can run
/// it once more (<see cref="Copy"/>) to take what the old routes wrote in between. A failure leaves everything as it was, for the next start.
/// </summary>
public sealed class FilterMigration(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "filters_from_rules_and_views";

    /// <summary>Conditions that match nothing: an OR group of no group.</summary>
    private static readonly FilterConditions Nothing = new([new AnyOfCondition([])]);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Run();
        }
        catch (Exception error) when (error is SqliteException or InvalidDataException)
        {
            ControlLog.FiltersMigrationFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already.</summary>
    /// <returns>What it copied; null when it had run, or when day one has not (the next start tries again).</returns>
    /// <exception cref="SqliteException">Nothing was written.</exception>
    /// <exception cref="InvalidDataException">A rule or view did not come across; nothing was written.</exception>
    public FilterCopy? Run()
    {
        FilterCopy? copy = database.Write((connection, transaction) =>
        {
            // Day one makes the rules on a box that had none; until it has run, there is nothing whole to copy.
            if (Done(connection, transaction) || !Has(connection, transaction, DayOneMigration.DoneKey))
            {
                return null;
            }

            FilterCopy made = Copy(connection, transaction, time.GetUtcNow());
            using SqliteCommand done = connection.CreateCommand();
            done.Transaction = transaction;
            done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value);";
            done.Parameters.AddWithValue("$key", DoneKey);
            done.Parameters.AddWithValue("$value", time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            done.ExecuteNonQuery();
            return made;
        });

        if (copy is not null)
        {
            ControlLog.FiltersMigrated(logger, copy.Rules, copy.Views, copy.Places);
        }

        return copy;
    }

    /// <summary>True when the migration has run on this box.</summary>
    public bool HasRun()
    {
        using SqliteConnection connection = database.Connect();
        return Done(connection, null);
    }

    /// <summary>
    /// The copy, inside a caller's transaction: every rule and view not yet a filter becomes one, every user gets the places they lack, and
    /// then every rule and view must be a filter of its id and kind.
    /// </summary>
    /// <exception cref="InvalidDataException">A rule or view did not come across; the caller's transaction must be rolled back.</exception>
    public static FilterCopy Copy(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        IReadOnlyList<AlertRule> rules = AlertRuleStore.List(connection, transaction);
        IReadOnlyList<(string Id, string UserId, string Name, string Filter, long UpdatedMs)> views = Views(connection, transaction);
        var have = new HashSet<string>(FilterStore.All(connection, transaction).Select(filter => filter.Id), StringComparer.Ordinal);
        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        int rulesCopied = 0, viewsCopied = 0, already = 0;
        foreach (AlertRule rule in rules)
        {
            if (!have.Add(rule.Id))
            {
                already++;
                continue;
            }

            FilterStore.Insert(connection, transaction, new Filter(
                rule.Id, rule.Name, null, FilterVisibility.Public, null, FilterMigrationMap.FromRule(rule), 1, null, at, at));
            rulesCopied++;
        }

        // A rule row the store cannot read never matched (AlertRuleStore leaves it out); it comes across as a filter that matches nothing.
        foreach ((string id, string name) in RuleRows(connection, transaction).Where(row => !have.Contains(row.Id)))
        {
            have.Add(id);
            FilterStore.Insert(connection, transaction, new Filter(id, name, null, FilterVisibility.Public, null, Nothing, 1, null, at, at));
            rulesCopied++;
        }

        foreach ((string id, string userId, string name, string text, long updatedMs) in views)
        {
            if (!have.Add(id))
            {
                already++;
                continue;
            }

            // A view this release could not read showed everything (FeedViewStore); as a filter it keeps that.
            FeedFilter view = FeedFilter.FromJson(text) ?? FeedFilter.Any;
            DateTimeOffset updated = DateTimeOffset.FromUnixTimeMilliseconds(updatedMs);
            FilterStore.Insert(connection, transaction, new Filter(
                id, name, userId, FilterVisibility.Private, null, FilterMigrationMap.FromView(view), 1, userId, updated, updated));
            viewsCopied++;
        }

        // Today's order: the built-ins, the rules in their order (the Alerts list they made), then the user's own views in theirs.
        int places = 0;
        List<string> ruleOrder = [.. RuleRows(connection, transaction).Select(row => row.Id)];
        foreach (string user in Users(connection, transaction))
        {
            IEnumerable<string> order =
            [
                BuiltInFilters.AllEventsId,
                BuiltInFilters.DetectionsId,
                .. ruleOrder,
                .. views.Where(view => view.UserId == user).Select(view => view.Id),
            ];
            foreach (string filterId in order)
            {
                if (FilterStore.Place(connection, transaction, user, filterId))
                {
                    places++;
                }
            }
        }

        Check(connection, transaction, views);
        return new FilterCopy(rulesCopied, viewsCopied, already, places);
    }

    private static void Check(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<(string Id, string UserId, string Name, string Filter, long UpdatedMs)> views)
    {
        Dictionary<string, Filter> filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        foreach ((string id, _) in RuleRows(connection, transaction))
        {
            if (!filters.TryGetValue(id, out Filter? filter) || filter.Visibility != FilterVisibility.Public || filter.Conditions is null)
            {
                throw new InvalidDataException($"The alert rule {id} did not come across as a public filter.");
            }
        }

        foreach ((string id, string userId, _, _, _) in views)
        {
            if (!filters.TryGetValue(id, out Filter? filter) || filter.OwnerUserId != userId || filter.Conditions is null)
            {
                throw new InvalidDataException($"The feed view {id} did not come across as a private filter of its owner.");
            }
        }

        foreach (string builtIn in new[] { BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId })
        {
            if (!filters.ContainsKey(builtIn))
            {
                throw new InvalidDataException($"The built-in filter {builtIn} is missing.");
            }
        }
    }

    private static List<(string Id, string UserId, string Name, string Filter, long UpdatedMs)> Views(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, user_id, name, filter, updated_ms FROM feed_views ORDER BY user_id, position, id;";
        var views = new List<(string, string, string, string, long)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            views.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4)));
        }

        return views;
    }

    /// <summary>Every rule row, read or not by the store.</summary>
    private static List<(string Id, string Name)> RuleRows(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, name FROM alert_rules ORDER BY position, id;";
        var rows = new List<(string, string)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    private static List<string> Users(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id FROM users ORDER BY id;";
        var users = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            users.Add(reader.GetString(0));
        }

        return users;
    }

    private static bool Done(SqliteConnection connection, SqliteTransaction? transaction) => Has(connection, transaction, DoneKey);

    private static bool Has(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
