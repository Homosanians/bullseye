using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The gate for the subscriptions copy and the switchover: everyone who got a notice still gets the same notice. One fixture stream of events, the box's own
/// included, goes through today's dispatcher (the matrix, the alert rules) on one box and, on another set up alike, through the switched path:
/// subscriptions, and priority from the rules on filters. That box is upgraded as a real one will be: the subscriptions and rules copies at their updates,
/// then what the old routes changed since (a Stays rule, a rule with no zone, an admin's mute, matrix rows), then the switchover's re-run. The notices must
/// be the same, to the same users, on the same channels, in one order across the channels. Armed was removed: a rule that
/// pushed only while armed now always goes out on both paths, so on a box that was disarmed these are the one difference; the test lists them.
/// </summary>
public sealed partial class NotificationGateTests(ITestOutputHelper output)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    [Fact]
    public async Task Everyone_who_got_a_notice_still_gets_the_same_notice_through_the_subscriptions()
    {
        await using AlertWalk today = await AlertWalk.StartAsync(email: true);
        await using AlertWalk subscribed = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true, rules: RulePath.FilterRules);
        foreach (AlertWalk walk in new[] { today, subscribed })
        {
            Arrange(walk);
        }

        CopyAsAtTheirUpdates(subscribed);
        foreach (AlertWalk walk in new[] { today, subscribed })
        {
            ArrangeSince(walk);
        }

        SwitchoverCopy rerun = subscribed.Host.Services.GetRequiredService<Switchover>().Run()!;
        Assert.True(rerun.Subscriptions > 0);

        // The subscriptions' channels become each user's channels for each level, every one that differs keeping its own
        // as an override; once, after the re-run, as the box's start runs it. Not one notice changes.
        DeliveryChannelsMove moved = subscribed.Host.Services.GetRequiredService<DeliveryChannelsMigration>().Run()!;
        // A project decision at the end of the chain (the two copies, the re-run, the channels): the urgency moves to the filters and every
        // subscription gets the nudge that keeps its level. Still not one notice changes.
        UrgencyMove urgency = new UrgencyMigration(subscribed.Host.Services.GetRequiredService<ControlDatabase>(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            afterCameraAlarms: false).Run()!;
        Assert.True(urgency.Subscriptions > 0);
        Assert.Contains(moved.Users, user => user.Overrides > 0);
        Assert.Contains(subscribed.Host.Services.GetRequiredService<SubscriptionStore>().All(), subscription => subscription.FollowsLevel);
        foreach (DeliveryChannelsUser user in moved.Users)
        {
            output.WriteLine($"{user.UserId}: {user.LevelsText}; {user.Overrides} overrides");
        }

        // The levels, overrides and settings the new path reads: an important level (the urgent rule's) next to normal; quiet hours that
        // hold no hour of the stream and a pause that ended before it (they change nothing); the first push of each box refused once, then
        // sent by the retry.
        Assert.Contains(moved.Users, user => user.Levels.ContainsKey(NoticeLevel.Important));
        Assert.Contains(subscribed.Host.Services.GetRequiredService<SubscriptionStore>().All(), subscription => subscription.Level == NoticeLevel.Important);
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('0', 20) + "1111", 7)], out WeekSchedule? evenings));
        DeliverySettingsStore delivery = subscribed.Host.Services.GetRequiredService<DeliverySettingsStore>();
        string usera = User(subscribed, "usera").Id;
        delivery.Save(usera, delivery.Of(usera) with { QuietHours = evenings, PausedUntil = subscribed.Host.Time.GetUtcNow().AddMinutes(-5) });
        foreach (AlertWalk walk in new[] { today, subscribed })
        {
            walk.Push.Outcome = attempt => attempt == 0 ? DeliveryOutcome.Retry : DeliveryOutcome.Sent;
        }

        foreach (AlertWalk walk in new[] { today, subscribed })
        {
            await StreamAsync(walk);
            walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
            await walk.Host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        }

        List<string> before = Notices(today);
        List<string> after = Notices(subscribed);
        output.WriteLine("Today:" + Environment.NewLine + string.Join(Environment.NewLine, before));
        output.WriteLine("Subscriptions:" + Environment.NewLine + string.Join(Environment.NewLine, after));

        // The armed-only rule "Night gate" sent nothing while disarmed before Armed was removed; now it notifies on both paths. On a box that
        // was disarmed these are the one difference, listed here; the two paths agree on them.
        string[] armedOnly = [.. after.Where(line => line.Contains("alert_rule.Night gate", StringComparison.Ordinal))];
        output.WriteLine("Now always (armed only before):" + Environment.NewLine + string.Join(Environment.NewLine, armedOnly));
        Assert.NotEmpty(armedOnly);
        Assert.Equal(before, after);

        // The stream reaches every kind of notice: none agrees by sending nothing. The Stays rule and the rule with no zone send; the admin's
        // mute holds only the admin's notices of the Gate's rule (a mute is notifications only).
        foreach (string trigger in new[]
        {
            NotificationTriggers.CameraOffline, NotificationTriggers.CameraOnline, NotificationTriggers.RecorderUnreachable, NotificationTriggers.StorageProblem,
            NotificationTriggers.BullseyeOffline, "onvif_profile_t.tamper", "onvif_profile_m.line_cross", "alert_rule.",
        })
        {
            Assert.Contains(before, line => line.Contains(" " + trigger, StringComparison.Ordinal));
        }

        Assert.Contains(before, line => line.StartsWith("usera push alert_rule.Lingering", StringComparison.Ordinal) && !line.Contains("Urgent", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("admin push alert_rule.the Porch", StringComparison.Ordinal) && line.Contains("| Critical: ", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("userf push alert_rule.Anyone at the gate", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("admin push alert_rule.", StringComparison.Ordinal));
        Assert.DoesNotContain(before, line => line.StartsWith("admin push alert_rule.the Gate", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("usera push alert_rule.the Gate", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("usera email", StringComparison.Ordinal));
        Assert.Contains(before, line => line.Contains("more)", StringComparison.Ordinal) || line.Contains("held", StringComparison.Ordinal));
        Assert.DoesNotContain(before, line => line.StartsWith("userd", StringComparison.Ordinal));

        // One order across the channels: push and e-mail interleave as they were sent, and the order is the same on both boxes.
        Assert.Contains(before.Zip(before.Skip(1)), pair => pair.First.Contains(" email ", StringComparison.Ordinal) && pair.Second.Contains(" push ", StringComparison.Ordinal));

        // Every notice of the subscription path has its log row, with its filter's revision.
        NoticeLogStore log = subscribed.Host.Services.GetRequiredService<NoticeLogStore>();
        IReadOnlyList<NoticeLogRow> rows = log.Newest(null, 1000);
        Assert.Equal(after.Count, rows.Count(row => row.Result == DeliveryStates.Sent));
        FilterStore filters = subscribed.Host.Services.GetRequiredService<FilterStore>();
        Assert.All(rows, row => Assert.Equal(filters.Find(row.FilterId)!.Revision, row.FilterRevision));
    }

    [Fact]
    public async Task A_pause_quiet_hours_and_a_mute_hold_the_users_notices()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true);
        Arrange(walk);
        Migrate(walk);
        SubscriptionStore store = walk.Host.Services.GetRequiredService<SubscriptionStore>();
        string usera = User(walk, "usera").Id;
        Subscription tamper = store.All().Single(subscription => subscription.UserId == usera && subscription.FilterId == SystemFilters.IdOf("onvif_profile_t.tamper"));
        Execute(walk, $"UPDATE subscriptions SET paused_until_ms = {walk.Host.Time.GetUtcNow().AddMinutes(10).ToUnixTimeMilliseconds()} WHERE id = '{tamper.Id}';");

        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        Assert.DoesNotContain(walk.Push.Calls, call => call.UserId == usera);

        // Paused no more, but quiet at every hour (her delivery settings' quiet hours; a subscription's own are read no more): still nothing.
        // Then neither: the notice goes.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(11));
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? always));
        string stored = System.Text.Json.JsonSerializer.Serialize(always.Days);
        Execute(walk, $"UPDATE subscriptions SET quiet_hours = '{stored}' WHERE id = '{tamper.Id}';");
        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        Assert.Contains(walk.Push.Calls, call => call.UserId == usera);
        int before = walk.Push.Calls.Count(call => call.UserId == usera);

        DeliverySettingsStore delivery = walk.Host.Services.GetRequiredService<DeliverySettingsStore>();
        delivery.Save(usera, DeliverySettings.Default with { QuietHours = always });
        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        Assert.Equal(before, walk.Push.Calls.Count(call => call.UserId == usera));

        delivery.Save(usera, DeliverySettings.Default);
        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        Assert.Contains(walk.Push.Calls, call => call.UserId == usera && call.Notice.Trigger == "onvif_profile_t.tamper");
    }

    [Fact]
    public async Task A_retry_repeats_the_notice_its_log_row_was_for_and_the_row_follows_it()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true);
        Arrange(walk);
        Migrate(walk);
        string usera = User(walk, "usera").Id;
        bool refusing = true;
        walk.Push.Outcome = _ => refusing ? DeliveryOutcome.Retry : DeliveryOutcome.Sent;

        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        refusing = false;
        NoticeLogStore log = walk.Host.Services.GetRequiredService<NoticeLogStore>();
        NoticeLogRow first = Assert.Single(log.Newest(usera, 10), row => row.Channel == "push");
        Assert.Equal(DeliveryStates.Pending, first.Result);

        walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await walk.Host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);

        Assert.Equal(DeliveryStates.Sent, Assert.Single(log.Newest(usera, 10), row => row.Channel == "push").Result);
        Assert.Equal(2, walk.Push.Calls.Count(call => call.UserId == usera && call.Notice.Trigger == "onvif_profile_t.tamper"));
    }

    /// <summary>The same users, matrix, rules, and mutes on each box.</summary>
    private static void Arrange(AlertWalk walk)
    {
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        AlertWalk.AddCamera(walk.Host, "yard", "Yard");
        UserRecord usera = accounts.CreateUser(new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        UserRecord userb = accounts.CreateUser(new NewUser("userb", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        accounts.CreateUser(new NewUser("userd", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, null));
        UserRecord usere = accounts.CreateUser(new NewUser("usere", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

        // Usera: tamper and line crossing by push and e-mail, camera offline by e-mail too, motion on, the Gate's rule by e-mail as well.
        NotificationStore notifications = walk.Host.Services.GetRequiredService<NotificationStore>();
        string gateRule = walk.RuleTrigger(AlertWalk.GateZone);
        RuleSetting[] annas =
        [
            .. notifications.Rules(usera.Id, isAdmin: false).Select(row => row.Trigger switch
            {
                "onvif_profile_t.tamper" or "onvif_profile_m.line_cross" => row with { Push = true, Email = true },
                NotificationTriggers.CameraOffline => row with { Push = true, Email = true },
                NotificationTriggers.CameraOnline => row with { Push = true },
                "onvif_profile_t.motion" => row with { Push = true },
                _ when row.Trigger == gateRule => row with { Push = true, Email = true },
                _ => row,
            }),
        ];
        notifications.Save(usera.Id, annas, CameraScope.All);

        // Userb: only the yard in his own camera filter, so nothing about the gate.
        notifications.Save(userb.Id, notifications.Rules(userb.Id, isAdmin: false), CameraScope.NoneExcept("yard"));

        // The Drive's rule has a break of its own; the Porch's is muted by Usera for an hour; "Night gate" was armed-only, which no longer holds
        // anything (its break is its own, so that its notices, which now always go, hold no other). The camera's counted list lets its line crossing and tamper alert.
        walk.EditRule(AlertWalk.DriveZone, rule => rule with { Cooldown = TimeSpan.FromMinutes(10) });

        // The Porch's rule is urgent. Its notices say "Urgent:"; a notice of another rule about the same event (the Stays rule on the
        // Porch) does not, as today a match's priority is its own rule's, not the event's.
        walk.EditRule(AlertWalk.PorchZone, rule => rule with { Urgency = NoticeLevel.Critical });
        AlertRuleStore rules = walk.Host.Services.GetRequiredService<AlertRuleStore>();
        var night = new Rule("r-night", "Night gate", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.GateZone)), Labels = Pick.Only("person") },
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, true, TimeSpan.Zero, true, false, null, [], 50);
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            rules.Insert(connection, transaction, night);
            return 0;
        });
        notifications.Save(usera.Id, [.. notifications.Rules(usera.Id, isAdmin: false).Select(row => row.Trigger == night.MatrixTrigger ? row with { Push = true } : row)], CameraScope.All);

        // Usere: only "Night gate" of the Gate's rules; it was armed-only, and with Armed removed it notifies him on both paths.
        notifications.Save(usere.Id, [.. notifications.Rules(usere.Id, isAdmin: false).Select(row =>
            row.Trigger == night.MatrixTrigger ? row with { Push = true } : row.Trigger == gateRule ? row with { Push = false, Email = false } : row)], CameraScope.All);
        Rule porch = rules.List().Single(rule => rule.FromZoneId == AlertWalk.PorchZone);
        walk.Host.Services.GetRequiredService<RuleMuteStore>().Mute(usera.Id, porch.Id, walk.Host.Time.GetUtcNow().AddHours(1));
        CountedBox.Set(walk.Host.Services, [new CountedEvent(EventSource.OnvifProfileM), new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper)]);
    }

    /// <summary>
    /// The box as the subscriptions and rules copies left it: the filters copy and the facts backfill for the rules made since the start, then the
    /// subscriptions and rules copied from the old tables, and not yet switched (the re-run's keys are not written, so the old routes' writes reach only the
    /// old tables, as on a real box until the switchover).
    /// </summary>
    private static void CopyAsAtTheirUpdates(AlertWalk walk)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, now);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                DELETE FROM subscriptions; DELETE FROM filter_rules;
                DELETE FROM meta WHERE key IN ('{SubscriptionMigration.DoneKey}', '{SubscriptionMigration.ArmedOnlyKey}', '{SubscriptionMigration.ResyncKey}',
                    '{SubscriptionMigration.PendingKey}', '{FilterRuleMigration.DoneKey}', '{FilterRuleMigration.ResyncKey}', '{FilterPaths.ArmedOnlyToldKey}', '{UrgencyMigration.DoneKey}');
                """;
            return command.ExecuteNonQuery();
        });
        SubscriptionCopy copy = walk.Host.Services.GetRequiredService<SubscriptionMigration>().Run()!;
        Assert.Empty(copy.PendingRules);
        Assert.True(copy.ArmedOnly > 0);
        Assert.NotNull(walk.Host.Services.GetRequiredService<FilterRuleMigration>().Run());
    }

    /// <summary>
    /// What the old routes changed after the subscriptions and rules copies: a Stays rule on the Porch that Usera gets, a rule with no zone that a new user gets, and
    /// the admin's mute of the Gate's rule (a mute is notifications only: it holds the admin's own notices, nothing else).
    /// </summary>
    private static void ArrangeSince(AlertWalk walk)
    {
        AlertRuleStore rules = walk.Host.Services.GetRequiredService<AlertRuleStore>();
        var lingering = new Rule("r-lingering", "Lingering", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)), Labels = Pick.Only("person") },
            new RuleTrigger(RuleTriggerKind.Stays, 30), null, null, NoticeLevel.Normal, true, TimeSpan.Zero, false, false, null, [], 51);
        var anyone = new Rule("r-anyone", "Anyone at the gate", true, null, RuleConditions.Any with { Cameras = Pick.Only("gate"), Labels = Pick.Only("person") },
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, true, TimeSpan.Zero, false, false, null, [], 52);
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            rules.Insert(connection, transaction, lingering);
            rules.Insert(connection, transaction, anyone);
            return 0;
        });

        // Userf is a user added since the copies: she gets only the rule with no zone.
        NotificationStore notifications = walk.Host.Services.GetRequiredService<NotificationStore>();
        string usera = User(walk, "usera").Id;
        string userf = walk.Host.Services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("userf", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;
        notifications.Save(usera, [.. notifications.Rules(usera, isAdmin: false).Select(row => row.Trigger == lingering.MatrixTrigger ? row with { Push = true } : row)], CameraScope.All);
        notifications.Save(userf, [.. notifications.Rules(userf, isAdmin: false).Select(row => row with { Push = row.Trigger == anyone.MatrixTrigger, Email = false })], CameraScope.All);

        string admin = walk.Host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        Rule gate = rules.List().Single(rule => rule.FromZoneId == AlertWalk.GateZone);
        walk.Host.Services.GetRequiredService<RuleMuteStore>().Mute(admin, gate.Id, walk.Host.Time.GetUtcNow().AddHours(1));
    }

    /// <summary>The filters copy and the facts backfill for the rules made since the start, then the subscriptions from the matrix, as at an update.</summary>
    private static void Migrate(AlertWalk walk)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, now);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM subscriptions; DELETE FROM meta WHERE key IN ('{SubscriptionMigration.DoneKey}', '{SubscriptionMigration.ArmedOnlyKey}');";
            return command.ExecuteNonQuery();
        });
        SubscriptionCopy copy = walk.Host.Services.GetRequiredService<SubscriptionMigration>().Run()!;
        Assert.Empty(copy.PendingRules);
        Assert.True(copy.ArmedOnly > 0);
    }

    /// <summary>The fixture stream: our detector's people and cars, the camera's own events, the box's own notices.</summary>
    private static async Task StreamAsync(AlertWalk walk)
    {
        // A person into the Gate (the Gate's rule and "Night gate"); a car into the Drive; a person into the Porch (Usera muted it).
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));
        walk.Host.Time.Advance(TimeSpan.FromSeconds(20));
        await walk.WalkAsync(walk.Track("confirmed", 2, label: "vehicle", entered: [AlertWalk.DriveZone]));
        walk.Host.Time.Advance(TimeSpan.FromSeconds(20));
        await walk.WalkAsync(walk.Track("confirmed", 3, entered: [AlertWalk.PorchZone]));

        // Within the break: another person at the Gate is held and counted; another car within the Drive's own break too.
        walk.Host.Time.Advance(TimeSpan.FromSeconds(20));
        await walk.WalkAsync(walk.Track("confirmed", 4, entered: [AlertWalk.GateZone]));
        await walk.WalkAsync(walk.Track("confirmed", 5, label: "vehicle", entered: [AlertWalk.DriveZone]));

        // The camera's own: tamper (never held), line crossing, motion (not counted), its person (our detector is on: not its to alert).
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross, "gate");
        await RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate");
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.Person, "gate");

        // After the breaks, a person at the Gate again, and the earlier notices folded into it.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await walk.WalkAsync(walk.Track("confirmed", 6, entered: [AlertWalk.GateZone]));

        // A person who walks onto the Porch and stays there over 30 s (the Stays rule "Lingering").
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        var lingerer = new StaysFlowTests.Walker(walk, 7);
        DateTimeOffset inAt = await lingerer.WalkInAsync(AlertWalk.PorchZone);
        while (walk.Host.Time.GetUtcNow() < inAt.AddSeconds(40))
        {
            await lingerer.StandAsync(new StaysFlowTests.Visit(AlertWalk.PorchZone, inAt));
        }

        // The box's own: the yard offline and back, the recorder (once loud, once a planned start's quiet), storage, Bullseye offline.
        BoxEvent offline = SystemEvent(walk, SystemEventKinds.CameraOffline, "yard", told: true);
        await walk.HandleAsync(new EventChange(offline, EventPhase.Updated) { NewFacts = [HealthData.Told] });
        walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await walk.HandleAsync(new EventChange(offline with { EndUtc = walk.Host.Time.GetUtcNow() }, EventPhase.Ended));
        await walk.HandleAsync(new EventChange(SystemEvent(walk, SystemEventKinds.RecorderUnreachable, null), EventPhase.Started));
        await walk.HandleAsync(new EventChange(SystemEvent(walk, SystemEventKinds.RecorderUnreachable, null, quiet: true), EventPhase.Started));
        await walk.HandleAsync(new EventChange(SystemEvent(walk, SystemEventKinds.StorageProblem, null), EventPhase.Started));
        BoxEvent outage = SystemEvent(walk, SystemEventKinds.BullseyeOffline, null);
        await walk.HandleAsync(new EventChange(outage with { EndUtc = walk.Host.Time.GetUtcNow().AddSeconds(1) }, EventPhase.Ended));
    }

    private static BoxEvent SystemEvent(AlertWalk walk, string kind, string? camera, bool quiet = false, bool told = false)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        var data = new Dictionary<string, string>(StringComparer.Ordinal) { [OutageData.Reason] = OutageData.LostPower };
        if (quiet)
        {
            data[OutageData.Quiet] = "true";
        }

        if (told)
        {
            data[HealthData.Told] = HealthData.Yes;
        }

        return new BoxEvent(EventIds.New(now, Random), EventSources.System, kind, camera, EventSeverity.Warning, now, null, "Something happened.", data);
    }

    private static async Task RaiseAsync(AlertWalk walk, string source, string kind, string camera)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        await walk.HandleAsync(new EventChange(new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "The camera says so.",
            new Dictionary<string, string>()), EventPhase.Started));
    }

    /// <summary>Every notice sent, in order, by user name and channel: what a user sees, the box's own ids aside.</summary>
    private static List<string> Notices(AlertWalk walk)
    {
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        Dictionary<string, string> names = walk.Host.Services.GetRequiredService<AlertRuleStore>().List()
            .ToDictionary(rule => NotificationTriggers.ForAlertRule(rule.Id), rule => "alert_rule." + rule.Name, StringComparer.Ordinal);
        var calls = new List<(long Order, string Line)>();
        foreach ((string channel, FakeNotificationChannel fake) in new[] { ("push", walk.Push), ("email", walk.Email!) })
        {
            foreach (FakeNotificationChannel.Call call in fake.Calls)
            {
                Notice n = call.Notice;
                calls.Add((call.Sequence, $"{accounts.FindUser(call.UserId)!.Name} {channel} {names.GetValueOrDefault(n.Trigger, n.Trigger)} {n.CameraId} {n.Phase} | {n.Title} | {n.Body} | {n.Path} | {n.AtUtc:O} | image {n.Image is not null} | {n.Alert}"));
            }
        }

        // One list across the channels, in the order they were sent. A rule is named by its name: its id is the box's own. So is an
        // event's id (random on each box) in a notice's link to its preview: named by the order it was first linked, so the two boxes compare
        // and two notices of one event still name the same one.
        var events = new Dictionary<string, string>(StringComparer.Ordinal);
        return [.. calls.OrderBy(call => call.Order).Select(call => EventLink().Replace(call.Line, match =>
        {
            if (!events.TryGetValue(match.Groups[1].Value, out string? named))
            {
                named = $"event-{events.Count + 1}";
                events[match.Groups[1].Value] = named;
            }

            return "event=" + named;
        }))];
    }

    [GeneratedRegex("event=([0-9a-z]+)")]
    private static partial Regex EventLink();

    private static UserRecord User(AlertWalk walk, string name) => walk.Host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == name);

    private static void Execute(AlertWalk walk, string sql) => walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });
}
