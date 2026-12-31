using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A control database as the box has it at the switchover's update: users, alert rules, the matrix and mutes, the filters copy and the facts
/// backfill; the subscriptions and rules copies on demand, then the switchover's re-run.
/// </summary>
internal sealed class SwitchoverBox : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();

    public SwitchoverBox()
    {
        Database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        Fill();
    }

    public ManualTimeProvider Time { get; } = new(Now);

    public ControlDatabase Database { get; }

    public static IReadOnlyList<Rule> Rules =>
    [
        new("r-door", "Front door", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z-porch")) },
            RuleTrigger.Enters, null, null, NoticeLevel.Critical, true, TimeSpan.FromMinutes(5), false, false, "z-porch", ["server_analytics.person"], 0),
        new("r-quiet", "Quiet one", true, null, RuleConditions.Any with { Labels = Pick.Only("car") },
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, false, null, false, false, null, [], 1),
        new("r-events", "Camera events", true, BuiltinRules.CameraEvents, RuleConditions.Any,
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, true, null, false, false, null, [], 2),
    ];

    public void Dispose()
    {
        Database.Dispose();
        _directory.Dispose();
    }

    public NotificationStore Notifications() => new(Database, Time);

    /// <summary>The subscriptions and rules copies, as they ran at their own updates.</summary>
    public void CopyAsF3AndF4()
    {
        Assert.NotNull(new SubscriptionMigration(Database, Notifications(), new NoAudit(), Time, NullLogger.Instance).Run());
        Assert.NotNull(new FilterRuleMigration(Database, Time, NullLogger.Instance).Run());
    }

    public Switchover Switchover() => new(Database, Time, NullLogger.Instance);

    public FilterPaths Paths(NotificationPath notifications = NotificationPaths.Live, RulePath rules = RulePaths.Live, bool pinned = false) =>
        new(Database, notifications, pinned, rules, pinned);

    public string? Meta(string key) => Scalar($"SELECT value FROM meta WHERE key = '{key}';") as string;

    public long Stamp() => (long)Scalar("SELECT stamp FROM filter_stamp;")!;

    public object? Scalar(string sql)
    {
        using SqliteConnection connection = Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Execute(string sql) => Database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    public void Insert(Rule rule) => Database.Write((connection, transaction) =>
    {
        new AlertRuleStore(Database, Time).Insert(connection, transaction, rule);
        return 0;
    });

    /// <summary>Every subscription, by what a user would see of it (no ids).</summary>
    public string[] Subscriptions() =>
    [
        .. new SubscriptionStore(Database, Time).All()
            .Select(s => string.Create(CultureInfo.InvariantCulture,
                $"{s.UserId} {s.FilterId} [{string.Join(",", s.Channels)}] {s.Level} {s.Break} {s.SetBy} paused {s.PausedUntil:O}"))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>Every rule on a filter, by what it does (no times).</summary>
    public string[] FilterRules() =>
    [
        .. new FilterRuleStore(Database, Time).All()
            .Select(r => $"{r.Id} {r.FilterId} {r.Kind} {(r.Params is null ? "?" : FilterRuleParams.ToJson(r.Params))} on {r.On} off-until {r.OffUntil:O}")
            .Order(StringComparer.Ordinal),
    ];

    private void Fill()
    {
        Database.Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES
                    ('ada', 'ada', 'ada', 'x', 'admin', 0), ('usera', 'usera', 'usera', 'x', 'viewer', 1), ('userb', 'userb', 'userb', 'x', 'viewer', 2);
                """);
            var rules = new AlertRuleStore(Database, Time);
            foreach (Rule rule in Rules)
            {
                rules.Insert(connection, transaction, rule);
            }

            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{DayOneMigration.DoneKey}', '1');
                INSERT INTO notification_rules (user_id, trigger, push, email) VALUES
                    ('usera', 'camera_offline', 0, 0), ('usera', 'onvif_profile_t.motion', 1, 0), ('usera', 'alert_rule.r-door', 1, 0),
                    ('userb', 'alert_rule.r-quiet', 1, 1);
                INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ('usera', 'r-door', {Now.AddHours(1).ToUnixTimeMilliseconds()});
                """);
            FilterMigration.Copy(connection, transaction, Now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, Now);
            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{FilterMigration.DoneKey}', '1'), ('{FilterFactsBackfill.DoneKey}', '1');
                """);
            return 0;
        });
    }

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class NoAudit : IAuditLog
    {
        public void Write(AuditEntry entry)
        {
        }
    }
}

/// <summary>
/// The switchover: the re-run of the subscriptions and rules copies before the switch. Whatever the old routes changed since those copies (users added,
/// matrix rows, mutes, rules made or changed, the pending rules) ends where a copy made now would end; a mute is notifications only (owner,
/// 2026-11-06), and before the switch a rule on a rule's filter could not be written through the new routes (409), so every <c>off_until</c>
/// on a migrated rule came from a mute and is cleared, whether or not the mute is still there.
/// </summary>
public sealed class SwitchoverTests
{
    private static readonly Rule Late = new("r-late", "Late one", true, null, RuleConditions.Any with { Labels = Pick.Only("person") },
        RuleTrigger.Enters, null, null, NoticeLevel.Critical, true, TimeSpan.FromMinutes(2), false, false, null, [], 3);

    [Fact]
    public void The_rerun_ends_where_a_copy_made_now_ends()
    {
        // Box A: the copies at their updates, then the old routes' changes, then the re-run.
        using var copiedEarly = new SwitchoverBox();
        copiedEarly.CopyAsF3AndF4();
        long mute = SwitchoverBox.Now.AddHours(2).ToUnixTimeMilliseconds();
        long adminOff = SwitchoverBox.Now.AddHours(3).ToUnixTimeMilliseconds();

        // The rules copy's first build turned the door's rules off for an admin's mute, and the quiet one's priority for a mute since extended (its end no
        // longer in rule_mutes).
        copiedEarly.Execute($"UPDATE filter_rules SET off_until_ms = {mute} WHERE filter_id = 'r-door';");
        copiedEarly.Execute($"UPDATE filter_rules SET off_until_ms = {adminOff} WHERE filter_id = 'r-quiet' AND kind = 'urgency';");
        Change(copiedEarly, mute);
        SwitchoverCopy? copy = copiedEarly.Switchover().Run();

        // Box B: the same changes first, then the copies and the re-run.
        using var copiedNow = new SwitchoverBox();
        Change(copiedNow, mute);
        copiedNow.CopyAsF3AndF4();
        copiedNow.Execute($"UPDATE filter_rules SET off_until_ms = {adminOff} WHERE filter_id = 'r-quiet' AND kind = 'urgency';");
        copiedNow.Switchover().Run();

        Assert.NotNull(copy);
        Assert.Equal(3, copy.MuteOffs);
        Assert.Equal(copiedNow.Subscriptions(), copiedEarly.Subscriptions());
        Assert.Equal(copiedNow.FilterRules(), copiedEarly.FilterRules());

        // What that is, spelled out: Userd (new) has her role's defaults; Usera's camera offline is back and her motion gone; the door is normal
        // with its new break; the late rule has its filter, its rules and Usera's push; Ada's mute is a pause of her own subscription only.
        string[] subscriptions = copiedEarly.Subscriptions();
        Assert.Contains(subscriptions, line => line.StartsWith("userd ", StringComparison.Ordinal));
        Assert.Contains(subscriptions, line => line.StartsWith($"usera {SystemFilters.IdOf(NotificationTriggers.CameraOffline)} [push]", StringComparison.Ordinal));
        Assert.DoesNotContain(subscriptions, line => line.StartsWith($"usera {SystemFilters.IdOf("onvif_profile_t.motion")} ", StringComparison.Ordinal));
        Assert.Contains(subscriptions, line => line.StartsWith("usera r-door [push] Normal 00:10:00 self", StringComparison.Ordinal));
        Assert.Contains(subscriptions, line => line.StartsWith("usera r-late [push] Important 00:02:00 self", StringComparison.Ordinal));
        Assert.Contains(subscriptions, line => line.StartsWith("ada r-door", StringComparison.Ordinal) && line.EndsWith(DateTimeOffset.FromUnixTimeMilliseconds(mute).ToString("O", CultureInfo.InvariantCulture), StringComparison.Ordinal));
        string[] rules = copiedEarly.FilterRules();
        Assert.Contains(rules, line => line.Contains(" r-late urgency ", StringComparison.Ordinal));
        Assert.All(rules.Where(line => line.Contains(" r-door ", StringComparison.Ordinal)), line => Assert.EndsWith("off-until ", line, StringComparison.Ordinal));
        Assert.All(rules, line => Assert.EndsWith("off-until ", line, StringComparison.Ordinal));

        // The pending list is gone: every rule has its filter.
        Assert.Null(copiedEarly.Meta(SubscriptionMigration.PendingKey));
    }

    [Fact]
    public void The_rerun_keeps_a_subscription_its_user_wrote_through_the_new_routes_after_the_copy()
    {
        // A self-set subscription changed after the subscriptions copy (filters/{id}/subscription) is the user's; the re-run leaves it.
        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        box.Time.Advance(TimeSpan.FromMinutes(5));
        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        Subscription annas = subscriptions.Of("usera", "r-door")!;
        subscriptions.Put(annas with { Channels = ["email"], Level = NoticeLevel.Critical, Break = TimeSpan.FromMinutes(1) });

        box.Switchover().Run();

        Subscription kept = subscriptions.Of("usera", "r-door")!;
        Assert.Equal(["email"], kept.Channels);
        Assert.Equal((NoticeLevel.Critical, (TimeSpan?)TimeSpan.FromMinutes(1)), (kept.Level, kept.Break));
    }

    [Fact]
    public void A_pending_view_drops_its_rule_and_priority_lists_with_a_note_and_keeps_its_other_conditions()
    {
        // The owner's decision: the filters replace the views' rule lists; each rule is its own filter, and urgent has its own lane.
        using var box = new SwitchoverBox();
        var withRule = new FeedFilter(RuleConditions.Any with { Cameras = Pick.Only("gate") }, Pick.Only("r-door"), null);
        var urgentOnly = FeedFilter.Any with { Urgency = NoticeLevel.Critical };
        box.Execute($"""
            INSERT INTO feed_views (id, user_id, name, filter, position, updated_ms) VALUES
                ('v-door', 'usera', 'Door at the gate', '{withRule.ToJson()}', 0, 0), ('v-urgent', 'usera', 'Urgent', '{urgentOnly.ToJson()}', 1, 0);
            INSERT INTO meta (key, value) VALUES ('{FilterMigration.PendingKey}', '["v-door","v-urgent"]')
                ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """);
        box.CopyAsF3AndF4();

        SwitchoverCopy copy = box.Switchover().Run()!;

        var filters = new FilterStore(box.Database, box.Time);
        Filter door = filters.Find("v-door")!;
        Filter urgent = filters.Find("v-urgent")!;
        Assert.Equal(2, copy.Views);
        Assert.Equal(("usera", FilterVisibility.Private, "Door at the gate"), (door.OwnerUserId, door.Visibility, door.Name));
        Assert.Equal(FilterMigrationMap.FromView(withRule with { Rules = Pick.Any<string>() }).ToJson(), door.Conditions!.ToJson());
        Assert.Equal("Rule limit removed: open the Front door filter instead.", door.Note);
        Assert.Equal(FilterMigrationMap.FromView(FeedFilter.Any).ToJson(), urgent.Conditions!.ToJson());
        Assert.Equal("Critical limit removed: critical events have their own lane.", urgent.Note);
        Assert.Contains(filters.Places("usera"), place => place.FilterId == "v-door");
        Assert.Null(box.Meta(FilterMigration.PendingKey));

        // Idempotent: the re-run ran; nothing changes at the next start.
        Assert.Null(box.Switchover().Run());
        Filter again = filters.Find("v-door")!;
        Assert.Equal((door.Conditions!.ToJson(), door.Revision, door.Note), (again.Conditions!.ToJson(), again.Revision, again.Note));
    }

    [Fact]
    public void A_lists_filter_is_never_taken_for_one_whose_alert_rule_is_gone()
    {
        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        // The mark of a copied rule on a module's filter, with no alert rule of its id.
        box.Execute($"INSERT INTO filters (id, name, visibility, conditions, revision, created_ms, updated_ms, module) VALUES ('f-list', 'Banned', 'public', '{{\"version\":1,\"all\":[]}}', 1, 1, 1, 'plates');");
        box.Execute($"INSERT INTO filter_rules (id, filter_id, kind, params, enabled, created_ms, updated_ms) VALUES ('{FilterRuleMigration.IdOf("f-list", FilterRuleKinds.KeepFootage)}', 'f-list', '{FilterRuleKinds.KeepFootage}', '{{}}', 1, 1, 1);");

        Assert.Equal(0, box.Switchover().Run()!.Gone);

        Assert.Equal(1L, box.Scalar("SELECT COUNT(*) FROM filters WHERE id = 'f-list';"));
    }

    [Fact]
    public void A_rule_deleted_before_the_old_routes_synced_takes_its_filter_with_it_at_the_rerun()
    {
        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        box.Execute("DELETE FROM alert_rules WHERE id = 'r-quiet';");

        SwitchoverCopy copy = box.Switchover().Run()!;

        Assert.Equal(1, copy.Gone);
        Assert.Null(new FilterStore(box.Database, box.Time).Find("r-quiet"));
        Assert.NotNull(new FilterStore(box.Database, box.Time).Find("r-door"));
    }

    [Fact]
    public void After_the_switch_the_old_routes_writes_keep_the_subscriptions_in_step()
    {
        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        box.Switchover().Run();
        NotificationStore notifications = box.Notifications();
        var subscriptions = new SubscriptionStore(box.Database, box.Time);

        // A matrix write: Userb's camera offline by e-mail.
        notifications.Save("userb", [.. notifications.Rules("userb", isAdmin: false).Select(row => row.Trigger == NotificationTriggers.CameraOffline ? row with { Push = false, Email = true } : row)],
            CameraScope.All);
        Assert.Equal(["email"], subscriptions.Of("userb", SystemFilters.IdOf(NotificationTriggers.CameraOffline))!.Channels);

        // The matrix route shows what the subscriptions say, however they were written.
        Subscription annas = subscriptions.Of("usera", "r-door")!;
        box.Execute($"UPDATE subscriptions SET channels = '[\"push\",\"email\"]' WHERE id = '{annas.Id}';");
        Assert.Contains(notifications.Shown("usera", isAdmin: false), row => row.Trigger == "alert_rule.r-door" && row.Push && row.Email);

        // A rule changed through the old route: its push off takes its subscriptions away; an admin's subscription stays.
        box.Execute($"""
            INSERT INTO subscriptions (id, user_id, filter_id, channels, level, set_by, set_by_user_id, policy, created_ms, updated_ms)
            VALUES ('s-admin', 'userb', 'r-door', '["push"]', 'normal', 'admin', 'ada', 'may_leave', 0, 0)
            ON CONFLICT (user_id, filter_id) DO UPDATE SET id = 's-admin', set_by = 'admin', set_by_user_id = 'ada';
            """);
        box.Execute("UPDATE alert_rules SET push = 0 WHERE id = 'r-door';");
        Rule door = new AlertRuleStore(box.Database, box.Time).Find("r-door")!;
        box.Database.Write((connection, transaction) =>
        {
            FilterSync.Rule(connection, transaction, door, "ada", box.Time.GetUtcNow());
            return 0;
        });
        Assert.Null(subscriptions.Of("usera", "r-door"));
        Assert.Equal("s-admin", subscriptions.Of("userb", "r-door")!.Id);
    }

    /// <summary>What the old routes changed since the subscriptions and rules copies, or before them.</summary>
    private static void Change(SwitchoverBox box, long adaMute)
    {
        box.Execute("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('userd', 'userd', 'userd', 'x', 'viewer', 3);");
        NotificationStore notifications = box.Notifications();
        notifications.Save("usera", [.. notifications.Rules("usera", isAdmin: false).Select(row => row.Trigger switch
        {
            NotificationTriggers.CameraOffline => row with { Push = true },
            "onvif_profile_t.motion" => row with { Push = false },
            _ => row,
        })], CameraScope.All);
        box.Execute($"INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ('ada', 'r-door', {adaMute});");
        box.Execute($"UPDATE alert_rules SET urgency = 'normal', cooldown_ms = {TimeSpan.FromMinutes(10).TotalMilliseconds} WHERE id = 'r-door';");
        box.Insert(Late);
        notifications.Save("usera", [.. notifications.Rules("usera", isAdmin: false).Select(row => row.Trigger == Late.MatrixTrigger ? row with { Push = true } : row)], CameraScope.All);
    }
}
