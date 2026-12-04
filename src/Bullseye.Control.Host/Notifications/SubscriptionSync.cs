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
/// The matrix in effect kept in step with the subscriptions: the switchover's re-run of the subscriptions copy, and, after the switch, every
/// write the old routes still make (a user's matrix, a user made or their role changed, an alert rule made or changed). For each row of the
/// user's matrix in effect (<see cref="NotificationStore.Rules(SqliteConnection, SqliteTransaction?, string, bool)"/>) with a filter (a system
/// filter, or a rule's public filter):
/// <list type="bullet">
/// <item><b>It sends</b> (push or e-mail; a rule's only while the rule pushes): the user's own subscription has the row's channels. A new
/// one starts at the rule's cooldown as its break (other rows: the camera's), at the level the filter's urgency rule starts it at (critical:
/// important), and paused while the user's mute of the rule lasts. An existing one keeps its level, break, pause and quiet hours, which the user
/// may have set through <c>filters/{id}/subscription</c>; only a change of the rule itself through the old route (<see cref="RuleBefore"/>)
/// carries its new cooldown and urgency to the subscriptions still at the old ones. The switchover's one-time re-run sets them all, as the subscriptions copy did.</item>
/// <item><b>It does not send:</b> the user's own subscription to that filter goes.</item>
/// <item><b>A subscription an admin set</b> is never touched: the matrix never knew it.</item>
/// </list>
/// Inside the caller's transaction, so the old route's write and its subscriptions are one. The other way, a user's own subscription to a
/// matrix filter written through the new routes writes their matrix row (<see cref="Matrix"/>), so the old route reads and keeps the same.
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
    /// <param name="rerun">True for the switchover's re-run: every subscription's level and break are set from the rule, as the subscriptions copy set them.</param>
    /// <param name="before">The rule as it was before an old route changed it: subscriptions still at its cooldown and urgency follow the new ones.</param>
    public static int Everyone(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now, string? onlyFilter = null, bool rerun = false,
        RuleBefore? before = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        int changed = 0;
        foreach ((string id, bool admin) in Users(connection, transaction))
        {
            changed += User(connection, transaction, id, admin, now, onlyFilter, rerun, before);
        }

        return changed;
    }

    /// <summary>Whether the user is an admin (their matrix's defaults); false for a user who is gone.</summary>
    public static bool IsAdmin(SqliteConnection connection, SqliteTransaction? transaction, string userId) =>
        Users(connection, transaction).Any(user => user.Id == userId && user.Admin);

    /// <summary>
    /// After a write of the user's matrix rows (or their role), only the rows whose value in effect changed between <paramref name="before"/> and
    /// now reach their subscriptions: an unrelated save never touches a subscription the user set through the new routes.
    /// </summary>
    public static int Changed(SqliteConnection connection, SqliteTransaction transaction, string userId, IReadOnlyList<RuleSetting> before, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(before);
        bool admin = IsAdmin(connection, transaction, userId);
        Dictionary<string, RuleSetting> was = before.ToDictionary(row => row.Trigger, StringComparer.Ordinal);
        HashSet<string> changed = [.. NotificationStore.Rules(connection, transaction, userId, admin).Where(row => !was.TryGetValue(row.Trigger, out RuleSetting? old) || old != row).Select(row => row.Trigger)];
        return changed.Count == 0 ? 0 : User(connection, transaction, userId, admin, now, onlyTriggers: changed);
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
    /// <param name="onlyTriggers">Live: only these rows of the matrix, the ones that changed; null: every row.</param>
    public static int User(SqliteConnection connection, SqliteTransaction transaction, string userId, bool isAdmin, DateTimeOffset now, string? onlyFilter = null,
        bool rerun = false, RuleBefore? before = null, IReadOnlySet<string>? onlyTriggers = null)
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
        long? copiedAt = rerun && ReadMeta(connection, transaction, SubscriptionMigration.DoneKey) is { } done
            && long.TryParse(done, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long ms) ? ms : null;
        foreach (RuleSetting row in NotificationStore.Rules(connection, transaction, userId, isAdmin))
        {
            if (onlyTriggers is not null && !onlyTriggers.Contains(row.Trigger))
            {
                continue;
            }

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

            // The re-run: a subscription its user wrote after the subscriptions copy, through the new routes, is theirs.
            if (rerun && had is not null && copiedAt is { } copied && UpdatedMs(connection, transaction, had.Id) > copied)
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
            NoticeLevel level = own ? LevelOf(filterRules, filterId, rule!.Urgency) : NoticeLevel.Normal;
            TimeSpan? pause = own ? rule!.Cooldown : null;
            if (had is null)
            {
                DateTimeOffset? paused = rule is not null ? MutedUntil(connection, transaction, userId, rule.Id, now) : null;
                SubscriptionStore.Insert(connection, transaction, new Subscription(GlobalIds.New(now, Random), userId, filterId, channels, level, pause, null,
                    SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, paused), now);
                changed++;
            }
            else
            {
                // Live, an existing subscription keeps what its user set; a rule's own change carries to those still at its old values.
                if (!rerun)
                {
                    bool follows = before is not null && own && before.RuleId == filterId;
                    level = follows && had.Level == NoticeLevels.ForRule(before!.Urgency) ? level : had.Level;
                    pause = follows && had.Break == before!.Cooldown ? pause : had.Break;
                }

                // A subscription that follows its level keeps following: its channels are its level's, which this route does not set.
                IReadOnlyList<string> hadChannels = had.Resolved(DeliverySettingsStore.Of(connection, transaction, userId));
                if (had.FollowsLevel)
                {
                    channels = [.. hadChannels];
                }

                // The level this route writes is the level it goes at: its nudge is the one that keeps it under the filter's urgency.
                int nudge = Urgencies.NudgeFor(level, FilterRuleReader.UrgencyOf(filterRules, filterId));
                if (hadChannels.SequenceEqual(channels, StringComparer.Ordinal) && had.Level == level && (had.Nudge is null || had.Nudge == nudge) && had.Break == pause)
                {
                    continue;
                }

                Execute(connection, transaction, "UPDATE subscriptions SET channels = CASE follows_level WHEN 1 THEN '[]' ELSE $channels END, level = $level, nudge = CASE WHEN nudge IS NULL THEN NULL ELSE $nudge END, nudge_kept = CASE WHEN nudge IS NULL THEN 0 ELSE 1 END, break_ms = $break, updated_ms = $now WHERE id = $id;",
                    ("$id", had.Id), ("$channels", JsonSerializer.Serialize(channels)), ("$level", NoticeLevels.Name(level)), ("$nudge", nudge),
                    ("$break", pause is { } span ? (long)span.TotalMilliseconds : DBNull.Value), ("$now", now.ToUnixTimeMilliseconds()));
                changed++;
            }
        }

        return changed;
    }

    /// <summary>
    /// The user's matrix row of a filter of the matrix (a system filter, or a rule's public filter) written from their own subscription to it,
    /// once switched: its channels, or off when they have none. A subscription an admin set is not the user's row. Inside the caller's
    /// transaction, after the new route's write.
    /// </summary>
    public static void Matrix(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!Switched(connection, transaction) || FilterStore.Find(connection, transaction, filterId) is not { } filter)
        {
            return;
        }

        string? trigger = SystemFilters.TriggerOf(filter.BuiltIn)
            ?? (filter.BuiltIn is null && AlertRuleStore.List(connection, transaction).Any(rule => rule.Id == filterId && rule.Builtin is null) ? NotificationTriggers.ForAlertRule(filterId) : null);
        if (trigger is null)
        {
            return;
        }

        Subscription? own = SubscriptionStore.All(connection, transaction).FirstOrDefault(subscription => subscription.UserId == userId && subscription.FilterId == filterId);
        if (own is { SetBy: not SubscriptionSetBy.Self })
        {
            return;
        }

        Execute(connection, transaction, """
            INSERT INTO notification_rules (user_id, trigger, push, email) VALUES ($user, $trigger, $push, $email)
            ON CONFLICT (user_id, trigger) DO UPDATE SET push = excluded.push, email = excluded.email;
            """,
            ("$user", userId), ("$trigger", trigger), ("$push", Sends(own, "push") ? 1 : 0), ("$email", Sends(own, "email") ? 1 : 0));

        // At the level it goes at: the filter's urgency with its nudge; a rule off for a while still sets it.
        bool Sends(Subscription? subscription, string channel) =>
            subscription is not null && Urgencies.Effective(subscription, FilterRuleReader.UrgencyOf(FilterRuleStore.All(connection, transaction), filterId))
                .Resolved(DeliverySettingsStore.Of(connection, transaction, userId)).Contains(channel, StringComparer.Ordinal);
    }

    /// <summary>
    /// The level a subscription to a rule's filter starts at, from the verdict the filter's rules give (owner: a critical rule's notices say
    /// so): its urgency rule's level, or the alert rule's when the filter has none yet.
    /// </summary>
    public static NoticeLevel LevelOf(IEnumerable<FilterRule> rules, string filterId, NoticeLevel fallback)
    {
        ArgumentNullException.ThrowIfNull(rules);
        // The stored level of a subscription from before urgency moved to the filter (one with a nudge goes by the filter's urgency instead).
        NoticeLevel urgency = rules.Where(rule => rule.FilterId == filterId).Select(rule => rule.Params).OfType<UrgencyParams>()
            .Select(p => (NoticeLevel?)(p.Critical ? NoticeLevel.Critical : NoticeLevel.Normal)).FirstOrDefault() ?? fallback;
        return NoticeLevels.ForRule(urgency);
    }

    private static long UpdatedMs(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT updated_ms FROM subscriptions WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is long ms ? ms : 0;
    }

    private static string? ReadMeta(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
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

    private static List<(string Id, bool Admin)> Users(SqliteConnection connection, SqliteTransaction? transaction)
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

/// <summary>An alert rule's cooldown and urgency before an old route changed it (the live sync: what the subscriptions may still be at).</summary>
public sealed record RuleBefore(string RuleId, TimeSpan? Cooldown, NoticeLevel Urgency);
