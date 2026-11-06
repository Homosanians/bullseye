using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>What one run of <see cref="FilterRuleMigration"/> made.</summary>
/// <param name="Made">Rules written.</param>
/// <param name="Muted">Alert rules whose filter's rules are off until an admin's mute ends.</param>
/// <param name="PendingRules">Alert rules with no filter yet (made after F1's copy), added to F3's pending list for F5's sync.</param>
public sealed record FilterRuleCopy(int Made, int Muted, IReadOnlyList<string> PendingRules);

/// <summary>
/// F4 (R5): today's alert rules become rules on their filters, once, in one transaction with the <c>meta</c> key
/// <see cref="DoneKey"/>, after F3's subscriptions (it waits for <see cref="SubscriptionMigration.DoneKey"/>, which waits for F2's backfill). It
/// never stops the host: a failure writes nothing, is logged, and is tried again at the next start.
/// <list type="bullet">
/// <item><b>Priority:</b> each rule's filter gets a <see cref="FilterRuleKinds.Priority"/> rule of the rule's <c>alertPriority</c>.</item>
/// <item><b>Keep footage</b>: wherever the rule's matches make "alert" footage today. Every rule but the built-in camera events
/// rule makes its match's review item an alert, push or not (<c>AnalysisResultsIngest.Record</c>); the built-in rule's matches are camera events,
/// which have no review item, so their footage was never alert footage, and its filter gets the priority only.</item>
/// <item><b>On or off:</b> a rule switched off matched nothing, so its filter's rules are off.</item>
/// <item><b>An admin's live mute</b> turns the filter's rules off until the latest such mute ends (owner: "an admin turns rules off"); a
/// viewer's or an editor's mute stays only their own subscription's pause (F3), never everyone's rules.</item>
/// <item><b>A rule with no filter yet</b> (made after F1's copy) joins <see cref="SubscriptionMigration.PendingKey"/>, the list F5 syncs.</item>
/// </list>
/// Until F5 the old routes still write the rules and the mutes; the reader stays on today's path (<see cref="RulePaths"/>), so nothing reads
/// these yet.
/// </summary>
public sealed class FilterRuleMigration(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "filter_rules_from_alert_rules";

    /// <summary>
    /// The <c>meta</c> key F5's re-run must write before the reader switches to the filters' rules (<see cref="RulePaths"/>): this copy is stale
    /// by then. Not built in F4; the flip's guard test asks for it.
    /// </summary>
    public const string ResyncKey = "filter_rules_from_alert_rules_2";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } copy)
            {
                ControlLog.FilterRulesMade(logger, copy.Made, copy.Muted, copy.PendingRules.Count);
            }
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.FilterRulesFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The id of the migrated rule of this kind on the alert rule's filter: every box names it alike.</summary>
    public static string IdOf(string ruleId, string kind) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"filter_rule:{ruleId}:{kind}")))[..32];

    /// <summary>Runs the migration unless it ran already, or F3's copy has not (the next start tries again).</summary>
    /// <returns>What it made; null when it did nothing.</returns>
    public FilterRuleCopy? Run()
    {
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, SubscriptionMigration.DoneKey))
            {
                return (FilterRuleCopy?)null;
            }

            Dictionary<string, Filter> filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
            Dictionary<string, DateTimeOffset> muted = AdminMutes(connection, transaction, now);
            var pending = new SortedSet<string>(StringComparer.Ordinal);
            int made = 0;
            int mutedRules = 0;
            foreach (AlertRule rule in AlertRuleStore.List(connection, transaction))
            {
                if (!filters.TryGetValue(rule.Id, out Filter? filter) || filter.Visibility != FilterVisibility.Public || filter.BuiltIn is not null)
                {
                    pending.Add(rule.Id);
                    continue;
                }

                DateTimeOffset? offUntil = muted.TryGetValue(rule.Id, out DateTimeOffset until) ? until : null;
                mutedRules += offUntil is null ? 0 : 1;
                var rules = new List<(string Kind, FilterRuleParams Params)> { (FilterRuleKinds.Priority, new PriorityParams(rule.Priority)) };
                if (rule.Builtin is null)
                {
                    rules.Add((FilterRuleKinds.KeepFootage, new KeepFootageParams()));
                }

                foreach ((string kind, FilterRuleParams @params) in rules)
                {
                    FilterRuleStore.Insert(connection, transaction, new FilterRule(IdOf(rule.Id, kind), rule.Id, kind, @params, rule.Enabled, offUntil, null, now, now));
                    made++;
                }
            }

            string[] mine = [.. pending];
            if (pending.Count > 0)
            {
                // F3 may have listed rules already: the list is one, kept sorted, each id once.
                if (Read(connection, transaction, SubscriptionMigration.PendingKey) is { } before)
                {
                    foreach (string id in JsonSerializer.Deserialize<string[]>(before) ?? [])
                    {
                        pending.Add(id);
                    }
                }

                Meta(connection, transaction, SubscriptionMigration.PendingKey, JsonSerializer.Serialize(pending));
            }

            Meta(connection, transaction, DoneKey, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            return new FilterRuleCopy(made, mutedRules, mine);
        });
    }

    /// <summary>The latest end of the live mutes admins made, per alert rule.</summary>
    private static Dictionary<string, DateTimeOffset> AdminMutes(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        var mutes = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT m.rule_id, MAX(m.until_ms) FROM rule_mutes m JOIN users u ON u.id = m.user_id
            WHERE m.until_ms > $now AND lower(u.role) = 'admin' GROUP BY m.rule_id;
            """;
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            mutes[reader.GetString(0)] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1));
        }

        return mutes;
    }

    private static bool Has(SqliteConnection connection, SqliteTransaction transaction, string key) => Read(connection, transaction, key) is not null;

    private static string? Read(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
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
