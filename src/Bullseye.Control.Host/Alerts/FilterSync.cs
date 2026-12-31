using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// The old routes keep their filters in step for one release: <c>alert-rules*</c>, the zone editor's rules and
/// <c>feed-views*</c> keep reading and writing their own tables, and each write also writes the matching filter and its rules, inside the same
/// transaction:
/// <list type="bullet">
/// <item>a new or changed rule becomes its public filter (same id, <see cref="FilterMigrationMap.WithFacts"/>, the revision raised only when the
/// conditions' text changes, a name taken by another public filter given " (2)"), with its urgency rule and, but for the built-in rule, its
/// keep-footage rule, both on or off with the rule; a deleted rule takes its filter with it;</item>
/// <item>a new or changed view becomes its owner's private filter (same id, <see cref="FilterMigrationMap.FromView"/>); a view with a rule or
/// urgency list has no filter form and stays pending, as the filters copy left it; a deleted view takes its filter;</item>
/// <item>a mute pauses only the muting user's own subscription to the rule's filter, admins' too: a mute is notifications only (owner,
/// 2026-11-06), never the filter's rules.</item>
/// </list>
/// Nothing is synced before the copy that would make it has run (its <c>meta</c> key), so a one-shot migration never meets a row it would make.
/// Who gets notices of a rule (its push, its matrix rows) is synced here once the box has switched (<see cref="SubscriptionSync"/>); before it,
/// the switchover's re-run of the subscriptions copy does it.
/// </summary>
public static class FilterSync
{
    /// <summary>
    /// A new or changed rule: its public filter and its rules. Once switched the new tables are the truth: a change of
    /// an existing rule (<paramref name="before"/> given) carries only the fields it changed (the name, the conditions, the urgency, on or off),
    /// never re-copying the others over what the new routes wrote. Before the switch, and for a new rule, everything is copied. A module's filter is
    /// its list's, never a rule's: it is left alone.
    /// </summary>
    /// <param name="before">The rule as it was, when an old route changed it: the subscriptions still at its cooldown and urgency follow.</param>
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
        if (stored is { Visibility: not FilterVisibility.Public } or { BuiltIn: not null } or { Module: not null })
        {
            return;
        }

        bool switched = SubscriptionSync.Switched(connection, transaction);
        bool delta = switched && stored is not null && before is not null;
        bool named = !delta || before!.Name != rule.Name;
        bool conditioned = !delta || FilterMigrationMap.WithFacts(before!).ToJson() != conditions.ToJson();
        bool prioritised = !delta || before!.Urgency != rule.Urgency;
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

        // The rule's urgency is its filter's.
        var rules = new List<(string Kind, FilterRuleParams Params)> { (FilterRuleKinds.Urgency, new UrgencyParams(rule.Urgency)) };
        if (rule.Builtin is null)
        {
            rules.Add((FilterRuleKinds.KeepFootage, new KeepFootageParams()));
        }

        foreach ((string kind, FilterRuleParams @params) in rules)
        {
            bool carries = kind == FilterRuleKinds.Urgency ? prioritised : !delta;
            if (!carries && !turned)
            {
                continue;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            // A priority rule UrgencyMigration has not rewritten yet is the same rule: it becomes the urgency rule here, never a second one.
            // A priority rule's params are rewritten with its kind (a priority's text is not an urgency's); an urgency rule's only when the urgency changed.
            command.CommandText = $"UPDATE filter_rules SET {(carries ? "params = $params, " : "params = CASE WHEN kind <> $kind THEN $params ELSE params END, ")}kind = $kind, {(turned ? "enabled = $enabled, " : string.Empty)}updated_ms = $now WHERE filter_id = $filter AND kind IN ($kind, $legacy);";
            command.Parameters.AddWithValue("$filter", rule.Id);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$legacy", kind == FilterRuleKinds.Urgency ? FilterRuleKinds.LegacyPriority : kind);
            command.Parameters.AddWithValue("$params", FilterRuleParams.ToJson(@params));
            command.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
            command.Parameters.AddWithValue("$now", at.ToUnixTimeMilliseconds());
            if (command.ExecuteNonQuery() == 0 && carries)
            {
                FilterRuleStore.Insert(connection, transaction, new FilterRule(FilterRuleMigration.IdOf(rule.Id, kind), rule.Id, kind, @params, rule.Enabled, null, userId, at, at));
            }
        }

        // Once switched, who gets the rule's notices (its push, the matrix rows it is made from, its cooldown as the break, its
        // urgency as the starting level) is the subscriptions' too, written in the same step.
        // Only when what decides the notices changed: a rename never touches anyone's subscription.
        if (switched && (before is null || before.Push != rule.Push || before.Cooldown != rule.Cooldown || before.Urgency != rule.Urgency
            || !before.MatrixFrom.SequenceEqual(rule.MatrixFrom, StringComparer.Ordinal)))
        {
            SubscriptionSync.Everyone(connection, transaction, at, rule.Id,
                before: before is null ? null : new RuleBefore(before.Id, before.Cooldown, before.Urgency));
        }
    }

    /// <summary>A deleted rule: its filter goes, with its places, subscriptions and rules; never a module's, which goes with its list alone.</summary>
    public static void RuleGone(SqliteConnection connection, SqliteTransaction transaction, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (FilterStore.Find(connection, transaction, ruleId) is { Visibility: FilterVisibility.Public, BuiltIn: null, Module: null })
        {
            FilterStore.Delete(connection, transaction, ruleId);
        }
    }

