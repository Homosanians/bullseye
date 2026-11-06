using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The matrix in effect kept in step with the subscriptions (F5b; R9): F5b's re-run of F3's copy, and, after the switch, every
/// write the old routes still make (a user's matrix, a user made or their role changed, an alert rule made or changed). For each row of the
/// user's matrix in effect (<see cref="NotificationStore.Rules(SqliteConnection, SqliteTransaction?, string, bool)"/>) with a filter (a system
/// filter, or a rule's public filter):
/// <list type="bullet">
/// <item><b>It sends</b> (push or e-mail; a rule's only while the rule pushes): the user's own subscription has the row's channels, the
/// rule's cooldown as its break (other rows: the camera's), and the level the filter's priority rule starts it at (urgent: important). A new
/// one is paused while the user's mute of the rule lasts. Its pause and quiet hours are the user's and stay.</item>
/// <item><b>It does not send:</b> the user's own subscription to that filter goes.</item>
/// <item><b>A subscription an admin set</b> is never touched: the matrix never knew it.</item>
/// </list>
/// Inside the caller's transaction, so the old route's write and its subscriptions are one.
/// </summary>
public static class SubscriptionSync
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>Whether the switch has happened: the old routes' writes reach the subscriptions only from then on (before it, the re-run does).</summary>
    public static bool Switched(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SubscriptionMigration.ResyncKey);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Every user's subscriptions to the matrix's filters, as their matrix in effect is now; <paramref name="onlyFilter"/>: that filter's only.</summary>
    /// <returns>How many subscriptions were made, changed or removed.</returns>
    public static int Everyone(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now, string? onlyFilter = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        int changed = 0;
        foreach ((string id, bool admin) in Users(connection, transaction))
        {
            changed += User(connection, transaction, id, admin, now, onlyFilter);
        }

        return changed;
    }

    /// <summary>One user's subscriptions to the matrix's filters, their role read here; nothing for a user who is gone.</summary>
    /// <returns>How many subscriptions were made, changed or removed.</returns>
    public static int User(SqliteConnection connection, SqliteTransaction transaction, string userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Users(connection, transaction).FirstOrDefault(user => user.Id == userId) is { Id: not null } found
            ? User(connection, transaction, found.Id, found.Admin, now)
            : 0;
    }

    /// <summary>One user's subscriptions to the matrix's filters, as their matrix in effect is now; <paramref name="onlyFilter"/>: that filter's only.</summary>
    /// <returns>How many subscriptions were made, changed or removed.</returns>
    public static int User(SqliteConnection connection, SqliteTransaction transaction, string userId, bool isAdmin, DateTimeOffset now, string? onlyFilter = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(userId);
        Dictionary<string, AlertRule> rules = AlertRuleStore.List(connection, transaction).ToDictionary(rule => rule.Id, StringComparer.Ordinal);
        AlertRule? cameraEvents = rules.Values.FirstOrDefault(rule => rule.Builtin == BuiltinRules.CameraEvents);
        Dictionary<string, Filter> filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        IReadOnlyList<FilterRule> filterRules = FilterRuleStore.All(connection, transaction);
        Dictionary<string, Subscription> mine = SubscriptionStore.All(connection, transaction)
            .Where(subscription => subscription.UserId == userId).ToDictionary(subscription => subscription.FilterId, StringComparer.Ordinal);
        int changed = 0;
        foreach (RuleSetting row in NotificationStore.Rules(connection, transaction, userId, isAdmin))
        {
            string filterId;
            AlertRule? rule;
            bool sends = row.Push || row.Email;
            if (NotificationTriggers.AlertRuleOf(row.Trigger) is { } ruleId)
            {
                if (!rules.TryGetValue(ruleId, out rule) || !filters.TryGetValue(ruleId, out Filter? ruleFilter)
                    || ruleFilter.Visibility != FilterVisibility.Public || ruleFilter.BuiltIn is not null)
                {
                    continue;
                }

                filterId = ruleId;
                sends &= rule.Push;
            }
            else
            {
                filterId = SystemFilters.IdOf(row.Trigger);
                if (!filters.ContainsKey(filterId))
                {
                    continue;
                }

                rule = SystemFilters.IsCameraEvent(row.Trigger) ? cameraEvents : null;
            }

            if (onlyFilter is not null && filterId != onlyFilter)
            {
                continue;
            }

            Subscription? had = mine.GetValueOrDefault(filterId);
            if (had is { SetBy: not SubscriptionSetBy.Self })
            {
                continue;
            }

            if (!sends)
            {
                if (had is not null)
                {
                    Execute(connection, transaction, "DELETE FROM subscriptions WHERE id = $id;", ("$id", had.Id));
                    changed++;
                }

                continue;
            }

            bool own = rule is { Builtin: null };
            string[] channels = [.. new[] { row.Push ? "push" : null, row.Email ? "email" : null }.OfType<string>()];
            NoticeLevel level = own ? LevelOf(filterRules, filterId, rule!.Priority) : NoticeLevel.Normal;
            TimeSpan? pause = own ? rule!.Cooldown : null;
            if (had is null)
            {
                DateTimeOffset? paused = rule is not null ? MutedUntil(connection, transaction, userId, rule.Id, now) : null;
                SubscriptionStore.Insert(connection, transaction, new Subscription(GlobalIds.New(now, Random), userId, filterId, channels, level, pause, null,
                    SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, paused), now);
                changed++;
            }
            else if (!had.Channels.SequenceEqual(channels, StringComparer.Ordinal) || had.Level != level || had.Break != pause)
            {
                Execute(connection, transaction, "UPDATE subscriptions SET channels = $channels, level = $level, break_ms = $break, updated_ms = $now WHERE id = $id;",
                    ("$id", had.Id), ("$channels", JsonSerializer.Serialize(channels)), ("$level", NoticeLevels.Name(level)),
                    ("$break", pause is { } span ? (long)span.TotalMilliseconds : DBNull.Value), ("$now", now.ToUnixTimeMilliseconds()));
                changed++;
            }
        }

        return changed;
    }

    /// <summary>
    /// The level a subscription to a rule's filter starts at, from the verdict the filter's rules give (owner: an urgent rule's notices say
    /// "Urgent:"): its priority rule's level, or the alert rule's when the filter has none yet.
    /// </summary>
    public static NoticeLevel LevelOf(IEnumerable<FilterRule> rules, string filterId, Priority fallback)
    {
        ArgumentNullException.ThrowIfNull(rules);
        Priority priority = rules.Where(rule => rule.FilterId == filterId).Select(rule => rule.Params).OfType<PriorityParams>().Select(p => (Priority?)p.Level).FirstOrDefault() ?? fallback;
        return NoticeLevels.ForPriority(priority);
    }

    private static DateTimeOffset? MutedUntil(SqliteConnection connection, SqliteTransaction transaction, string userId, string ruleId, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT MAX(until_ms) FROM rule_mutes WHERE user_id = $user AND rule_id = $rule AND until_ms > $now;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$rule", ruleId);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        return command.ExecuteScalar() is long until ? DateTimeOffset.FromUnixTimeMilliseconds(until) : null;
    }

    private static List<(string Id, bool Admin)> Users(SqliteConnection connection, SqliteTransaction transaction)
    {
        var users = new List<(string, bool)>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id, role FROM users ORDER BY created_ms, id;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            users.Add((reader.GetString(0), string.Equals(reader.GetString(1), nameof(Domain.Access.Role.Admin), StringComparison.OrdinalIgnoreCase)));
        }

        return users;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
