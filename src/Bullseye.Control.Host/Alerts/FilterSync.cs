using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// The old routes keep their filters in step for one release (R9; F5's ruling): <c>alert-rules*</c>, the zone editor's rules and
/// <c>feed-views*</c> keep reading and writing their own tables, and each write also writes the matching filter and its rules, inside the same
/// transaction:
/// <list type="bullet">
/// <item>a new or changed rule becomes its public filter (same id, <see cref="FilterMigrationMap.WithFacts"/>, the revision raised only when the
/// conditions' text changes, a name taken by another public filter given " (2)"), with its priority rule and, but for the built-in rule, its
/// keep-footage rule, both on or off with the rule; a deleted rule takes its filter with it;</item>
/// <item>a new or changed view becomes its owner's private filter (same id, <see cref="FilterMigrationMap.FromView"/>); a view with a rule or
/// priority list has no filter form and stays pending, as F1 left it; a deleted view takes its filter;</item>
/// <item>a mute pauses only the muting user's own subscription to the rule's filter, admins' too: a mute is notifications only (owner,
/// 2026-11-06), never the filter's rules.</item>
/// </list>
/// Nothing is synced before the copy that would make it has run (its <c>meta</c> key), so a one-shot migration never meets a row it would make.
/// Who gets notices of a rule (its push, its matrix rows) is synced here once the box has switched (<see cref="SubscriptionSync"/>); before it,
/// F5b's re-run of the subscriptions copy does it.
/// </summary>
public static class FilterSync
{
    /// <summary>
    /// A new or changed rule: its public filter and its rules. Once switched (F5b, review finding 1) the new tables are the truth: a change of
    /// an existing rule (<paramref name="before"/> given) carries only the fields it changed (the name, the conditions, the priority, on or off),
    /// never re-copying the others over what the new routes wrote. Before the switch, and for a new rule, everything is copied.
    /// </summary>
    /// <param name="before">The rule as it was, when an old route changed it: the subscriptions still at its cooldown and priority follow.</param>
    public static void Rule(SqliteConnection connection, SqliteTransaction transaction, AlertRule rule, string? userId, DateTimeOffset now, AlertRule? before = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(rule);
        if (!Has(connection, transaction, FilterMigration.DoneKey))
        {
            return;
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        FilterConditions conditions = FilterMigrationMap.WithFacts(rule);
        Filter? stored = FilterStore.Find(connection, transaction, rule.Id);
        if (stored is { Visibility: not FilterVisibility.Public } or { BuiltIn: not null })
        {
            return;
        }

        bool switched = SubscriptionSync.Switched(connection, transaction);
        bool delta = switched && stored is not null && before is not null;
        bool named = !delta || before!.Name != rule.Name;
        bool conditioned = !delta || FilterMigrationMap.WithFacts(before!).ToJson() != conditions.ToJson();
        bool prioritised = !delta || before!.Priority != rule.Priority;
        bool turned = !delta || before!.Enabled != rule.Enabled;
        string name = named ? FreeName(connection, transaction, rule.Name, rule.Id, null) : stored!.Name;
        if (stored is null)
        {
            FilterStore.Insert(connection, transaction, new Filter(rule.Id, name, null, FilterVisibility.Public, null, conditions, 1, userId, at, at));
            FilterStore.PlaceForEveryone(connection, transaction, rule.Id);
        }
        else if (named || conditioned)
        {
            Update(connection, transaction, rule.Id, name, conditioned ? conditions : stored.Conditions!, at);
        }

        if (!Has(connection, transaction, FilterRuleMigration.DoneKey))
        {
            return;
        }

        var rules = new List<(string Kind, FilterRuleParams Params)> { (FilterRuleKinds.Priority, new PriorityParams(rule.Priority)) };
        if (rule.Builtin is null)
        {
            rules.Add((FilterRuleKinds.KeepFootage, new KeepFootageParams()));
        }

        foreach ((string kind, FilterRuleParams @params) in rules)
        {
            bool carries = kind == FilterRuleKinds.Priority ? prioritised : !delta;
            if (!carries && !turned)
            {
                continue;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE filter_rules SET {(carries ? "params = $params, " : string.Empty)}{(turned ? "enabled = $enabled, " : string.Empty)}updated_ms = $now WHERE filter_id = $filter AND kind = $kind;";
            command.Parameters.AddWithValue("$filter", rule.Id);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$params", FilterRuleParams.ToJson(@params));
            command.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("$now", at.ToUnixTimeMilliseconds());
            if (command.ExecuteNonQuery() == 0 && carries)
            {
                FilterRuleStore.Insert(connection, transaction, new FilterRule(FilterRuleMigration.IdOf(rule.Id, kind), rule.Id, kind, @params, rule.Enabled, null, userId, at, at));
            }
        }

        // F5b (R9): once switched, who gets the rule's notices (its push, the matrix rows it is made from, its cooldown as the break, its
        // priority as the starting level) is the subscriptions' too, written in the same step.
        // Only when what decides the notices changed (review finding 2): a rename never touches anyone's subscription.
        if (switched && (before is null || before.Push != rule.Push || before.Cooldown != rule.Cooldown || before.Priority != rule.Priority
            || !before.MatrixFrom.SequenceEqual(rule.MatrixFrom, StringComparer.Ordinal)))
        {
            SubscriptionSync.Everyone(connection, transaction, at, rule.Id,
                before: before is null ? null : new RuleBefore(before.Id, before.Cooldown, before.Priority));
        }
    }

    /// <summary>A deleted rule: its filter goes, with its places, subscriptions and rules.</summary>
    public static void RuleGone(SqliteConnection connection, SqliteTransaction transaction, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (FilterStore.Find(connection, transaction, ruleId) is { Visibility: FilterVisibility.Public, BuiltIn: null })
        {
            FilterStore.Delete(connection, transaction, ruleId);
        }
    }

    /// <summary>
    /// A new or changed view: its owner's private filter, placed at the end of their list. A view with a rule or priority list stays pending
    /// (<see cref="FilterMigration.PendingKey"/>). Past the 100 private filters the database refuses it, and the caller's write with it.
    /// </summary>
    public static void View(SqliteConnection connection, SqliteTransaction transaction, string viewId, string userId, string viewName, FeedFilter view, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(view);
        if (!Has(connection, transaction, FilterMigration.DoneKey))
        {
            return;
        }

        Filter? stored = FilterStore.Find(connection, transaction, viewId);
        if (stored is not null && stored.OwnerUserId != userId)
        {
            return;
        }

        if (!view.Rules.IsAny || view.Priority is not null)
        {
            // No filter condition says "matched by that rule" or "of that priority": the view stays as it is, and pending.
            Pending(connection, transaction, viewId, add: true);
            return;
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        FilterConditions conditions = FilterMigrationMap.FromView(view);
        string name = FreeName(connection, transaction, viewName, viewId, userId);
        if (stored is null)
        {
            FilterStore.Insert(connection, transaction, new Filter(viewId, name, userId, FilterVisibility.Private, null, conditions, 1, userId, at, at));
            FilterStore.Place(connection, transaction, userId, viewId);
        }
        else
        {
            Update(connection, transaction, viewId, name, conditions, at);
        }

        Pending(connection, transaction, viewId, add: false);
    }

    /// <summary>A deleted view: its private filter goes, and it is no longer pending.</summary>
    public static void ViewGone(SqliteConnection connection, SqliteTransaction transaction, string viewId, string userId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (FilterStore.Find(connection, transaction, viewId) is { } stored && stored.OwnerUserId == userId)
        {
            FilterStore.Delete(connection, transaction, viewId);
        }

        if (Has(connection, transaction, FilterMigration.PendingKey))
        {
            Pending(connection, transaction, viewId, add: false);
        }
    }

    /// <summary>
    /// A mute made (<paramref name="until"/>) or ended (null, <paramref name="ended"/> its end), in the mute's own write: the user's own
    /// subscription to the rule's filter, and nothing else. A mute pauses it until its end unless a pause it has lasts longer; its end clears
    /// only the pause it made, never one set through <c>filters/{id}/subscription</c>. A mute is notifications only, for everyone, admins
    /// included: it never turns the filter's rules off; that is the admin's explicit <c>filters/{id}/rules</c>
    /// route. The built-in camera events rule (<paramref name="cameraEvents"/>) stood for every camera event's row, so its mute pauses the user's
    /// subscriptions to the camera events' system filters, as F3's copy read it.
    /// </summary>
    public static void Muted(
        SqliteConnection connection, SqliteTransaction transaction, string userId, string ruleId, bool cameraEvents, DateTimeOffset? until, DateTimeOffset? ended,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        IEnumerable<string> filters = [ruleId];
        if (cameraEvents)
        {
            filters = filters.Concat(FilterStore.All(connection, transaction)
                .Where(filter => SystemFilters.TriggerOf(filter.BuiltIn) is { } trigger && SystemFilters.IsCameraEvent(trigger)).Select(filter => filter.Id));
        }

        foreach (string filter in filters)
        {
            if (until is { } end)
            {
                SubscriptionStore.PauseAtLeast(connection, transaction, userId, filter, end, now);
            }
            else if (ended is { } was)
            {
                SubscriptionStore.EndPauseOf(connection, transaction, userId, filter, was, now);
            }
        }
    }

    /// <summary>
    /// The name, or the first of "name (2)", "name (3)" … that no other filter of the same kind has (public filters among themselves, a user's
    /// private ones among theirs), cut to fit 60 characters.
    /// </summary>
    private static string FreeName(SqliteConnection connection, SqliteTransaction transaction, string name, string selfId, string? ownerId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ownerId is null
            ? "SELECT 1 FROM filters WHERE owner_user_id IS NULL AND built_in IS NULL AND id <> $self AND lower(name) = lower($name);"
            : "SELECT 1 FROM filters WHERE owner_user_id = $owner AND id <> $self AND lower(name) = lower($name);";
        command.Parameters.AddWithValue("$self", selfId);
        command.Parameters.AddWithValue("$owner", (object?)ownerId ?? DBNull.Value);
        SqliteParameter asked = command.Parameters.Add("$name", SqliteType.Text);
        for (int n = 1; ; n++)
        {
            string suffix = n == 1 ? string.Empty : $" ({n})";
            string candidate = name.Length + suffix.Length > FilterLimits.MaxNameLength ? name[..(FilterLimits.MaxNameLength - suffix.Length)].TrimEnd() + suffix : name + suffix;
            asked.Value = candidate;
            if (command.ExecuteScalar() is null)
            {
                return candidate;
            }
        }
    }

    private static void Update(SqliteConnection connection, SqliteTransaction transaction, string id, string name, FilterConditions conditions, DateTimeOffset at)
    {
        string text = conditions.ToJson();
        bool changed = FilterStore.ConditionsText(connection, transaction, id) != text;
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE filters SET name = $name, conditions = $conditions, revision = revision + $bump, updated_ms = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$conditions", text);
        command.Parameters.AddWithValue("$bump", changed ? 1 : 0);
        command.Parameters.AddWithValue("$now", at.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static void Pending(SqliteConnection connection, SqliteTransaction transaction, string viewId, bool add)
    {
        var pending = new SortedSet<string>(FilterMigration.PendingViews(connection, transaction), StringComparer.Ordinal);
        if (!(add ? pending.Add(viewId) : pending.Remove(viewId)))
        {
            return;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = pending.Count == 0
            ? "DELETE FROM meta WHERE key = $key;"
            : "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", FilterMigration.PendingKey);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(pending));
        command.ExecuteNonQuery();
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
