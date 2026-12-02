using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one run of <see cref="SubscriptionMigration"/> made.</summary>
/// <param name="Made">Subscriptions written.</param>
/// <param name="SystemFilters">System filters made (the ones not there yet).</param>
/// <param name="ArmedOnly">Subscriptions of rules that pushed only while armed: the admins' notice at the flip says this number.</param>
/// <param name="PendingRules">Rules whose row sends but which have no filter yet (made after the filters copy): left for the filters sync.</param>
public sealed record SubscriptionCopy(int Made, int SystemFilters, int ArmedOnly, IReadOnlyList<string> PendingRules);

/// <summary>
/// A project decision, the subscriptions copy: today's matrix becomes subscriptions, once, in one transaction with the <c>meta</c> key <see cref="DoneKey"/>, after
/// the facts backfill (it waits for that key, so a rule filter has its facts before anyone subscribes to it). It never stops the host: a failure
/// writes nothing, is logged, and is tried again at the next start.
/// <list type="bullet">
/// <item><b>The system filters</b> are made first: one built-in filter per row of the matrix (<see cref="Domain.Notifications.SystemFilters"/>).</item>
/// <item><b>Every row in effect</b> for each user (<see cref="NotificationStore.Rules"/>: their own row, or their role's default, or an alert
/// rule's row taken from the rows it was made from) that sends by push or e-mail becomes a subscription to that row's filter: a system filter, or
/// the public filter of the rule's id. The same channels; an alert rule's cooldown as the break, every other row the camera's break (null); an
/// urgent rule's level important, every other normal. A rule that does not push sent nothing by its row, so it has none.</item>
/// <item><b>A mute is a pause</b> of the muting user's subscriptions to the rule's filter, until the mute ends; the built-in camera events
/// rule's mute pauses their camera event rows (a user pauses their own, owner).</item>
/// <item><b>Armed is deferred</b> (owner: the only-while-armed rule is simply dropped): a subscription has no "only while armed". The rules
/// that pushed only while armed are audited, one entry each, and their subscriptions counted into <see cref="ArmedOnlyKey"/>: the admins'
/// one-time notice (<see cref="ArmedOnlyNotice"/>) goes out when the dispatcher switches to subscriptions.</item>
/// </list>
/// Until the switchover the old routes still write the matrix, the mutes and the rules; the dispatcher keeps today's path, so nothing reads these yet.
/// </summary>
public sealed class SubscriptionMigration(ControlDatabase database, NotificationStore notifications, IAuditLog audit, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "subscriptions_from_matrix";

    /// <summary>The <c>meta</c> key that holds how many subscriptions used to notify only while armed, for the admins' notice at the flip.</summary>
    public const string ArmedOnlyKey = "subscriptions_armed_only";

    /// <summary>
    /// The <c>meta</c> key the switchover's re-run of the copy must write before the dispatcher switches to subscriptions
    /// (<see cref="NotificationPaths"/>): this copy is stale by then. Not built by it; the flip's guard test asks for it.
    /// </summary>
    public const string ResyncKey = "subscriptions_from_matrix_2";

    /// <summary>The <c>meta</c> key that lists the rules left for the filters sync (a JSON array of ids), when there are any.</summary>
    public const string PendingKey = "subscriptions_pending_rules";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The admins' one-time notice (owner's words) when the subscriptions take over.</summary>
    public static string ArmedOnlyNotice(int count) => string.Create(CultureInfo.InvariantCulture, $"{count} subscriptions used to notify only while armed and now always do");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } copy)
            {
                ControlLog.SubscriptionsMade(logger, copy.Made, copy.SystemFilters, copy.ArmedOnly, copy.PendingRules.Count);
            }
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.SubscriptionsFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already, or the backfill has not (the next start tries again).</summary>
    /// <returns>What it made; null when it did nothing.</returns>
    public SubscriptionCopy? Run()
    {
        DateTimeOffset now = time.GetUtcNow();

        // The rows in effect are read first, as the dispatcher reads them today; nothing below writes the matrix.
        var users = new List<(string Id, bool Admin)>();
        using (SqliteConnection connection = database.Connect())
        {
            if (Has(connection, null, DoneKey) || !Has(connection, null, FilterFactsBackfill.DoneKey))
            {
                return null;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT id, role FROM users ORDER BY created_ms, id;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                users.Add((reader.GetString(0), string.Equals(reader.GetString(1), nameof(Domain.Access.Role.Admin), StringComparison.OrdinalIgnoreCase)));
            }
        }

        Dictionary<string, IReadOnlyList<RuleSetting>> matrix = users.ToDictionary(user => user.Id, user => notifications.Rules(user.Id, user.Admin), StringComparer.Ordinal);
        var armedRules = new List<(AlertRule Rule, int Count)>();
        SubscriptionCopy? copy = database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction, DoneKey))
            {
                return (SubscriptionCopy?)null;
            }

            var filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
            int systemFilters = 0;
            foreach (string trigger in SystemFilters.Triggers)
            {
                string id = SystemFilters.IdOf(trigger);
                if (!filters.ContainsKey(id))
                {
                    var filter = new Filter(id, SystemFilters.NameOf(trigger), null, FilterVisibility.Public, SystemFilters.BuiltInOf(trigger),
                        SystemFilters.ConditionsOf(trigger), 1, null, now, now);
                    FilterStore.Insert(connection, transaction, filter);
                    filters[id] = filter;
                    systemFilters++;
                }
            }

            Dictionary<string, AlertRule> rules = AlertRuleStore.List(connection, transaction).ToDictionary(rule => rule.Id, StringComparer.Ordinal);
            AlertRule? cameraEvents = rules.Values.FirstOrDefault(rule => rule.Builtin == BuiltinRules.CameraEvents);
            Dictionary<(string User, string Rule), DateTimeOffset> mutes = Mutes(connection, transaction, now);
            var armed = new Dictionary<string, int>(StringComparer.Ordinal);
            var pending = new SortedSet<string>(StringComparer.Ordinal);
            int made = 0;
            foreach ((string user, _) in users)
            {
                foreach (RuleSetting row in matrix[user].Where(row => row.Push || row.Email))
                {
                    string filterId;
                    AlertRule? rule;
                    if (NotificationTriggers.AlertRuleOf(row.Trigger) is { } ruleId)
                    {
                        if (!rules.TryGetValue(ruleId, out rule) || !rule.Push)
                        {
                            continue;
                        }

                        if (!filters.TryGetValue(ruleId, out Filter? ruleFilter) || ruleFilter.Visibility != FilterVisibility.Public || ruleFilter.BuiltIn is not null)
                        {
                            pending.Add(ruleId);
                            continue;
                        }

                        filterId = ruleId;
                    }
                    else
                    {
                        filterId = SystemFilters.IdOf(row.Trigger);
                        if (!filters.ContainsKey(filterId))
                        {
                            // Our detector's old rows have no system filter (they never fire): nothing to subscribe to.
                            continue;
                        }

                        // Today the built-in camera events rule stands for every camera event's row: its mute and its armed-only are theirs.
                        rule = SystemFilters.IsCameraEvent(row.Trigger) ? cameraEvents : null;
                    }

                    DateTimeOffset? paused = rule is not null && mutes.TryGetValue((user, rule.Id), out DateTimeOffset until) ? until : null;
                    bool own = rule is not null && rule.Builtin is null;
                    var subscription = new Subscription(
                        GlobalIds.New(now, Random),
                        user,
                        filterId,
                        [.. new[] { row.Push ? "push" : null, row.Email ? "email" : null }.OfType<string>()],
                        own ? NoticeLevels.ForRule(rule!.Urgency) : NoticeLevel.Normal,
                        own ? rule!.Cooldown : null,
                        null,
                        SubscriptionSetBy.Self,
                        null,
                        SubscriptionPolicy.MayLeave,
                        paused);
                    SubscriptionStore.Insert(connection, transaction, subscription, now);
                    made++;
                    if (rule is { ArmedOnly: true })
                    {
                        armed[rule.Id] = armed.GetValueOrDefault(rule.Id) + 1;
                    }
                }
            }

            int armedOnly = armed.Values.Sum();
            Meta(connection, transaction, ArmedOnlyKey, armedOnly.ToString(CultureInfo.InvariantCulture));
            if (pending.Count > 0)
            {
                Meta(connection, transaction, PendingKey, JsonSerializer.Serialize(pending));
            }

            Meta(connection, transaction, DoneKey, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            armedRules.AddRange(armed.Select(pair => (rules[pair.Key], pair.Value)).OrderBy(pair => pair.Item1.Position));
            return new SubscriptionCopy(made, systemFilters, armedOnly, [.. pending]);
        });

        // Once the subscriptions are stored, once: the run that wrote the key is the only one that gets here with rules to tell. A failure
        // here is the audit's alone: it is logged as such, never as "nothing was changed".
        try
        {
            AuditArmedOnly(armedRules);
        }
#pragma warning disable CA1031 // The subscriptions are made; an audit that fails must not undo or hide that.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.SubscriptionsAuditFailed(logger, error.GetType().Name);
        }

        return copy;
    }

    private void AuditArmedOnly(IEnumerable<(AlertRule Rule, int Count)> armedRules)
    {
        foreach ((AlertRule rule, int count) in armedRules)
        {
            audit.Write(new AuditEntry(
                AuditActions.AlertRuleChanged,
                "done",
                "system",
                null,
                null,
                null,
                rule.Id,
                string.Create(CultureInfo.InvariantCulture,
                    $"The alert rule {rule.Name} pushed only while armed. Armed is deferred: its {count} subscriptions will notify whenever it matches once notices go through subscriptions."),
                null));
        }
    }

    private static Dictionary<(string User, string Rule), DateTimeOffset> Mutes(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        var mutes = new Dictionary<(string, string), DateTimeOffset>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT user_id, rule_id, until_ms FROM rule_mutes WHERE until_ms > $now;";
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            mutes[(reader.GetString(0), reader.GetString(1))] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2));
        }

        return mutes;
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }

    private static void Meta(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }
}
