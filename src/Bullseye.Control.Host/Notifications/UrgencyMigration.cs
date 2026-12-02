using System.Globalization;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>What one run of <see cref="UrgencyMigration"/> did.</summary>
/// <param name="Rules">Priority rules rewritten as urgency rules.</param>
/// <param name="Dropped">Priority rules dropped because their filter had an urgency rule already.</param>
/// <param name="Subscriptions">Subscriptions given a nudge.</param>
/// <param name="Nudged">Of those, the ones whose nudge is not 0 (their level differed from their filter's urgency).</param>
public sealed record UrgencyMove(int Rules, int Dropped, int Subscriptions, int Nudged);

/// <summary>
/// One urgency scale: the filter carries the urgency, and each subscription only a nudge of it, with no one's delivery changed
/// on the day it runs. Once, in one transaction with the <c>meta</c> key <see cref="DoneKey"/>:
/// <list type="bullet">
/// <item>every <c>priority</c> rule becomes an <c>urgency</c> rule of the same id, switch and maker (urgent is critical, normal is normal); a
/// filter that has an urgency rule already keeps that one, and its priority rule goes;</item>
/// <item>every subscription without a nudge (all made before) gets the nudge that keeps its level under its filter's urgency:
/// a subscription of an urgent (now critical) filter that went at important gets -1; a critical subscription of a system filter (no urgency
/// rule) gets +2. Never clamped: the level each one goes at, and so its channels, stay what they were.</item>
/// </list>
/// It runs once the old rules' own migrations have written the filters' urgency and made the subscriptions: the rules copy
/// (<see cref="Alerts.FilterRuleMigration.DoneKey"/>), the switchover's re-run (<see cref="SubscriptionMigration.ResyncKey"/>) and, where it applies,
/// the Camera alarms conversion; each key is read, never the order of start. Until then a subscription without a nudge goes at its own level,
/// as before, and the nudges it gives are marked kept: each goes as its level went (a quieter one under a critical filter does not gain the
/// guarantee). A failure writes nothing, is logged, and is tried again at the next start.
/// </summary>
/// <param name="afterCameraAlarms">True where the Camera alarms conversion applies (it is not held): the migration waits for its key.</param>
public sealed class UrgencyMigration(ControlDatabase database, ILogger logger, IAuditLog? audit = null, bool afterCameraAlarms = true) : IHostedService
{
    /// <summary>The <c>meta</c> key the migration writes when it has run.</summary>
    public const string DoneKey = "urgency_on_filter";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } move)
            {
                ControlLog.UrgencyMoved(logger, move.Rules, move.Dropped, move.Subscriptions, move.Nudged);
                // Audited once, by the system: what it changed, and that no one's delivery did.
                audit?.Write(new AuditEntry(AuditActions.SubscriptionChanged, "done", "system", null, null, null, null,
                    string.Create(CultureInfo.InvariantCulture,
                        $"One urgency on the filter: {move.Rules} priority rules became urgency rules, {move.Subscriptions} subscriptions were given a nudge ({move.Nudged} louder or quieter than their filter); every notice goes as before."),
                    null));
            }
        }
#pragma warning disable CA1031 // A failed migration writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.UrgencyFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the migration unless it ran already.</summary>
    /// <param name="fail">For tests: called inside the transaction after the rules are rewritten, to show a failure leaves nothing.</param>
    /// <returns>What it did; null when it had run already.</returns>
    public UrgencyMove? Run(Action? fail = null)
    {
        return database.Write((connection, transaction) =>
        {
            if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, Alerts.FilterRuleMigration.DoneKey)
                || !Has(connection, transaction, SubscriptionMigration.ResyncKey)
                || (afterCameraAlarms && !Has(connection, transaction, Alerts.CameraAlarmsMigration.DoneKey)))
            {
                return (UrgencyMove?)null;
            }

            int rewritten = 0;
            int dropped = 0;
            IReadOnlyList<FilterRule> before = FilterRuleStore.All(connection, transaction);
            HashSet<string> withUrgency = [.. before.Where(rule => rule.Kind == FilterRuleKinds.Urgency).Select(rule => rule.FilterId)];
            foreach (FilterRule rule in before.Where(rule => rule.Kind == FilterRuleKinds.LegacyPriority))
            {
                if (withUrgency.Contains(rule.FilterId))
                {
                    Execute(connection, transaction, "DELETE FROM filter_rules WHERE id = $id;", ("$id", rule.Id));
                    dropped++;
                }
                else if (rule.Params is UrgencyParams urgency)
                {
                    // A text this release cannot read stays as it is (it does nothing either way).
                    Execute(connection, transaction, "UPDATE filter_rules SET kind = $kind, params = $params WHERE id = $id;",
                        ("$id", rule.Id), ("$kind", FilterRuleKinds.Urgency), ("$params", FilterRuleParams.ToJson(urgency)));
                    withUrgency.Add(rule.FilterId);
                    rewritten++;
                }
            }

            fail?.Invoke();

            IReadOnlyList<FilterRule> rules = FilterRuleStore.All(connection, transaction);
            int given = 0;
            int nudged = 0;
            foreach (Subscription subscription in SubscriptionStore.All(connection, transaction).Where(subscription => subscription.Nudge is null))
            {
                int nudge = Urgencies.NudgeFor(subscription.Level, FilterRuleReader.UrgencyOf(rules, subscription.FilterId));
                Execute(connection, transaction, "UPDATE subscriptions SET nudge = $nudge, nudge_kept = 1 WHERE id = $id;"
, ("$id", subscription.Id), ("$nudge", nudge));
                given++;
                nudged += nudge == 0 ? 0 : 1;
            }

            Execute(connection, transaction, "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;", ("$key", DoneKey));
            return new UrgencyMove(rewritten, dropped, given, nudged);
        });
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

    /// <summary>True once the migration has run: a subscription written after it with a level and no nudge is given one at once.</summary>
    public static bool Done(SqliteConnection connection, SqliteTransaction? transaction) => Has(connection, transaction, DoneKey);

    private static bool Has(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
