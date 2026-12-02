using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// What the copy did: the rules and views it copied, those it found copied already, the places it made, and the views left pending
/// (<see cref="FilterMigration.PendingViews"/>).
/// </summary>
public sealed record FilterCopy(int Rules, int Views, int AlreadyThere, int Places, int Pending);

/// <summary>
/// A project decision, the filters copy: today's alert rules and feed views become filters, once, at the first start of a release that has filters,
/// after day one (which makes the rules on a box that had none; the copy waits until day one's key is there) and before anything reads filters. In one transaction of the control database:
/// <list type="bullet">
/// <item>each <c>alert_rules</c> row becomes a public filter of the same id, revision 1, belonging to the box, its conditions by
/// <see cref="FilterMigrationMap.FromRule"/>; <c>created_by</c> is the user of the rule's "created" entry in the audit (log database), read before
/// the transaction, and null when there is none;</item>
/// <item>each <c>feed_views</c> row becomes a private filter of its owner, of the same id; a view with a rule or priority list is not copied,
/// since no filter condition says that yet (the priority is the rules copy's), and is left pending (<see cref="PendingKey"/>) for the filters sync, never
/// written as a filter that shows something else;</item>
/// <item>every user gets places in today's order: All events, Detections, the rules in their order, then their own views in theirs;</item>
/// <item>a check that every rule and view is there as a filter, else nothing is written.</item>
/// </list>
/// The old tables stay as they are, read by their routes until the filters sync. Keeping the ids keeps <c>rule_mutes</c>, <c>alert_matches</c>,
/// <c>alert_marks</c> and the matrix rows (<c>alert_rule.&lt;id&gt;</c>) naming the filter. The copy skips what is there already, so the sync can run
/// it once more (<see cref="Copy"/>) to take what the old routes wrote in between. A failure leaves everything as it was, for the next start.
/// </summary>
public sealed class FilterMigration(ControlDatabase database, LogDatabase log, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "filters_from_rules_and_views";

    /// <summary>The <c>meta</c> key that lists, as a JSON array, the views the copy left for the filters sync (a rule or priority list).</summary>
    public const string PendingKey = "filters_pending_views";

    /// <summary>The words of a rule's "created" entry in the audit: "&lt;user&gt; created the alert rule &lt;name&gt;." (<c>AlertRulesApi</c>).</summary>
    private const string CreatedWords = " created the alert rule ";

    /// <summary>Conditions that match nothing: an OR group of no group.</summary>
    private static readonly FilterConditions Nothing = new([new AnyOfCondition([])]);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Run();
        }
