using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>What the switchover's re-run made of the old tables' changes since the subscriptions and rules copies.</summary>
/// <param name="Rules">Alert rules synced to their filters and rules (made or changed since, the pending ones included).</param>
/// <param name="Gone">Rule filters removed because their alert rule is gone.</param>
/// <param name="MuteOffs">Rules on filters whose <c>off_until</c> came from a mute, cleared (a mute is notifications only).</param>
/// <param name="Subscriptions">Subscriptions made, changed or removed to match the matrix in effect.</param>
/// <param name="Views">Pending views with a rule or urgency list made their owners' filters, the lists dropped with a note (owner's decision).</param>
public sealed record SwitchoverCopy(int Rules, int Gone, int MuteOffs, int Subscriptions, int Views = 0);

/// <summary>
/// Where the box is in the switch. The configured path (<see cref="NotificationPaths.Live"/>, <see cref="RulePaths.Live"/>)
/// is taken only once its re-run key is written (<see cref="SubscriptionMigration.ResyncKey"/>, <see cref="FilterRuleMigration.ResyncKey"/>):
/// until then the box stays on today's paths, so a re-run that failed leaves it where it was. A test's choice of path is taken as it is. Once
/// switched, always switched (the key is never removed).
/// </summary>
public sealed class FilterPaths
{
    private readonly ControlDatabase _database;
    private readonly NotificationPath _notifications;
    private readonly bool _notificationsPinned;
    private readonly RulePath _rules;
    private readonly bool _rulesPinned;
    private DateTimeOffset? _switched;

    public FilterPaths(ControlDatabase database, NotificationPath notifications, bool notificationsPinned, RulePath rules, bool rulesPinned)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _notifications = notifications;
        _notificationsPinned = notificationsPinned;
        _rules = rules;
        _rulesPinned = rulesPinned;
        Alarms = new CameraAlarmsState(database);
    }

    /// <summary>Where the box is in the camera alarms conversion.</summary>
    public CameraAlarmsState Alarms { get; }

    /// <summary>The meta key that says the admins' armed-only notice was sent: it goes once.</summary>
    public const string ArmedOnlyToldKey = "subscriptions_armed_only_told";

    /// <summary>The path notices go by now.</summary>
    public NotificationPath Notifications =>
        _notificationsPinned || _notifications == NotificationPath.Matrix ? _notifications : SwitchedAt is null ? NotificationPath.Matrix : _notifications;

    /// <summary>The path events' urgency and footage keeping come from now.</summary>
    public RulePath Rules =>
        _rulesPinned || _rules == RulePath.AlertRules ? _rules : SwitchedAt is null ? RulePath.AlertRules : _rules;

    /// <summary>
    /// When the re-run ran (both keys written); null before. An event that started before it has no kept verdict, and is read as today's path
    /// left it (its matches' urgency, its review item's alert); a test's pinned path with no re-run counts every event as after.
    /// </summary>
    public DateTimeOffset? SwitchedAt
    {
        get
        {
            if (_switched is { } known)
            {
                return known;
            }

            using SqliteConnection connection = _database.Connect();
            string? rules = Read(connection, null, FilterRuleMigration.ResyncKey);
            string? notices = Read(connection, null, SubscriptionMigration.ResyncKey);
            if (rules is null || notices is null)
            {
                return _rulesPinned && _rules == RulePath.FilterRules ? DateTimeOffset.MinValue : null;
            }

            _switched = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(rules, CultureInfo.InvariantCulture));
            return _switched;
        }
    }

    /// <summary>The meta key listing the admins told the armed-only notice (a JSON array of user ids), until it is done.</summary>
    public const string ArmedOnlyAdminsKey = "subscriptions_armed_only_told_admins";

    /// <summary>
    /// The number for the admins' one-time notice (<see cref="SubscriptionMigration.ArmedOnlyNotice"/>) while it is not done; null when it is,
    /// or when there is none to tell (N = 0 is marked done and never sent).
    /// </summary>
    public int? ArmedOnlyPending() => _database.Write((connection, transaction) =>
    {
        if (Read(connection, transaction, ArmedOnlyToldKey) is not null)
        {
            return (int?)null;
        }

        int count = Read(connection, transaction, SubscriptionMigration.ArmedOnlyKey) is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        if (count == 0)
        {
            Switchover.Meta(connection, transaction, ArmedOnlyToldKey, "0");
            return null;
        }

        return count;
    });

    /// <summary>Takes the notice for one admin, once: true when this admin had not been told yet; marked before the send.</summary>
    public bool TakeArmedOnlyFor(string adminId) => _database.Write((connection, transaction) =>
    {
        var told = new SortedSet<string>(Read(connection, transaction, ArmedOnlyAdminsKey) is { } text ? System.Text.Json.JsonSerializer.Deserialize<string[]>(text) ?? [] : [],
            StringComparer.Ordinal);
        if (!told.Add(adminId))
        {
            return false;
        }

        Switchover.Meta(connection, transaction, ArmedOnlyAdminsKey, System.Text.Json.JsonSerializer.Serialize(told));
        return true;
    });

    /// <summary>Every admin of the moment was told: the notice is done.</summary>
    public void ArmedOnlyDone(int count) => _database.Write((connection, transaction) =>
    {
        Switchover.Meta(connection, transaction, ArmedOnlyToldKey, count.ToString(CultureInfo.InvariantCulture));
        return 0;
    });

    internal static string? Read(SqliteConnection connection, SqliteTransaction? transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }
}

