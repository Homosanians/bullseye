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
/// A project decision, the subscriptions copy: today's matrix becomes subscriptions, once, in one transaction. Every row a user has in effect today (their own, or the
/// default of their role, or an alert rule's row taken from the rows it was made from) that sends by some channel becomes a subscription to
/// that row's filter with the same channels and break; a mute becomes a pause; the rules that pushed only while armed are audited and
/// counted for the admins' one-time notice at the flip.
/// </summary>
public sealed class SubscriptionMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly KeptAudit _audit = new();

    public SubscriptionMigrationTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        Fill();
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    private static IReadOnlyList<Rule> Rules =>
    [
        new("r-door", "Front door", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z-porch")) },
            RuleTrigger.Enters, null, null, NoticeLevel.Critical, true, TimeSpan.FromMinutes(5), true, false, "z-porch", ["server_analytics.person"], 0),
        new("r-quiet", "Quiet one", true, null, RuleConditions.Any with { Labels = Pick.Only("car") },
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, false, null, false, false, null, [], 1),
        new("r-events", "Camera events", true, BuiltinRules.CameraEvents, RuleConditions.Any,
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, true, null, true, false, null, [], 2),
    ];

    [Fact]
    public void Every_row_in_effect_that_sends_becomes_a_subscription_to_its_filter_with_the_same_channels()
    {
        SubscriptionCopy? copy = Migration().Run();

        Assert.NotNull(copy);
        var notifications = new NotificationStore(_database);
        IReadOnlyList<Subscription> all = new SubscriptionStore(_database, _time).All();
        int expected = 0;
        foreach ((string user, bool admin) in new[] { ("ada", true), ("usera", false), ("userb", false) })
        {
            foreach (RuleSetting row in notifications.Rules(user, admin).Where(row => row.Push || row.Email))
            {
                string? filter = NotificationTriggers.AlertRuleOf(row.Trigger) is { } rule ? rule : SystemFilters.IdOf(row.Trigger);
                if (row.Trigger.StartsWith("server_analytics.", StringComparison.Ordinal))
                {
                    // Our detector's old rows have no system filter (they never fire): no subscription.
                    Assert.DoesNotContain(all, subscription => subscription.FilterId == filter);
                    continue;
                }

                if (filter is "r-quiet")
                {
                    // A rule that does not push sent nothing by its row: no subscription.
                    Assert.DoesNotContain(all, subscription => subscription.FilterId == filter);
                    continue;
                }

                expected++;
                Subscription made = Assert.Single(all, subscription => subscription.UserId == user && subscription.FilterId == filter);
                Assert.Equal([.. new[] { row.Push ? "push" : null, row.Email ? "email" : null }.OfType<string>()], made.Channels);
                Assert.Equal((SubscriptionSetBy.Self, SubscriptionPolicy.MayLeave), (made.SetBy, made.Policy));
            }
        }

        Assert.Equal(expected, all.Count);
        Assert.Equal(expected, copy.Made);

        // The rule's own break and its level: an urgent rule's start important.
        Subscription door = Assert.Single(all, subscription => subscription.UserId == "usera" && subscription.FilterId == "r-door");
        Assert.Equal((NoticeLevel.Important, (TimeSpan?)TimeSpan.FromMinutes(5)), (door.Level, door.Break));
        Assert.All(all.Where(subscription => subscription.FilterId != "r-door"), subscription => Assert.Null(subscription.Break));

        // Ada is on defaults: an admin's camera offline by push and e-mail; the rule's row from the detector row it was made of (push).
        Assert.Contains(all, subscription => subscription.UserId == "ada" && subscription.FilterId == SystemFilters.IdOf(NotificationTriggers.CameraOffline)
            && subscription.Channels.SequenceEqual(["push", "email"]));
        Assert.Contains(all, subscription => subscription.UserId == "ada" && subscription.FilterId == "r-door" && subscription.Channels.SequenceEqual(["push"]));

        // Usera turned camera offline off: none.
        Assert.DoesNotContain(all, subscription => subscription.UserId == "usera" && subscription.FilterId == SystemFilters.IdOf(NotificationTriggers.CameraOffline));
    }

    [Fact]
    public void A_mute_becomes_a_pause_of_the_users_own_subscriptions_until_it_ends()
    {
        Migration().Run();
        IReadOnlyList<Subscription> all = new SubscriptionStore(_database, _time).All();

        // Usera muted the door rule: her subscription to its filter is paused until then.
        Assert.Equal(Now.AddHours(1), Assert.Single(all, subscription => subscription.UserId == "usera" && subscription.FilterId == "r-door").PausedUntil);

        // Userb muted the built-in camera events rule: every camera event subscription of his is paused; his camera offline is not.
        Subscription[] ivanEvents = [.. all.Where(subscription => subscription.UserId == "userb" && SystemFilters.IsCameraEvent(TriggerOf(subscription.FilterId)))];
        Assert.NotEmpty(ivanEvents);
        Assert.All(ivanEvents, subscription => Assert.Equal(Now.AddMinutes(30), subscription.PausedUntil));
        Assert.Null(Assert.Single(all, subscription => subscription.UserId == "userb" && subscription.FilterId == SystemFilters.IdOf(NotificationTriggers.CameraOffline)).PausedUntil);

        // Ada's mute had ended: nothing paused.
        Assert.All(all.Where(subscription => subscription.UserId == "ada"), subscription => Assert.Null(subscription.PausedUntil));
    }

    [Fact]
    public void The_rules_that_pushed_only_while_armed_are_audited_and_counted_for_the_admins_notice()
    {
        SubscriptionCopy? copy = Migration().Run();
        IReadOnlyList<Subscription> all = new SubscriptionStore(_database, _time).All();

        // The door rule, and the built-in rule that every camera event's row went by.
        int armedOnly = all.Count(subscription => subscription.FilterId == "r-door" || SystemFilters.IsCameraEvent(TriggerOf(subscription.FilterId)));
        Assert.Equal(armedOnly, copy!.ArmedOnly);
        Assert.Equal(armedOnly.ToString(System.Globalization.CultureInfo.InvariantCulture), Meta(SubscriptionMigration.ArmedOnlyKey));
        Assert.Equal($"{armedOnly} subscriptions used to notify only while armed and now always do", SubscriptionMigration.ArmedOnlyNotice(armedOnly));
        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, entry => Assert.Equal((AuditActions.AlertRuleChanged, "system"), (entry.Action, entry.ActorKind)));
        Assert.Contains(_audit.Entries, entry => entry.Target == "r-door" && entry.Description.Contains("Front door", StringComparison.Ordinal));
        Assert.Contains(_audit.Entries, entry => entry.Target == "r-events");
    }

    [Fact]
    public void An_audit_that_fails_after_the_commit_leaves_the_subscriptions_made_and_says_so()
    {
        // The armed-only audit is written once the subscriptions are stored; its failure is the audit's alone.
        var migration = new SubscriptionMigration(_database, new NotificationStore(_database), new ThrowingAudit(), _time, NullLogger.Instance);

        SubscriptionCopy? copy = migration.Run();

        Assert.NotNull(copy);
        Assert.Equal(copy.Made, new SubscriptionStore(_database, _time).All().Count);
        Assert.NotNull(Meta(SubscriptionMigration.DoneKey));
    }

    [Fact]
    public void It_runs_once_after_the_backfill_and_a_second_run_changes_nothing()
    {
        Execute("DELETE FROM meta WHERE key = '" + FilterFactsBackfill.DoneKey + "';");
        Assert.Null(Migration().Run());
        Assert.Empty(new SubscriptionStore(_database, _time).All());

        Execute("INSERT INTO meta (key, value) VALUES ('" + FilterFactsBackfill.DoneKey + "', '1');");
        Assert.NotNull(Migration().Run());
        int made = new SubscriptionStore(_database, _time).All().Count;
        Assert.Null(Migration().Run());
        Assert.Equal(made, new SubscriptionStore(_database, _time).All().Count);
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public void The_system_filters_are_there_for_every_row_never_deleted_and_no_ones_place()
    {
        Migration().Run();
        var filters = new FilterStore(_database, _time).All().ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        foreach (string trigger in SystemFilters.Triggers)
        {
            Filter filter = filters[SystemFilters.IdOf(trigger)];
            Assert.Equal((SystemFilters.BuiltInOf(trigger), FilterVisibility.Public, SystemFilters.NameOf(trigger)), (filter.BuiltIn, filter.Visibility, filter.Name));
            Assert.Equal(SystemFilters.ConditionsOf(trigger).ToJson(), filter.Conditions!.ToJson());
        }

        Assert.Throws<SqliteException>(() => Execute($"DELETE FROM filters WHERE id = '{SystemFilters.IdOf(NotificationTriggers.CameraOffline)}';"));
        Execute("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('new', 'new', 'new', 'x', 'viewer', 0);");
        Assert.Equal(0L, (long)Scalar("SELECT COUNT(*) FROM filter_places p JOIN filters f ON f.id = p.filter_id WHERE p.user_id = 'new' AND f.built_in LIKE 'system:%';")!);
        Assert.True((long)Scalar("SELECT COUNT(*) FROM filter_places WHERE user_id = 'new';")! >= 2);
    }

    [Fact]
    public void A_subscription_an_admin_set_may_be_left_while_its_policy_says_so_and_one_per_user_and_filter()
    {
        Migration().Run();
        var store = new SubscriptionStore(_database, _time);
        var set = new Subscription("s-admin", "userb", "r-door", ["email"], NoticeLevel.Critical, null, null, SubscriptionSetBy.Admin, "ada", SubscriptionPolicy.MayLeave, null);
        Execute("DELETE FROM subscriptions WHERE user_id = 'userb' AND filter_id = 'r-door';");
        Assert.True(store.Add(set));
        Assert.False(store.Add(set with { Id = "s-again" }));
        Assert.True(store.Leave("userb", "s-admin"));
        Assert.DoesNotContain(store.All(), subscription => subscription.Id == "s-admin");

        // Mandatory exists in the model (the enterprise package's), and no route sets it: such a one is not left.
        Assert.True(store.Add(set with { Id = "s-must", Policy = SubscriptionPolicy.Mandatory }));
        Assert.False(store.Leave("userb", "s-must"));
        Assert.Contains(store.All(), subscription => subscription.Id == "s-must");
        Assert.Equal(NoticeLevel.Important, NoticeLevels.ForChannel(NoticeLevel.Critical, "push"));
        Assert.Equal(NoticeLevel.Important, NoticeLevels.ForChannel(NoticeLevel.Critical, "email"));
        Assert.Equal(NoticeLevel.Normal, NoticeLevels.ForChannel(NoticeLevel.Normal, "push"));
    }

    private static string TriggerOf(string filterId) => SystemFilters.Triggers.FirstOrDefault(trigger => SystemFilters.IdOf(trigger) == filterId) ?? string.Empty;

    private SubscriptionMigration Migration() => new(_database, new NotificationStore(_database), _audit, _time, NullLogger.Instance);

    private void Fill()
    {
        _database.Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES
                    ('ada', 'ada', 'ada', 'x', 'admin', 0), ('usera', 'usera', 'usera', 'x', 'viewer', 0), ('userb', 'userb', 'userb', 'x', 'viewer', 0);
                """);
            var rules = new AlertRuleStore(_database, _time);
            foreach (Rule rule in Rules)
            {
                rules.Insert(connection, transaction, rule);
            }

            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{DayOneMigration.DoneKey}', '1');
                INSERT INTO notification_rules (user_id, trigger, push, email) VALUES
                    ('usera', 'camera_offline', 0, 0), ('usera', 'onvif_profile_t.motion', 1, 0), ('usera', 'alert_rule.r-door', 1, 0),
                    ('userb', 'alert_rule.r-quiet', 1, 1);
                INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES
                    ('usera', 'r-door', {Now.AddHours(1).ToUnixTimeMilliseconds()}), ('userb', 'r-events', {Now.AddMinutes(30).ToUnixTimeMilliseconds()}),
                    ('ada', 'r-door', {Now.AddMinutes(-1).ToUnixTimeMilliseconds()});
                """);
            FilterMigration.Copy(connection, transaction, Now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, Now);
            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{FilterMigration.DoneKey}', '1'), ('{FilterFactsBackfill.DoneKey}', '1');
                """);
            return 0;
        });
    }

    private string? Meta(string key) => Scalar($"SELECT value FROM meta WHERE key = '{key}';") as string;

    private object? Scalar(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private void Execute(string sql) => _database.Write((connection, transaction) =>
    {
        Run(connection, transaction, sql);
        return 0;
    });

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class ThrowingAudit : IAuditLog
    {
        public void Write(AuditEntry entry) => throw new InvalidOperationException("The audit queue is gone.");
    }

    private sealed class KeptAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry) => Entries.Add(entry);
    }
}