#pragma warning disable CA1031 // A failed copy changes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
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
        if (HasRun())
        {
            return null;
        }

        // Read before the transaction: the audit is in the log database.
        IReadOnlyDictionary<string, string> creators = Creators();
        FilterCopy? copy = database.Write((connection, transaction) =>
        {
            // Day one makes the rules on a box that had none; until it has run, there is nothing whole to copy.
            if (Done(connection, transaction) || !Has(connection, transaction, DayOneMigration.DoneKey))
            {
                return null;
            }

            FilterCopy made = Copy(connection, transaction, time.GetUtcNow(), creators);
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
            using SqliteConnection connection = database.Connect();
            foreach (string view in PendingViews(connection, null))
            {
                ControlLog.FilterViewPending(logger, view);
            }
        }

        return copy;
    }

    /// <summary>True when the migration has run on this box.</summary>
    public bool HasRun()
    {
        using SqliteConnection connection = database.Connect();
        return Done(connection, null);
    }

    /// <summary>The views the copy left for the filters sync, by id.</summary>
    public static IReadOnlyList<string> PendingViews(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", PendingKey);
        return command.ExecuteScalar() is string text ? JsonSerializer.Deserialize<string[]>(text) ?? [] : [];
    }

    /// <summary>
    /// The copy, inside a caller's transaction: every rule and view not yet a filter becomes one (but a view left pending), every user gets
    /// the places they lack, and then every rule and every view not pending must be a filter of its id and kind. <paramref name="creators"/>
    /// gives a rule's creator by its id.
    /// </summary>
    /// <exception cref="InvalidDataException">A rule or view did not come across; the caller's transaction must be rolled back.</exception>
    public static FilterCopy Copy(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now, IReadOnlyDictionary<string, string> creators)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(creators);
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
                rule.Id, rule.Name, null, FilterVisibility.Public, null, FilterMigrationMap.FromRule(rule), 1, creators.GetValueOrDefault(rule.Id), at, at));
            rulesCopied++;
        }

        // A rule row the store cannot read never matched (AlertRuleStore leaves it out); it comes across as a filter that matches nothing.
        foreach ((string id, string name) in RuleRows(connection, transaction).Where(row => !have.Contains(row.Id)))
        {
            have.Add(id);
            FilterStore.Insert(connection, transaction, new Filter(id, name, null, FilterVisibility.Public, null, Nothing, 1, creators.GetValueOrDefault(id), at, at));
            rulesCopied++;
        }

        var pending = new List<string>();
        foreach ((string id, string userId, string name, string text, long updatedMs) in views)
        {
            if (have.Contains(id))
            {
                already++;
                continue;
            }

            // A view this release could not read showed everything (FeedViewStore); as a filter it keeps that.
            FeedFilter view = FeedFilter.FromJson(text) ?? FeedFilter.Any;
            if (!view.Rules.IsAny || view.Urgency is not null)
            {
                pending.Add(id);
                continue;
            }

            have.Add(id);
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
                .. views.Where(view => view.UserId == user && have.Contains(view.Id)).Select(view => view.Id),
            ];
            foreach (string filterId in order)
            {
                if (FilterStore.Place(connection, transaction, user, filterId))
                {
                    places++;
                }
            }
        }

        WritePending(connection, transaction, pending);
        Check(connection, transaction, [.. views.Where(view => !pending.Contains(view.Id))]);
        return new FilterCopy(rulesCopied, viewsCopied, already, places, pending.Count);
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

    private static void WritePending(SqliteConnection connection, SqliteTransaction transaction, List<string> pending)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = pending.Count == 0
            ? "DELETE FROM meta WHERE key = $key;"
            : "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", PendingKey);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(pending));
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Each rule's creator: the user of its first "created" entry in the audit, found by the rule's id (the entry's target, written since
    /// filters) or else by its name in the entry's words. A rule renamed before its id was written has none.
    /// </summary>
    private Dictionary<string, string> Creators()
    {
        List<(string Id, string Name)> rules;
        using (SqliteConnection control = database.Connect())
        {
            rules = RuleRows(control, null);
        }

        var creators = new Dictionary<string, string>(StringComparer.Ordinal);
        using SqliteConnection connection = log.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT actor_id FROM audit
            WHERE action = $action AND actor_id IS NOT NULL AND instr(description, $words) > 0
                AND (target = $id OR (target IS NULL AND substr(description, -length($suffix)) = $suffix))
            ORDER BY target = $id DESC, at_ms, id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$action", AuditActions.AlertRuleChanged);
        command.Parameters.AddWithValue("$words", CreatedWords);
        SqliteParameter id = command.Parameters.Add("$id", SqliteType.Text);
        SqliteParameter suffix = command.Parameters.Add("$suffix", SqliteType.Text);
        foreach ((string ruleId, string name) in rules)
        {
            id.Value = ruleId;
            suffix.Value = CreatedWords + name + ".";
            if (command.ExecuteScalar() is string actor)
            {
                creators[ruleId] = actor;
            }
        }

        return creators;
    }

    /// <summary>Every rule row, read or not by the store.</summary>
    private static List<(string Id, string Name)> RuleRows(SqliteConnection connection, SqliteTransaction? transaction)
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