/// <summary>
/// The switchover: a re-run of the subscriptions and rules copies, once, in one transaction, before the switch is read; it writes both re-run keys
/// (<see cref="SubscriptionMigration.ResyncKey"/>, <see cref="FilterRuleMigration.ResyncKey"/>) and so lets <see cref="FilterPaths"/> take the
/// new paths. It waits for the rules copy (which waits for the subscriptions copy, which waits for the facts backfill). It never stops the host: a failure writes nothing, is
/// logged, and is tried again at the next start, and the box stays on today's paths meanwhile.
/// <list type="bullet">
/// <item><b>Rules</b> (<c>filter_rules_from_alert_rules_2</c>): every alert rule is synced to its filter and its rules as the old routes do
/// (<see cref="FilterSync.Rule"/>): the rules made or changed since, and those the two copies left pending
/// (<see cref="SubscriptionMigration.PendingKey"/>, cleared). A rule filter whose alert rule is gone goes. Every <c>off_until</c> that came from
/// a mute is cleared (a mute is notifications only).</item>
/// <item><b>Subscriptions</b> (<c>subscriptions_from_matrix_2</c>): every user's matrix in effect, the users added since included, through
/// <see cref="SubscriptionSync"/>; then every live mute pauses only the muter's own subscription (<see cref="FilterSync.Muted"/>).</item>
/// </list>
/// </summary>
public sealed class Switchover(ControlDatabase database, TimeProvider time, ILogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is { } copy)
            {
                ControlLog.SwitchoverMade(logger, copy.Rules, copy.Gone, copy.MuteOffs, copy.Subscriptions);
                ControlLog.SwitchoverViewsMapped(logger, copy.Views);
            }
        }
#pragma warning disable CA1031 // A failed re-run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.SwitchoverFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the re-run unless it ran already, or the rules copy has not (the next start tries again).</summary>
    /// <returns>What it made; null when it did nothing.</returns>
    public SwitchoverCopy? Run()
    {
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            if (FilterPaths.Read(connection, transaction, SubscriptionMigration.ResyncKey) is not null
                || FilterPaths.Read(connection, transaction, FilterRuleMigration.DoneKey) is null
                || FilterPaths.Read(connection, transaction, SubscriptionMigration.DoneKey) is null)
            {
                return (SwitchoverCopy?)null;
            }

            // The rules: each alert rule's filter and its rules as the old routes keep them.
            IReadOnlyList<AlertRule> alertRules = AlertRuleStore.List(connection, transaction);
            var ruleIds = new HashSet<string>(alertRules.Select(rule => rule.Id), StringComparer.Ordinal);
            foreach (AlertRule rule in alertRules)
            {
                FilterSync.Rule(connection, transaction, rule, null, now);
            }

            int gone = 0;
            IReadOnlyList<FilterRule> filterRules = FilterRuleStore.All(connection, transaction);
            foreach (Filter filter in FilterStore.All(connection, transaction).Where(filter => filter is { Visibility: FilterVisibility.Public, BuiltIn: null, Module: null }))
            {
                bool fromRule = filterRules.Any(rule => rule.FilterId == filter.Id && rule.Id == FilterRuleMigration.IdOf(filter.Id, rule.Kind));
                if (fromRule && !ruleIds.Contains(filter.Id))
                {
                    FilterStore.Delete(connection, transaction, filter.Id);
                    gone++;
                }
            }

            int muteOffs = ClearMuteOffs(connection, transaction);

            // The subscriptions: every user's matrix in effect, then the live mutes as pauses of the muter's own subscription only.
            int subscriptions = SubscriptionSync.Everyone(connection, transaction, now, rerun: true);
            AlertRule? cameraEvents = alertRules.FirstOrDefault(rule => rule.Builtin == BuiltinRules.CameraEvents);
            foreach ((string user, string rule, DateTimeOffset until) in Mutes(connection, transaction, now))
            {
                FilterSync.Muted(connection, transaction, user, rule, rule == cameraEvents?.Id, until, null, now);
            }

            int views = FilterSync.PendingViews(connection, transaction, now);
            Delete(connection, transaction, SubscriptionMigration.PendingKey);
            string at = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            Meta(connection, transaction, FilterRuleMigration.ResyncKey, at);
            Meta(connection, transaction, SubscriptionMigration.ResyncKey, at);
            return new SwitchoverCopy(alertRules.Count, gone, muteOffs, subscriptions, views);
        });
    }

    /// <summary>
    /// The <c>off_until</c> the rules copy's first build set from admins' mutes: before the switch a rule on a rule's filter could not be
    /// written through the new routes (409 <c>filter-in-use</c>), so every <c>off_until</c> on a migrated rule (its id made from the alert
    /// rule's) came from a mute, extended or ended since or not. All are cleared: a mute never turns rules off.
    /// </summary>
    private static int ClearMuteOffs(SqliteConnection connection, SqliteTransaction transaction)
    {
        int cleared = 0;
        foreach (FilterRule rule in FilterRuleStore.All(connection, transaction).Where(rule => rule.OffUntil is not null && rule.Id == FilterRuleMigration.IdOf(rule.FilterId, rule.Kind)))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE filter_rules SET off_until_ms = NULL WHERE id = $id;";
            command.Parameters.AddWithValue("$id", rule.Id);
            cleared += command.ExecuteNonQuery();
        }

        return cleared;
    }

    private static List<(string User, string Rule, DateTimeOffset Until)> Mutes(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        var mutes = new List<(string, string, DateTimeOffset)>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT user_id, rule_id, until_ms FROM rule_mutes WHERE until_ms > $now ORDER BY user_id, rule_id;";
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            mutes.Add((reader.GetString(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        }

        return mutes;
    }

    internal static void Meta(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private static void Delete(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }
}
