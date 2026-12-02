using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// One urgency scale: the priority rules become the filters' urgency (urgent is critical), and every subscription from before
/// gets the nudge that keeps its level, so no one's delivery changes on the day the migration runs. Once, idempotent, all or nothing.
/// </summary>
public sealed class UrgencyMigrationTests
{
    private static readonly string[] Both = ["push", "email"];
    private static readonly string[] PushOnly = ["push"];
    private static readonly string[] EmailOnly = ["email"];

    /// <summary>A plain filter, an urgent one (an old priority rule), one whose urgent rule is off for an hour, one with a normal rule, and a system filter.</summary>
    private static readonly string[] Filters = ["f-plain", "f-urgent", "f-off", "f-normal", SystemFilters.IdOf(NotificationTriggers.CameraOffline)];

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        // The box ran it at start, empty: a box from before a project decision has not.
        Execute(host, $"DELETE FROM meta WHERE key = '{UrgencyMigration.DoneKey}';");
        // Past the old rules' own migrations, which it waits for.
        foreach (string key in new[] { Bullseye.Control.Host.Alerts.FilterRuleMigration.DoneKey, SubscriptionMigration.ResyncKey, Bullseye.Control.Host.Alerts.CameraAlarmsMigration.DoneKey })
        {
            Execute(host, $"INSERT INTO meta (key, value) VALUES ('{key}', '1') ON CONFLICT (key) DO NOTHING;");
        }

        foreach (string filter in Filters)
        {
            // The system filter may be the box's own already.
            string builtIn = filter.StartsWith("f-", StringComparison.Ordinal) ? "NULL" : $"'{SystemFilters.BuiltInOf(NotificationTriggers.CameraOffline)}'";
            Execute(host, $$"""
                INSERT OR IGNORE INTO filters (id, name, owner_user_id, visibility, built_in, conditions, revision, created_by, created_ms, updated_ms)
                VALUES ('{{filter}}', '{{filter}}', NULL, 'public', {{builtIn}}, '{"version":1,"all":[]}', 1, NULL, 0, 0);
                """);
        }