    /// <summary>
    /// A new or changed view: its owner's private filter, placed at the end of their list. A view with a rule or urgency list stays pending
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

        string? note = null;
        if (!view.Rules.IsAny || view.Urgency is not null)
        {
            if (!SubscriptionSync.Switched(connection, transaction))
            {
                // No filter condition says "matched by that rule" or "of that urgency": until the switch the view stays as it is, and pending.
                Pending(connection, transaction, viewId, add: true);
                return;
            }

            // Once switched (owner's decision), the lists are dropped with a note, as the re-run does for the pending views.
            (view, note) = Dropped(connection, transaction, view);
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        FilterConditions conditions = FilterMigrationMap.FromView(view);
        string name = FreeName(connection, transaction, viewName, viewId, userId);
        if (stored is null)
        {
            FilterStore.Insert(connection, transaction, new Filter(viewId, name, userId, FilterVisibility.Private, null, conditions, 1, userId, at, at) { Note = note });
            FilterStore.Place(connection, transaction, userId, viewId);
        }
        else
        {
            Update(connection, transaction, viewId, name, conditions, at);
            if (note is not null)
            {
                SetNote(connection, transaction, viewId, note);
            }
        }

        Pending(connection, transaction, viewId, add: false);
    }

    /// <summary>
    /// The switchover (owner's decision: each rule is its own filter, and critical has its own lane, a better replacement): every pending view with a
    /// rule or urgency list becomes its owner's private filter with its other conditions, the lists dropped, and a note that says so. A view
    /// whose owner already has 100 private filters stays pending (logged by the caller's count). Inside the re-run's transaction.
    /// </summary>
    /// <returns>How many views were made filters.</returns>
    public static int PendingViews(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        int made = 0;
        foreach (string id in FilterMigration.PendingViews(connection, transaction))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT v.user_id, v.name, v.filter, (SELECT COUNT(*) FROM filters f WHERE f.owner_user_id = v.user_id AND f.id <> v.id)
                FROM feed_views v WHERE v.id = $id;
                """;
            command.Parameters.AddWithValue("$id", id);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                Pending(connection, transaction, id, add: false);
                continue;
            }

            (string user, string name, FeedFilter view, long owned) = (reader.GetString(0), reader.GetString(1), FeedFilter.FromJson(reader.GetString(2)) ?? FeedFilter.Any, reader.GetInt64(3));
            reader.Close();
            if (owned >= FilterLimits.MaxPrivatePerUser)
            {
                continue;
            }

            (FeedFilter kept, string? note) = Dropped(connection, transaction, view);
            DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
            FilterConditions conditions = FilterMigrationMap.FromView(kept);
            if (FilterStore.Find(connection, transaction, id) is null)
            {
                FilterStore.Insert(connection, transaction, new Filter(id, FreeName(connection, transaction, name, id, user), user, FilterVisibility.Private, null, conditions, 1, user, at, at) { Note = note });
                FilterStore.Place(connection, transaction, user, id);
            }
            else
            {
                Update(connection, transaction, id, FreeName(connection, transaction, name, id, user), conditions, at);
                SetNote(connection, transaction, id, note);
            }

            Pending(connection, transaction, id, add: false);
            made++;
        }

        return made;
    }

    /// <summary>The view without its rule and urgency lists, and the note that says what was dropped and where to look instead.</summary>
    private static (FeedFilter View, string? Note) Dropped(SqliteConnection connection, SqliteTransaction transaction, FeedFilter view)
    {
        var notes = new List<string>();
        if (!view.Rules.IsAny)
        {
            string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(rule => FilterStore.Find(connection, transaction, rule)?.Name ?? rule));
            notes.Add(view.Rules.Include.Count > 0
                ? $"Rule limit removed: open the {Names(view.Rules.Include)} filter{(view.Rules.Include.Count > 1 ? "s" : string.Empty)} instead."
                : $"Rule limit removed: it left out {Names(view.Rules.LeaveOut)}.");
        }

        if (view.Urgency is { } urgency)
        {
            notes.Add(urgency == NoticeLevel.Critical
                ? "Critical limit removed: critical events have their own lane."
                : "Normal limit removed: critical events have their own lane, the rest follow it.");
        }

        string? note = notes.Count == 0 ? null : string.Join(' ', notes);
        if (note is { Length: > MaxNote })
        {
            note = note[..(MaxNote - 1)].TrimEnd() + "…";
        }

        return (view with { Rules = Pick.Any<string>(), Urgency = null }, note);
    }

    /// <summary>The longest note kept.</summary>
    public const int MaxNote = 200;

    private static void SetNote(SqliteConnection connection, SqliteTransaction transaction, string id, string? note)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE filters SET note = $note WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        command.ExecuteNonQuery();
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
    /// subscriptions to the camera events' system filters, as the subscriptions copy read it.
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
    /// The name, or the first of "name (2)", "name (3)" … that no other filter of the same kind has (people's public filters among themselves, a user's
    /// private ones among theirs), cut to fit 60 characters.
    /// </summary>
    private static string FreeName(SqliteConnection connection, SqliteTransaction transaction, string name, string selfId, string? ownerId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ownerId is null
            ? "SELECT 1 FROM filters WHERE owner_user_id IS NULL AND built_in IS NULL AND module IS NULL AND id <> $self AND lower(name) = lower($name);"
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
