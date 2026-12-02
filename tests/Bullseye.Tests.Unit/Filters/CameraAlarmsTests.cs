using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The camera alarms conversion (ordinary filters): the Alert column of Settings › Events and the built-in rule "Camera events ticked
/// Alert" become ordinary public filters, "Camera alarms", once, in one transaction, after the switch.
/// </summary>
public sealed class CameraAlarmsTests
{
    private const string Builtin = "r-events";

    /// <summary>A switched box with two cameras: the gate follows the global list, the yard has its own.</summary>
    private static SwitchoverBox Box(IReadOnlyList<CountedEvent>? global = null, IReadOnlyDictionary<string, IReadOnlyList<CountedEvent>>? cameras = null)
    {
        var box = new SwitchoverBox();
        box.Execute("""
            INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES
                ('gate', 'Gate', 'M', 'X', '192.0.2.1', x'00', 0), ('yard', 'Yard', 'M', 'X', '192.0.2.2', x'00', 0);
            """);
        box.CopyAsF3AndF4();
        Assert.NotNull(box.Switchover().Run());
        Set(box, new CountedLists(global, cameras ?? new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal)));
        return box;
    }

    private static void Set(SwitchoverBox box, CountedLists lists) => box.Database.Write((connection, transaction) =>
    {
        Switchover.Meta(connection, transaction, CountedLists.MetaKey, lists.ToJson());
        return 0;
    });

    private static CameraAlarmsMigration Conversion(SwitchoverBox box) => new(box.Database, box.Time, NullLogger.Instance);

    private static Filter[] Alarms(SwitchoverBox box) =>
        [.. new FilterStore(box.Database, box.Time).All().Where(filter => filter.Visibility == FilterVisibility.Public && filter.Name.StartsWith(CameraAlarmsPlan.AlarmsName, StringComparison.Ordinal)).OrderBy(filter => filter.Name, StringComparer.Ordinal)];

    private static string Conditions(Filter filter) => filter.Conditions!.ToJson();

    [Fact]
    public void The_built_in_becomes_Camera_alarms_with_the_kinds_ticked_as_explicit_conditions_and_keeps_its_id()
    {
        using SwitchoverBox box = Box();

        CameraAlarmsCopy copy = Conversion(box).Run()!;

        // The defaults: the camera's analytics (every kind) and its tamper alert; our detector's footage on a filter of its own.
        Filter alarms = Assert.Single(Alarms(box));
        Assert.Equal(Builtin, alarms.Id);
        Assert.Equal(FilterVisibility.Public, alarms.Visibility);
        Assert.Null(alarms.BuiltIn);
        Assert.DoesNotContain(alarms.Conditions!.All, condition => condition is CountedCondition or AnyOfCondition);
        Assert.Equal(
            new FilterConditions([
                new SourceCondition(Pick.Only("onvif_profile_m", "onvif_profile_t")),
                new KindCondition(Pick.Only("face", "intrusion", "line_cross", "person", "plate", "tamper", "vehicle")),
            ]).ToJson(),
            Conditions(alarms));
        Filter footage = Assert.Single(new FilterStore(box.Database, box.Time).All(), filter => filter.Name == CameraAlarmsPlan.FootageName);
        Assert.Equal(new FilterConditions([new SourceCondition(Pick.Only("server_analytics")), new KindCondition(Pick.Only("animal", "person", "vehicle"))]).ToJson(),
            Conditions(footage));
        Assert.Equal(2, copy.Filters);

        // The built-in rule is gone, and with it the lock; the old routes no longer name it.
        Assert.DoesNotContain(new AlertRuleStore(box.Database, box.Time).List(), rule => rule.Builtin is not null);
    }

    [Fact]
    public void The_conditions_pass_exactly_what_counted_on_each_camera_in_one_filter_with_a_group_per_list()
    {
        CountedEvent[] global = [new(EventSource.OnvifProfileT), new(EventSource.OnvifProfileM, "line_cross")];
        using SwitchoverBox box = Box(global, new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal) { ["yard"] = [new(EventSource.OnvifProfileT, "tamper")] });
        var lists = new CountedLists(global, new Dictionary<string, IReadOnlyList<CountedEvent>> { ["yard"] = [new(EventSource.OnvifProfileT, "tamper")] });

        Conversion(box).Run();

        // One "Camera alarms": an OR group, the global list's cameras (the yard left out) and the yard's own.
        Filter alarms = Assert.Single(Alarms(box));
        AnyOfCondition groups = Assert.IsType<AnyOfCondition>(Assert.Single(alarms.Conditions!.All));
        Assert.Equal(2, groups.Groups.Count);
        Assert.Equal(["yard"], groups.Groups[0].OfType<CameraCondition>().Single().Cameras.LeaveOut);
        Assert.Equal(["yard"], groups.Groups[1].OfType<CameraCondition>().Single().Cameras.Include);
        Assert.Empty(FilterConditions.Check(new FilterConditions([.. alarms.Conditions!.All])));
        var context = new FilterContext([], TimeZoneInfo.Utc);
        // Each source's own kinds (a camera's vendor topics are Profile T's), as events carry them.
        (string Source, string[] Kinds)[] events =
        [
            ("onvif_profile_t", ["motion", "tamper", "audio_alarm", "io_input", "vendor.RuleEngine/Thing"]),
            ("onvif_profile_m", ["person", "vehicle", "face", "plate", "line_cross", "intrusion"]),
            ("server_analytics", ["person", "vehicle", "animal"]),
        ];
        foreach (string camera in new[] { "gate", "yard", "later" })
        {
            foreach ((string source, string[] kinds) in events)
            {
                foreach (string kind in kinds)
                {
                    var e = new FilterEvent("e", camera, source, kind, DateTimeOffset.UnixEpoch, []);
                    bool passes = alarms.Passes(e, FilterReader.Admin, context);
                    bool counted = source != "server_analytics" && lists.Counts(camera, source, kind);
                    Assert.True(counted == passes, $"{camera} {source}.{kind}: counted {counted}, passes {passes}");
                }
            }
        }
    }

    [Fact]
    public void Its_subscriptions_rules_and_places_carry_over_and_the_camera_rows_system_filters_go()
    {
        using SwitchoverBox box = Box();
        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        var filters = new FilterStore(box.Database, box.Time);
        // Userb subscribed to the built-in itself (the Events page's Notify) by e-mail, and hid it from his list.
        box.Execute($"INSERT INTO subscriptions (id, user_id, filter_id, channels, level, set_by, policy, created_ms, updated_ms) VALUES ('s-userb', 'userb', '{Builtin}', '[\"email\"]', 'important', 'self', 'may_leave', 0, 0);");
        box.Execute($"UPDATE filter_places SET hidden = 1 WHERE user_id = 'userb' AND filter_id = '{Builtin}';");
        string[] rulesBefore = [.. box.FilterRules().Where(line => line.Contains($" {Builtin} ", StringComparison.Ordinal))];
        Subscription annaTamper = subscriptions.Of("usera", SystemFilters.IdOf("onvif_profile_t.tamper"))!;

        Conversion(box).Run();

        // Usera had tamper and the analytics by push (her role's defaults): one subscription to Camera alarms, as her rows were (her motion
        // row is not a kind of Camera alarms here).
        Subscription usera = subscriptions.Of("usera", Builtin)!;
        Assert.Equal(annaTamper.Channels, usera.Channels);
        Assert.Equal(annaTamper.Level, usera.Level);
        // Userb's own (by e-mail, important) joins his rows' push.
        Subscription userb = subscriptions.Of("userb", Builtin)!;
        Assert.Equal(["email", "push"], userb.Channels.Order(StringComparer.Ordinal));
        Assert.Equal(NoticeLevel.Important, userb.Level);
        Assert.True(filters.Places("userb").Single(place => place.FilterId == Builtin).Hidden);

        // The priority rule stays as it was, and a keep-footage rule joins it.
        string[] rulesAfter = [.. box.FilterRules().Where(line => line.Contains($" {Builtin} ", StringComparison.Ordinal))];
        Assert.Subset(rulesAfter.ToHashSet(), rulesBefore.ToHashSet());
        Assert.Contains(rulesAfter, line => line.Contains(" keep_footage ", StringComparison.Ordinal));

        // The camera rows' system filters went (alerts are filters now); the box's stay. Our detector's rows never had one.
        Assert.Null(filters.Find(SystemFilters.IdOf("onvif_profile_t.tamper")));
        Assert.Null(filters.Find(SystemFilters.IdOf("onvif_profile_t.motion")));
        Assert.Null(filters.Find(SystemFilters.IdOf("server_analytics.person")));
        Assert.NotNull(filters.Find(SystemFilters.IdOf(NotificationTriggers.CameraOffline)));
        Assert.DoesNotContain(subscriptions.All(), subscription => subscription.FilterId == SystemFilters.IdOf("server_analytics.person"));
    }

    [Fact]
    public void A_subscription_that_follows_its_level_is_copied_as_an_override_with_the_channels_it_went_by()
    {
        using SwitchoverBox box = Box();
        // Usera's camera rows follow her level (a following subscription stores no channels), and her normal level is
        // e-mail only: they went by e-mail.
        box.Execute("UPDATE subscriptions SET follows_level = 1, channels = '[]' WHERE user_id = 'usera';");
        new DeliverySettingsStore(box.Database, box.Time).Save("usera", DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Normal] = new HashSet<string> { "push" } },
        });

        Conversion(box).Run();

        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        Subscription usera = subscriptions.Of("usera", Builtin)!;
        Assert.False(usera.FollowsLevel);
        Assert.Equal(["email"], usera.Channels);
        Assert.DoesNotContain(subscriptions.All(), subscription => subscription.FilterId == Builtin && subscription.FollowsLevel);
    }

    [Fact]
    public void A_following_subscription_copied_as_an_override_keeps_a_channel_the_box_registered_later()
    {
        using SwitchoverBox box = Box();
        box.Execute("UPDATE subscriptions SET follows_level = 1, channels = '[]' WHERE user_id = 'usera';");

        // The box sends by a third channel (the native app, say); Usera's level has every channel on.
        new CameraAlarmsMigration(box.Database, box.Time, NullLogger.Instance, channels: ["push", "email", "app"]).Run();

        Subscription usera = new SubscriptionStore(box.Database, box.Time).Of("usera", Builtin)!;
        Assert.False(usera.FollowsLevel);
        Assert.Equal(["app", "email", "push"], usera.Channels.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_users_channels_that_differed_by_kind_become_their_own_private_filters_named_by_kind()
    {
        using SwitchoverBox box = Box();
        // Userb e-mails tamper too; his other rows push. Camera alarms carries what every kind had for him (push); tamper's e-mail is his own
        // private filter, "Camera alarms, tamper", seen by no one else. Usera, all push, has Camera alarms alone.
        box.Execute($"UPDATE subscriptions SET channels = '[\"email\",\"push\"]' WHERE user_id = 'userb' AND filter_id = '{SystemFilters.IdOf("onvif_profile_t.tamper")}';");

        Conversion(box).Run();

        var filters = new FilterStore(box.Database, box.Time);
        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        Filter alarms = Assert.Single(Alarms(box), filter => filter.Visibility == FilterVisibility.Public);
        Assert.Equal(["push"], subscriptions.Of("userb", alarms.Id)!.Channels);
        Filter tamper = Assert.Single(filters.All(), filter => filter.OwnerUserId == "userb");
        Assert.Equal("Camera alarms, tamper", tamper.Name);
        Assert.Equal(FilterVisibility.Private, tamper.Visibility);
        Assert.Equal(new FilterConditions([new SourceCondition(Pick.Only("onvif_profile_t")), new KindCondition(Pick.Only("tamper"))]).ToJson(), Conditions(tamper));
        Assert.Equal(["email", "push"], subscriptions.Of("userb", tamper.Id)!.Channels);
        Assert.Equal(["push"], subscriptions.Of("usera", alarms.Id)!.Channels);
        Assert.DoesNotContain(filters.All(), filter => filter.OwnerUserId == "usera");
    }

    [Fact]
    public void A_user_who_had_a_kinds_row_off_has_no_Camera_alarms_subscription_and_a_private_filter_of_the_rest()
    {
        using SwitchoverBox box = Box();
        box.Execute($"DELETE FROM subscriptions WHERE user_id = 'usera' AND filter_id = '{SystemFilters.IdOf("onvif_profile_m.line_cross")}';");

        Conversion(box).Run();

        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        Assert.Null(subscriptions.Of("usera", Builtin));
        Filter rest = Assert.Single(new FilterStore(box.Database, box.Time).All(), filter => filter.OwnerUserId == "usera");
        Assert.Equal("Camera alarms, except line crossing", rest.Name);
        Assert.Equal(["push"], subscriptions.Of("usera", rest.Id)!.Channels);
    }

    [Fact]
    public void Past_the_limits_each_list_is_a_filter_named_by_its_cameras_never_numbered()
    {
        // Twelve cameras, each with a list of its own: three conditions a list, past the 32 one filter holds.
        string[] ids = [.. Enumerable.Range(1, 12).Select(n => $"cam{n:00}")];
        var own = new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal);
        string[] kinds = ["motion", "tamper", "audio_alarm", "io_input"];
        for (int n = 0; n < ids.Length; n++)
        {
            own[ids[n]] = [new(EventSource.OnvifProfileT, kinds[n % 4]), new(EventSource.OnvifProfileM, n < 4 ? "person" : n < 8 ? "vehicle" : "face")];
        }

        using SwitchoverBox box = Box(null, own);
        box.Execute(string.Join(" ", ids.Select(id => $"INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ('{id}', 'Camera {id[3..]}', 'M', 'X', '192.0.2.9', x'00', 0);")));

        Conversion(box).Run();

        // The cameras that follow the global list keep "Camera alarms" (the built-in's id); each own list is named by its camera.
        string[] names = [.. Alarms(box).Select(filter => filter.Name)];
        Assert.Equal(13, names.Length);
        Assert.Single(names, name => name == CameraAlarmsPlan.AlarmsName);
        Assert.Equal(12, names.Count(name => name.StartsWith("Camera alarms, Camera ", StringComparison.Ordinal)));
        Assert.DoesNotContain(names, name => name.Contains('(', StringComparison.Ordinal));
    }

    [Fact]
    public void Our_detectors_kept_footage_is_in_an_administrators_list_and_hidden_from_everyone_else_those_made_later_too()
    {
        using SwitchoverBox box = Box();
        Conversion(box).Run();
        var filters = new FilterStore(box.Database, box.Time);
        string footage = filters.All().Single(filter => filter.Name == CameraAlarmsPlan.FootageName).Id;

        Assert.False(filters.Places("ada").Single(place => place.FilterId == footage).Hidden);
        Assert.True(filters.Places("usera").Single(place => place.FilterId == footage).Hidden);

        box.Execute("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('vic', 'vic', 'vic', 'x', 'viewer', 9);");
        box.Database.Write((connection, transaction) =>
        {
            CameraAlarmsMigration.PlaceFootageFor(connection, transaction, "vic", admin: false);
            return 0;
        });
        Assert.True(filters.Places("vic").Single(place => place.FilterId == footage).Hidden);
    }

    [Fact]
    public void A_filter_that_still_held_the_retired_counted_condition_has_the_kinds_written_out()
    {
        using SwitchoverBox box = Box();
        var copy = new Filter("copy", "My camera events", "usera", FilterVisibility.Private, null,
            new FilterConditions([new CameraCondition(Pick.Only("gate")), new CountedCondition()]), 1, "usera", SwitchoverBox.Now, SwitchoverBox.Now);
        box.Database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, copy);
            return 0;
        });

        CameraAlarmsCopy made = Conversion(box).Run()!;

        Filter written = new FilterStore(box.Database, box.Time).Find("copy")!;
        Assert.Equal(1, made.Rewritten);
        Assert.Equal(
            new FilterConditions([
                new CameraCondition(Pick.Only("gate")),
                new SourceCondition(Pick.Only("onvif_profile_m", "onvif_profile_t")),
                new KindCondition(Pick.Only("face", "intrusion", "line_cross", "person", "plate", "tamper", "vehicle")),
            ]).ToJson(),
            written.Conditions!.ToJson());
        Assert.Equal(2, written.Revision);
    }

    [Fact]
    public void The_counted_condition_is_refused_in_a_filter_made_or_changed_and_still_read_from_a_stored_one()
    {
        var held = new FilterConditions([new CountedCondition()]);
        Assert.Equal("conditions[0]", Assert.Single(FilterConditions.Check(held)).Path);
        Assert.IsType<CountedCondition>(Assert.Single(FilterConditions.FromJson(held.ToJson())!.All));
    }

    [Fact]
    public void A_user_made_later_is_given_Camera_alarms_by_push_as_their_rows_would_have()
    {
        using SwitchoverBox box = Box();
        Conversion(box).Run();

        box.Database.Write((connection, transaction) =>
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('vic', 'vic', 'vic', 'x', 'viewer', 9);";
            command.ExecuteNonQuery();
            SubscriptionStore.JoinEveryone(connection, transaction, "vic", box.Time.GetUtcNow());
            return 0;
        });

        Assert.Equal(["push"], new SubscriptionStore(box.Database, box.Time).Of("vic", Builtin)!.Channels);
    }

    [Fact]
    public void The_conversion_runs_once_and_one_that_fails_midway_leaves_nothing_half_done()
    {
        using SwitchoverBox box = Box();
        string before = Snapshot(box);
        long stamp = box.Stamp();

        Assert.ThrowsAny<InvalidOperationException>(() => Conversion(box).Run(step => throw new InvalidOperationException(step)));
        Assert.Equal(before, Snapshot(box));
        Assert.Equal(stamp, box.Stamp());
        Assert.Null(box.Meta(CameraAlarmsMigration.DoneKey));

        Assert.ThrowsAny<InvalidOperationException>(() => Conversion(box).Run(step => _ = step == "written" ? throw new InvalidOperationException(step) : 0));
        Assert.Equal(before, Snapshot(box));

        Assert.NotNull(Conversion(box).Run());
        string after = Snapshot(box);
        Assert.NotEqual(before, after);
        Assert.Null(Conversion(box).Run());
        Assert.Equal(after, Snapshot(box));
        Assert.NotNull(box.Meta(CameraAlarmsMigration.DoneKey));
    }

    [Fact]
    public async Task As_a_hosted_step_a_failure_never_stops_the_host_and_before_the_switch_it_waits()
    {
        using var unswitched = new SwitchoverBox();
        Assert.Null(Conversion(unswitched).Run());

        using SwitchoverBox box = Box();
        box.Execute("DROP TABLE rule_mutes;");
        await Conversion(box).StartAsync(CancellationToken.None);
        Assert.Null(box.Meta(CameraAlarmsMigration.DoneKey));
    }

    [Fact]
    public void After_the_urgency_migration_each_copy_goes_at_the_level_its_rows_went_at_under_Camera_alarms_own_urgency()
    {
        using SwitchoverBox box = Box();
        var subscriptions = new SubscriptionStore(box.Database, box.Time);
        // A project decision ran first: Usera's tamper row (a system filter, normal) went at important, a nudge of +1; the built-in is critical.
        Assert.NotNull(new Bullseye.Control.Host.Notifications.UrgencyMigration(box.Database, NullLogger.Instance, afterCameraAlarms: false).Run());
        string tamper = subscriptions.Of("usera", SystemFilters.IdOf("onvif_profile_t.tamper"))!.Id;
        box.Execute($"UPDATE subscriptions SET nudge = 1, nudge_kept = 1 WHERE id = '{tamper}';");
        box.Execute($$"""UPDATE filter_rules SET params = '{"version":1,"level":"critical"}' WHERE filter_id = '{{Builtin}}' AND kind = 'urgency';""");

        Conversion(box).Run();

        // Her Camera alarms subscription goes at important still: its nudge is worked out again against Camera alarms (critical), kept, so a
        // quieter one does not gain the guarantee either.
        IReadOnlyList<FilterRule> rules = new FilterRuleStore(box.Database, box.Time).All();
        Subscription usera = Urgencies.Effective(subscriptions.Of("usera", Builtin)!, FilterRuleReader.UrgencyOf(rules, Builtin));
        Assert.Equal((NoticeLevel.Important, -1, true, false), (usera.Level, usera.Nudge, usera.NudgeKept, usera.Guaranteed));
    }

    [Fact]
    public void A_pause_on_a_row_carries_over_to_Camera_alarms()
    {
        using SwitchoverBox box = Box();
        long until = SwitchoverBox.Now.AddHours(2).ToUnixTimeMilliseconds();
        box.Execute($"UPDATE subscriptions SET paused_until_ms = {until} WHERE user_id = 'usera' AND filter_id IN ({string.Join(", ", NotificationTriggers.All.Where(CameraAlarmsMigration.IsCameraOwn).Select(trigger => $"'{SystemFilters.IdOf(trigger)}'"))});");

        Conversion(box).Run();

        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(until), new SubscriptionStore(box.Database, box.Time).Of("usera", Builtin)!.PausedUntil);
    }

    [Fact]
    public void A_built_in_rule_that_was_off_carries_no_subscription_as_it_sent_nothing()
    {
        using SwitchoverBox box = Box();
        box.Execute($"UPDATE alert_rules SET enabled = 0 WHERE id = '{Builtin}';");

        CameraAlarmsCopy copy = Conversion(box).Run()!;

        Assert.DoesNotContain(new SubscriptionStore(box.Database, box.Time).All(), subscription => subscription.FilterId == Builtin);
        Assert.True(copy.Dropped > 0);
    }

    [Fact]
    public void A_stored_list_is_taken_once_from_the_settings_and_a_save_before_the_conversion_cannot_lose_it()
    {
        using var box = new SwitchoverBox();
        box.Execute("""INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"events.counted":[{"source":"onvif_profile_t","kind":"motion"}]}', 0), ('camera:yard', '{"events.counted":[]}', 0);""");
        using var meter = new System.Diagnostics.Metrics.Meter("test");
        var settings = new SettingsStore(box.Database, box.Time, meter);

        // A save rewrites the layer without the retired key; what it held was taken first.
        Assert.True(settings.SaveGlobal(new SettingsLayer { RetentionTotalDays = 20 }).IsSaved);

        CountedLists taken = settings.CountedBefore;
        Assert.Equal([new CountedEvent(EventSource.OnvifProfileT, "motion")], taken.GlobalList);
        Assert.Empty(taken.For("yard"));
        Assert.DoesNotContain("events.counted", (string)box.Scalar("SELECT json FROM settings WHERE scope = 'global';")!, StringComparison.Ordinal);
    }

    private static string Snapshot(SwitchoverBox box) => string.Join(Environment.NewLine,
    [
        .. box.Subscriptions(), .. box.FilterRules(),
        .. new FilterStore(box.Database, box.Time).All().Select(filter => $"{filter.Id} {filter.Name} {filter.Revision} {filter.Conditions?.ToJson()}").Order(StringComparer.Ordinal),
        .. new AlertRuleStore(box.Database, box.Time).List().Select(rule => rule.Id),
    ]);
}