        long hourOn = host.Time.GetUtcNow().AddHours(1).ToUnixTimeMilliseconds();
        Rule(host, "r-urgent", "f-urgent", """{"version":1,"level":"urgent"}""", null);
        Rule(host, "r-off", "f-off", """{"version":1,"level":"urgent"}""", hourOn);
        Rule(host, "r-normal", "f-normal", """{"version":1,"level":"normal"}""", null);
        return host;
    }

    private static void Rule(ControlHostFixture host, string id, string filter, string json, long? offUntil) => Execute(host, $"""
        INSERT INTO filter_rules (id, filter_id, kind, params, enabled, off_until_ms, made_by_user_id, created_ms, updated_ms)
        VALUES ('{id}', '{filter}', 'priority', '{json}', {(offUntil is null ? 1 : 0)}, {(offUntil is { } until ? until.ToString(System.Globalization.CultureInfo.InvariantCulture) : "NULL")}, NULL, 0, 0);
        """);

    private static string User(ControlHostFixture host, string name) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    /// <summary>A subscription as one from before a project decision stands: its level, no nudge; following its level, or its own channels.</summary>
    private static string Subscribe(ControlHostFixture host, string user, string filter, NoticeLevel level, params string[] channels)
    {
        string id = $"{user}-{filter}";
        // A user starts with their role's system subscriptions: this one takes its place.
        Execute(host, $"DELETE FROM subscriptions WHERE user_id = '{user}' AND filter_id = '{filter}';");
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Add(
            new Subscription(id, user, filter, channels, level, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null) { FollowsLevel = channels.Length == 0 }));
        Execute(host, $"UPDATE subscriptions SET nudge = NULL WHERE id = '{id}';");
        return id;
    }

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static Subscription Of(ControlHostFixture host, string id) => host.Services.GetRequiredService<SubscriptionStore>().Find(id)!;

    private static WeekSchedule AlwaysQuiet()
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? hours));
        return hours;
    }

    /// <summary>The users' delivery settings the parity is checked under: as shipped, quiet and paused, and with channels turned off per level.</summary>
    private static IEnumerable<DeliverySettings> Settings(DateTimeOffset now) =>
    [
        DeliverySettings.Default,
        DeliverySettings.Default with { QuietHours = AlwaysQuiet() },
        DeliverySettings.Default with { PausedUntil = now.AddHours(1) },
        DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>>
            {
                [NoticeLevel.Normal] = new HashSet<string> { "email" },
                [NoticeLevel.Important] = new HashSet<string> { "push" },
                [NoticeLevel.Critical] = new HashSet<string> { "email" },
            },
        },
    ];

    /// <summary>Every notice of every subscription, as the delivery pipeline plans it, the way the dispatcher reads them (its filter's urgency with its nudge).</summary>
    private static List<string> Notices(ControlHostFixture host)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        IReadOnlyList<FilterRule> rules = host.Services.GetRequiredService<FilterRuleStore>().All();
        DeliveryPipeline pipeline = host.Services.GetRequiredService<DeliveryPipeline>();
        var notices = new List<string>();
        foreach (Subscription stored in host.Services.GetRequiredService<SubscriptionStore>().All())
        {
            Subscription subscription = Urgencies.Effective(stored, FilterRuleReader.UrgencyOf(rules, stored.FilterId));
            var filter = new Filter(stored.FilterId, stored.FilterId, null, FilterVisibility.Public, null, null, 1, null, now, now);
            var e = new BoxEvent("e1", "onvif_profile_t", "tamper", "gate", EventSeverity.Info, now, null, "Tamper.", new Dictionary<string, string>());
            int at = 0;
            foreach (DeliverySettings settings in Settings(now))
            {
                DeliveryPlan plan = pipeline.Plan(new DeliveryRequest(stored.UserId, subscription, filter, subscription.Level, e, now, settings, null, TimeZoneInfo.Utc, Both));
                notices.Add($"{stored.Id} #{at++}: {subscription.Level} {string.Join(",", plan.Channels)} {plan.Outcome}");
            }
        }

        return notices;
    }

    [Fact]
    public async Task No_one_gets_a_notice_by_other_channels_or_at_another_moment_after_the_migration()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera"), userb = User(host, "userb"), userd = User(host, "userd");
        // The common case: an urgent rule's subscriptions went at important (its notices said "Urgent:").
        Subscribe(host, usera, "f-urgent", NoticeLevel.Important);
        Subscribe(host, userb, "f-urgent", NoticeLevel.Important, "email");
        Subscribe(host, userd, "f-urgent", NoticeLevel.Critical, "push");
        Subscribe(host, usera, "f-plain", NoticeLevel.Normal);
        Subscribe(host, userb, "f-plain", NoticeLevel.Critical);
        Subscribe(host, userd, "f-plain", NoticeLevel.Important, "push", "email");
        Subscribe(host, usera, "f-off", NoticeLevel.Important);
        Subscribe(host, userb, "f-normal", NoticeLevel.Normal, "email");
        Subscribe(host, usera, SystemFilters.IdOf(NotificationTriggers.CameraOffline), NoticeLevel.Critical);
        Subscribe(host, userd, SystemFilters.IdOf(NotificationTriggers.CameraOffline), NoticeLevel.Normal);
        List<string> before = Notices(host);

        UrgencyMove move = host.Services.GetRequiredService<UrgencyMigration>().Run()!;

        Assert.Equal(before, Notices(host));
        // Nor later: the rule that was off for a while comes back on, and still no notice goes otherwise.
        host.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(before, Notices(host));
        // Every subscription without a nudge, the users' own system subscriptions included, is given one.
        Assert.Equal((3, 0), (move.Rules, move.Dropped));
        Assert.True(move.Subscriptions >= 10);
        Assert.DoesNotContain(host.Services.GetRequiredService<SubscriptionStore>().All(), subscription => subscription.Nudge is null);
    }

    [Fact]
    public async Task An_urgent_filter_becomes_critical_and_its_important_subscriptions_one_level_quieter()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera"), userb = User(host, "userb");
        string important = Subscribe(host, usera, "f-urgent", NoticeLevel.Important);
        string critical = Subscribe(host, userb, "f-urgent", NoticeLevel.Critical);
        string system = Subscribe(host, usera, SystemFilters.IdOf(NotificationTriggers.CameraOffline), NoticeLevel.Critical);

        host.Services.GetRequiredService<UrgencyMigration>().Run();

        FilterRule rule = host.Services.GetRequiredService<FilterRuleStore>().Of("f-urgent").Single();
        Assert.Equal(("r-urgent", FilterRuleKinds.Urgency, (FilterRuleParams)new UrgencyParams(NoticeLevel.Critical)), (rule.Id, rule.Kind, rule.Params!));
        Assert.Equal(-1, Of(host, important).Nudge);
        Assert.Equal(0, Of(host, critical).Nudge);
        // A system filter has no urgency rule (normal): a critical subscription of it keeps critical, two levels louder, never clamped.
        Assert.Equal(2, Of(host, system).Nudge);
    }

    [Fact]
    public async Task It_waits_for_the_old_rules_own_migrations_and_until_then_a_new_subscription_goes_at_its_level()
    {
        await using ControlHostFixture host = await StartAsync();
        Execute(host, $"DELETE FROM meta WHERE key = '{SubscriptionMigration.ResyncKey}';");
        string usera = User(host, "usera");
        // Written by an old route before the filter's urgency rule exists in its final form: no nudge yet.
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Add(
            new Subscription("early", usera, "f-urgent", PushOnly, NoticeLevel.Important, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        UrgencyMigration migration = host.Services.GetRequiredService<UrgencyMigration>();

        Assert.Null(migration.Run());
        Assert.Null(Of(host, "early").Nudge);

        Execute(host, $"INSERT INTO meta (key, value) VALUES ('{SubscriptionMigration.ResyncKey}', '1');");
        Assert.NotNull(migration.Run());
        Assert.Equal((-1, true), (Of(host, "early").Nudge, Of(host, "early").NudgeKept));
    }

    [Fact]
    public async Task It_runs_once_and_a_failure_leaves_everything_as_it_was()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera");
        string id = Subscribe(host, usera, "f-urgent", NoticeLevel.Important);
        UrgencyMigration migration = host.Services.GetRequiredService<UrgencyMigration>();

        Assert.ThrowsAny<InvalidOperationException>(() => migration.Run(() => throw new InvalidOperationException("test")));
        Assert.Null(Of(host, id).Nudge);
        Assert.Equal(FilterRuleKinds.LegacyPriority, host.Services.GetRequiredService<FilterRuleStore>().Of("f-urgent").Single().Kind);

        Assert.NotNull(migration.Run());
        Assert.Null(migration.Run());
        Assert.Equal(-1, Of(host, id).Nudge);
    }

    [Fact]
    public async Task A_filter_with_an_urgency_rule_already_keeps_it_and_its_old_priority_rule_goes()
    {
        await using ControlHostFixture host = await StartAsync();
        Execute(host, """
            INSERT INTO filter_rules (id, filter_id, kind, params, enabled, off_until_ms, made_by_user_id, created_ms, updated_ms)
            VALUES ('r-urgent-new', 'f-urgent', 'urgency', '{"version":1,"level":"important"}', 1, NULL, NULL, 0, 0);
            """);

        UrgencyMove move = host.Services.GetRequiredService<UrgencyMigration>().Run()!;

        Assert.Equal(1, move.Dropped);
        Assert.Equal("r-urgent-new", host.Services.GetRequiredService<FilterRuleStore>().Of("f-urgent").Single().Id);
    }

    [Fact]
    public async Task A_subscription_made_after_it_with_a_level_keeps_that_level_and_one_made_by_the_app_follows_the_filter()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<UrgencyMigration>().Run();
        string usera = User(host, "usera"), userb = User(host, "userb");
        SubscriptionStore store = host.Services.GetRequiredService<SubscriptionStore>();

        // The old rules' routes write a level: it is what it goes at.
        Assert.True(store.Add(new Subscription("old-route", usera, "f-urgent", PushOnly, NoticeLevel.Important, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        Assert.True(store.Add(new Subscription("app", userb, "f-urgent", EmailOnly, NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null) { Nudge = 0 }));

        IReadOnlyList<FilterRule> rules = host.Services.GetRequiredService<FilterRuleStore>().All();
        Assert.Equal(NoticeLevel.Important, Urgencies.LevelOf(Of(host, "old-route"), FilterRuleReader.UrgencyOf(rules, "f-urgent")));
        Assert.Equal(NoticeLevel.Critical, Urgencies.LevelOf(Of(host, "app"), FilterRuleReader.UrgencyOf(rules, "f-urgent")));
    }
}
