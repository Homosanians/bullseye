using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Control;

public sealed class NotificationRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private static BoxEvent Event(string kind, string? camera, DateTimeOffset? end = null) => new(
        "0000000000000000000000000001",
        EventSources.System,
        kind,
        camera,
        EventSeverity.Warning,
        Start,
        end,
        "A message.",
        new Dictionary<string, string>());

    [Fact]
    public void The_defaults_are_the_plans_for_admins_and_for_everyone_else()
    {
        // Admins: offline by push and e-mail, back online by push, the recorder and storage by push and e-mail.
        IReadOnlyList<RuleSetting> admin = NotificationRules.Defaults(isAdmin: true);
        Assert.Equal(NotificationTriggers.All, admin.Select(rule => rule.Trigger));
        Assert.Equal(new RuleSetting("camera_offline", true, true), admin[0]);
        Assert.Equal(new RuleSetting("camera_online", true, false), admin[1]);
        Assert.Equal(new RuleSetting("recorder_unreachable", true, true), admin[2]);
        Assert.Equal(new RuleSetting("storage_problem", true, true), admin[4]);

        // Everyone else: a camera offline by push, and the camera-event rows.
        IReadOnlyList<RuleSetting> user = NotificationRules.Defaults(isAdmin: false);
        Assert.Equal(NotificationTriggers.All, user.Select(rule => rule.Trigger));
        Assert.Equal(new RuleSetting("camera_offline", true, false), user[0]);
        Assert.Equal(
            CameraEventPushDefaults.Order(StringComparer.Ordinal),
            user.Skip(1).Where(rule => rule.Push || rule.Email).Select(rule => rule.Trigger).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_admin_is_pushed_only_what_lost_or_risks_footage_and_hears_of_a_camera_back_only_from_offline()
    {
        Dictionary<string, RuleSetting> admin = NotificationRules.Defaults(isAdmin: true).ToDictionary(rule => rule.Trigger, StringComparer.Ordinal);

        // Nothing lost while the sub stream is recorded: in Events and the health panel, not a push.
        Assert.False(admin[NotificationTriggers.RecordingDegraded].Push);

        // A camera's recovery is not pushed, but a camera back from offline and cameras back together are.
        foreach (string recovery in (string[])[NotificationTriggers.CameraStreamDownEnded, NotificationTriggers.CameraStreamFlappingEnded,
            NotificationTriggers.RecordingDegradedEnded, NotificationTriggers.RecordingGapsEnded])
        {
            Assert.False(admin[recovery].Push, recovery);
        }

        Assert.True(admin[NotificationTriggers.CameraOnline].Push);
        Assert.True(admin[NotificationTriggers.CamerasDownTogetherEnded].Push);

        // What loses or risks footage still is.
        foreach (string loss in (string[])[NotificationTriggers.CameraOffline, NotificationTriggers.CameraStreamDown, NotificationTriggers.CameraStreamFlapping,
            NotificationTriggers.RecordingGaps, NotificationTriggers.CamerasDownTogether])
        {
            Assert.True(admin[loss].Push, loss);
        }
    }

    private static BoxEvent CameraEvent(string source, string kind, string? camera = "gate") => Event(kind, camera) with { Source = source, Severity = EventSeverity.Info };

    [Fact]
    public void An_offline_camera_set_to_record_nothing_or_deleted_is_not_told_as_back()
    {
        BoxEvent offline = Event(SystemEventKinds.CameraOffline, "gate") with { EndUtc = Start.AddMinutes(9), Data = new Dictionary<string, string> { [HealthData.Told] = "true" } };
        BoxEvent quiet = offline with { Data = new Dictionary<string, string>(offline.Data) { [HealthData.EndedBecause] = HealthData.NotExpected } };

        Assert.Equal(NotificationTriggers.CameraOnline, NotificationRules.TriggerOf(new EventChange(offline, EventPhase.Ended)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(quiet, EventPhase.Ended)));
    }

    private static BoxEvent Health(string kind, params (string Key, string Value)[] data) =>
        Event(kind, "gate") with { Data = data.ToDictionary(item => item.Key, item => item.Value) };

    private static EventChange Told(BoxEvent e) => new(e, EventPhase.Updated) { NewFacts = [HealthData.Told] };

    [Fact]
    public void StartedTellsNothing()
    {
        foreach (string kind in new[] { SystemEventKinds.CameraOffline, SystemEventKinds.CameraStreamDown, SystemEventKinds.CameraStreamFlapping, SystemEventKinds.RecordingDegraded, SystemEventKinds.RecordingGaps })
        {
            Assert.Null(NotificationRules.TriggerOf(new EventChange(Health(kind, (HealthData.Count, "1")), EventPhase.Started)));
        }
    }

    [Fact]
    public void ToldUpdateTellsOffline()
    {
        Assert.Equal(NotificationTriggers.CameraOffline, NotificationRules.TriggerOf(Told(Health(SystemEventKinds.CameraOffline, (HealthData.Told, "true")))));
        Assert.Equal(NotificationTriggers.CameraStreamDown, NotificationRules.TriggerOf(Told(Health(SystemEventKinds.CameraStreamDown, (HealthData.Told, "true")))));
        Assert.Equal(NotificationTriggers.CameraStreamFlapping, NotificationRules.TriggerOf(Told(Health(SystemEventKinds.CameraStreamFlapping, (HealthData.Told, "true")))));
        Assert.Equal(NotificationTriggers.RecordingDegraded, NotificationRules.TriggerOf(Told(Health(SystemEventKinds.RecordingDegraded, (HealthData.Told, "true")))));
        Assert.Equal(NotificationTriggers.RecordingGaps, NotificationRules.TriggerOf(Told(Health(SystemEventKinds.RecordingGaps, (HealthData.Told, "true")))));

        // A count update brings no told: nothing.
        BoxEvent told = Health(SystemEventKinds.CameraOffline, (HealthData.Told, "true"), (HealthData.Count, "2"));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(told, EventPhase.Updated) { NewFacts = [HealthData.Count] }));
    }

    [Fact]
    public void GroupMemberToldNothing()
    {
        BoxEvent member = Health(SystemEventKinds.CameraOffline, (HealthData.Told, "true"), (HealthData.Group, "g1"));
        Assert.Null(NotificationRules.TriggerOf(Told(member)));

        // Still down when its group ended: told on its own from then, the group kept.
        BoxEvent straggler = Health(SystemEventKinds.CameraOffline, (HealthData.Told, HealthData.AfterGroup), (HealthData.Group, "g1"));
        Assert.Equal(NotificationTriggers.CameraOffline, NotificationRules.TriggerOf(Told(straggler)));
    }

    [Fact]
    public void EndWithoutToldTellsNothing()
    {
        BoxEvent ended = Health(SystemEventKinds.CameraOffline, (HealthData.Count, "1")) with { EndUtc = Start.AddMinutes(9) };
        Assert.Null(NotificationRules.TriggerOf(new EventChange(ended, EventPhase.Ended)));
        BoxEvent grouped = Health(SystemEventKinds.RecordingDegraded, (HealthData.Group, "g1")) with { EndUtc = Start.AddMinutes(9) };
        Assert.Null(NotificationRules.TriggerOf(new EventChange(grouped, EventPhase.Ended)));
    }

    [Fact]
    public void SupersededEndTellsNothing()
    {
        BoxEvent superseded = Health(SystemEventKinds.RecordingDegraded, (HealthData.Told, "true"), (HealthData.EndedBecause, HealthData.Superseded)) with { EndUtc = Start.AddMinutes(9) };
        Assert.Null(NotificationRules.TriggerOf(new EventChange(superseded, EventPhase.Ended)));
    }

    [Fact]
    public void RecoveryPerKind()
    {
        (string Kind, string Recovery)[] pairs =
        [
            (SystemEventKinds.CameraOffline, NotificationTriggers.CameraOnline),
            (SystemEventKinds.CameraStreamDown, NotificationTriggers.CameraStreamDownEnded),
            (SystemEventKinds.CameraStreamFlapping, NotificationTriggers.CameraStreamFlappingEnded),
            (SystemEventKinds.RecordingDegraded, NotificationTriggers.RecordingDegradedEnded),
            (SystemEventKinds.RecordingGaps, NotificationTriggers.RecordingGapsEnded),
        ];
        foreach ((string kind, string recovery) in pairs)
        {
            BoxEvent ended = Health(kind, (HealthData.Told, "true")) with { EndUtc = Start.AddMinutes(9) };
            Assert.Equal(recovery, NotificationRules.TriggerOf(new EventChange(ended, EventPhase.Ended)));
        }
    }

    [Fact]
    public void LegacyOfflineNotToldAgain()
    {
        BoxEvent legacy = Health(SystemEventKinds.CameraOffline, (HealthData.Told, HealthData.Before), (HealthData.Count, "1"));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(legacy, EventPhase.Updated) { NewFacts = [HealthData.Count] }));
        Assert.Null(NotificationRules.TriggerOf(Told(legacy)));
        Assert.Equal(NotificationTriggers.CameraOnline, NotificationRules.TriggerOf(new EventChange(legacy with { EndUtc = Start.AddMinutes(9) }, EventPhase.Ended)));
    }

    [Fact]
    public void CamerasDownTogetherTellsAtStartAndEnd()
    {
        BoxEvent group = Event(SystemEventKinds.CamerasDownTogether, null) with { Data = new Dictionary<string, string> { [HealthData.Members] = "a,b" } };
        Assert.Equal(NotificationTriggers.CamerasDownTogether, NotificationRules.TriggerOf(new EventChange(group, EventPhase.Started)));
        Assert.Equal(NotificationTriggers.CamerasDownTogetherEnded, NotificationRules.TriggerOf(new EventChange(group with { EndUtc = Start.AddMinutes(3) }, EventPhase.Ended)));
        Assert.Equal("system", NotificationTriggers.GroupOf(NotificationTriggers.CamerasDownTogether));
        Assert.Equal("cameras", NotificationTriggers.GroupOf(NotificationTriggers.RecordingDegraded));
        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.CamerasDownTogether, null));
        Assert.False(NotificationRules.MayReceive(User.Viewer("v", CameraScope.All), NotificationTriggers.CamerasDownTogether, null));
        Assert.False(NotificationRules.IsListedFor(isAdmin: false, NotificationTriggers.CamerasDownTogetherEnded));
        Assert.True(NotificationRules.MayReceive(User.Viewer("v", CameraScope.NoneExcept("gate")), NotificationTriggers.RecordingDegraded, "gate"));
        Assert.False(NotificationRules.MayReceive(User.Viewer("v", CameraScope.NoneExcept("yard")), NotificationTriggers.RecordingDegraded, "gate"));
    }

    private static readonly string[] NewHealthTriggers =
    [
        "camera_stream_down", "camera_stream_down_ended", "camera_stream_flapping", "camera_stream_flapping_ended",
        "recording_degraded", "recording_degraded_ended", "recording_gaps", "recording_gaps_ended",
        "cameras_down_together", "cameras_down_together_ended",
    ];

    [Fact]
    public void ViewerDefaultsAreOff()
    {
        IReadOnlyList<RuleSetting> viewer = NotificationRules.Defaults(isAdmin: false);
        Assert.All(NewHealthTriggers, trigger => Assert.Equal(new RuleSetting(trigger, false, false), viewer.Single(rule => rule.Trigger == trigger)));

        // Viewers keep the offline push they always had.
        Assert.Equal(new RuleSetting("camera_offline", true, false), viewer.Single(rule => rule.Trigger == "camera_offline"));
    }

    [Fact]
    public void AdminErrorsMail()
    {
        IReadOnlyList<RuleSetting> admin = NotificationRules.Defaults(isAdmin: true);
        RuleSetting Row(string trigger) => admin.Single(rule => rule.Trigger == trigger);
        Assert.Equal(new RuleSetting("camera_stream_down", true, true), Row("camera_stream_down"));
        Assert.Equal(new RuleSetting("cameras_down_together", true, true), Row("cameras_down_together"));
        Assert.Equal(new RuleSetting("recording_degraded", false, false), Row("recording_degraded"));
        Assert.Equal(new RuleSetting("camera_stream_flapping", true, false), Row("camera_stream_flapping"));
        Assert.Equal(new RuleSetting("recording_degraded_ended", false, false), Row("recording_degraded_ended"));
        Assert.Equal(new RuleSetting("cameras_down_together_ended", true, false), Row("cameras_down_together_ended"));
    }

    [Fact]
    public void EveryTriggerHasConditions()
    {
        foreach (string trigger in SystemFilters.Triggers)
        {
            Assert.NotNull(SystemFilters.ConditionsOf(trigger));
        }

        Assert.All(NewHealthTriggers, trigger => Assert.Contains(trigger, SystemFilters.Triggers));
        Assert.All(NewHealthTriggers, trigger => Assert.NotEqual(trigger, SystemFilters.NameOf(trigger)));
    }

    private static readonly string[] CameraEventPushDefaults =
    [
        "onvif_profile_t.tamper",
        "onvif_profile_m.person",
        "onvif_profile_m.vehicle",
        "onvif_profile_m.face",
        "onvif_profile_m.plate",
        "onvif_profile_m.line_cross",
        "onvif_profile_m.intrusion",
        "server_analytics.person",
        "server_analytics.vehicle",
        "server_analytics.animal",
    ];

    [Fact]
    public void The_camera_event_defaults_are_push_for_tamper_and_every_profile_m_kind_and_off_for_the_rest()
    {
        foreach (bool isAdmin in new[] { true, false })
        {
            RuleSetting[] events = [.. NotificationRules.Defaults(isAdmin).Where(rule => NotificationTriggers.IsCameraEvent(rule.Trigger))];
            Assert.Equal(13, events.Length);
            Assert.Equal(CameraEventPushDefaults.Order(StringComparer.Ordinal), events.Where(rule => rule.Push).Select(rule => rule.Trigger).Order(StringComparer.Ordinal));
            Assert.All(events, rule => Assert.False(rule.Email));
        }
    }

    [Fact]
    public void The_matrix_lists_the_box_then_profile_t_then_profile_m_in_the_documented_order()
    {
        Assert.Equal(
            [
                "camera_offline", "camera_online", "recorder_unreachable", "bullseye_offline", "storage_problem",
                "camera_stream_down", "camera_stream_down_ended", "camera_stream_flapping", "camera_stream_flapping_ended",
                "recording_degraded", "recording_degraded_ended", "recording_gaps", "recording_gaps_ended",
                "cameras_down_together", "cameras_down_together_ended", "mode_changed", "update_ended", "access_token_expiring",
                "onvif_profile_t.motion", "onvif_profile_t.tamper", "onvif_profile_t.audio_alarm", "onvif_profile_t.io_input",
                "onvif_profile_m.person", "onvif_profile_m.vehicle", "onvif_profile_m.face", "onvif_profile_m.plate", "onvif_profile_m.line_cross", "onvif_profile_m.intrusion",
                "server_analytics.person", "server_analytics.vehicle", "server_analytics.animal",
            ],
            NotificationTriggers.All);
        Assert.Equal("server_analytics", NotificationTriggers.GroupOf("server_analytics.person"));
        Assert.Equal("onvif_profile_t", NotificationTriggers.GroupOf("onvif_profile_t.motion"));
        Assert.Equal("onvif_profile_m", NotificationTriggers.GroupOf("onvif_profile_m.person"));
        Assert.Equal("cameras", NotificationTriggers.GroupOf("camera_offline"));
        Assert.Equal("system", NotificationTriggers.GroupOf("storage_problem"));
    }

    [Fact]
    public void Mode_changed_is_a_row_for_everyone_off_by_default_told_at_its_start()
    {
        foreach (bool isAdmin in new[] { true, false })
        {
            Assert.Equal(new RuleSetting("mode_changed", false, false), NotificationRules.Defaults(isAdmin).Single(rule => rule.Trigger == "mode_changed"));
            Assert.True(NotificationRules.IsListedFor(isAdmin, "mode_changed"));
        }

        var change = new BoxEvent("e1", EventSources.System, SystemEventKinds.ModeChanged, null, EventSeverity.Info, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "Away, by the schedule.", new Dictionary<string, string>());
        Assert.Equal("mode_changed", NotificationRules.TriggerOf(new EventChange(change, EventPhase.Started)));
        Assert.Equal("system", NotificationTriggers.GroupOf("mode_changed"));
    }

    // Admins are told every automatic update outcome (installed, rolled back, failed), by push and e-mail; nobody else
    // has the row or receives it.
    [Fact]
    public void An_automatic_update_outcome_is_an_admins_row_on_by_default_told_at_its_start()
    {
        Assert.Equal(new RuleSetting("update_ended", true, true), NotificationRules.Defaults(isAdmin: true).Single(rule => rule.Trigger == "update_ended"));
        Assert.Equal(new RuleSetting("update_ended", false, false), NotificationRules.Defaults(isAdmin: false).Single(rule => rule.Trigger == "update_ended"));
        Assert.True(NotificationRules.IsListedFor(true, "update_ended"));
        Assert.False(NotificationRules.IsListedFor(false, "update_ended"));
        Assert.True(NotificationRules.MayReceive(new User("a", Role.Admin, CameraScope.All, CameraScope.All), "update_ended", null));
        Assert.False(NotificationRules.MayReceive(new User("v", Role.Viewer, CameraScope.All, CameraScope.None), "update_ended", null));

        var change = new BoxEvent("e1", EventSources.System, SystemEventKinds.UpdateEnded, null, EventSeverity.Warning, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "The automatic update to Bullseye 0.3.0 was rolled back.", new Dictionary<string, string>());
        Assert.Equal("update_ended", NotificationRules.TriggerOf(new EventChange(change, EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(change, EventPhase.Ended)));
        Assert.Equal("system", NotificationTriggers.GroupOf("update_ended"));
    }

    // A quiet matter for admins alone: a push at the start, no e-mail, and nothing as it ends.
    [Fact]
    public void An_access_token_about_to_expire_is_an_admins_row_by_push_told_at_its_start()
    {
        const string Trigger = NotificationTriggers.AccessTokenExpiring;
        Assert.Equal(new RuleSetting(Trigger, true, false), NotificationRules.Defaults(isAdmin: true).Single(rule => rule.Trigger == Trigger));
        Assert.Equal(new RuleSetting(Trigger, false, false), NotificationRules.Defaults(isAdmin: false).Single(rule => rule.Trigger == Trigger));
        Assert.True(NotificationRules.IsListedFor(true, Trigger));
        Assert.False(NotificationRules.IsListedFor(false, Trigger));
        Assert.True(NotificationRules.MayReceive(User.Admin("a"), Trigger, null));
        Assert.False(NotificationRules.MayReceive(new User("v", Role.Viewer, CameraScope.All, CameraScope.None), Trigger, null));

        var warning = new BoxEvent("e1", EventSources.System, SystemEventKinds.AccessTokenExpiring, null, EventSeverity.Info, DateTimeOffset.UnixEpoch, null, "The access token Dashboard stops working on 1 January 1970.", new Dictionary<string, string>());
        Assert.Equal(Trigger, NotificationRules.TriggerOf(new EventChange(warning, EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(warning, EventPhase.Updated)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(warning, EventPhase.Ended)));
        Assert.Equal("system", NotificationTriggers.GroupOf(Trigger));
        Assert.Equal("Access token expiring", SystemFilters.NameOf(Trigger));
        IReadOnlyList<FilterCondition> shown = SystemFilters.ConditionsOf(Trigger).All;
        Assert.Equal("system", Assert.Single(shown.OfType<SourceCondition>().Single().Sources.Include));
        Assert.Equal(Trigger, Assert.Single(shown.OfType<KindCondition>().Single().Kinds.Include));
    }

    [Fact]
    public void Plain_motion_is_a_row_and_it_is_off_by_default()
    {
        foreach (bool isAdmin in new[] { true, false })
        {
            RuleSetting motion = NotificationRules.Defaults(isAdmin).Single(rule => rule.Trigger == "onvif_profile_t.motion");
            Assert.Equal(new RuleSetting("onvif_profile_t.motion", false, false), motion);
        }

        Assert.Equal("onvif_profile_t.motion", NotificationRules.TriggerOf(new EventChange(CameraEvent("onvif_profile_t", "motion"), EventPhase.Started)));
    }

    [Fact]
    public void A_person_from_onvif_profile_m_and_a_person_from_any_other_source_are_never_the_same_trigger()
    {
        Assert.Equal("onvif_profile_m.person", NotificationTriggers.ForCameraEvent("onvif_profile_m", "person"));
        Assert.Null(NotificationTriggers.ForCameraEvent("onvif_profile_t", "person"));
        Assert.Null(NotificationTriggers.ForCameraEvent("made_up_source", "person"));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(CameraEvent("made_up_source", "person"), EventPhase.Started)));
    }

    [Fact]
    public void A_vendor_kind_has_no_trigger()
    {
        Assert.Null(NotificationTriggers.ForCameraEvent("onvif_profile_t", "vendor.RuleEngine/CellMotion"));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(CameraEvent("onvif_profile_t", "vendor.RuleEngine/CellMotion"), EventPhase.Started)));
        Assert.DoesNotContain(NotificationTriggers.All, trigger => trigger.Contains("vendor", StringComparison.Ordinal));
    }

    [Fact]
    public void A_camera_event_trigger_reaches_only_users_who_may_watch_the_camera()
    {
        var gateOnly = User.Viewer("a", CameraScope.NoneExcept("gate"));
        var yardOnly = User.Viewer("b", CameraScope.NoneExcept("yard"));
        var withoutLive = User.Viewer("c", CameraScope.All) with { Permissions = Permissions.None };

        Assert.True(NotificationTriggers.IsAboutACamera("onvif_profile_m.person"));
        Assert.True(NotificationRules.MayReceive(gateOnly, "onvif_profile_m.person", "gate"));
        Assert.False(NotificationRules.MayReceive(yardOnly, "onvif_profile_m.person", "gate"));
        Assert.False(NotificationRules.MayReceive(withoutLive, "onvif_profile_t.tamper", "gate"));
        Assert.False(NotificationRules.MayReceive(gateOnly, "onvif_profile_m.person", null));
        Assert.True(NotificationRules.IsListedFor(isAdmin: false, "onvif_profile_t.motion"));
    }

    [Fact]
    public void Only_the_start_of_a_camera_event_is_a_trigger()
    {
        BoxEvent person = CameraEvent("onvif_profile_m", "person");

        Assert.Equal("onvif_profile_m.person", NotificationRules.TriggerOf(new EventChange(person, EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(person, EventPhase.Updated)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(person with { EndUtc = Start.AddSeconds(9) }, EventPhase.Ended)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(CameraEvent("onvif_profile_m", "person", camera: null), EventPhase.Started)));
    }

    [Fact]
    public void A_server_analytics_event_with_only_a_zone_alert_is_never_a_trigger()
    {
        // Every alert of today names its rule (alert_rule.<id>); an old event with only its zone's alert is read, never told.
        BoxEvent person = CameraEvent("server_analytics", "person");
        BoxEvent alerted = person with { Data = new Dictionary<string, string> { ["alert"] = "z1", ["alertAt"] = Start.ToString("O") } };
        string[] brought = ["alert", "alertAt"];

        Assert.Null(NotificationRules.TriggerOf(new EventChange(person, EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(person, EventPhase.Updated)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(alerted, EventPhase.Updated) { NewFacts = brought }));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(alerted with { EndUtc = Start.AddSeconds(9) }, EventPhase.Ended) { NewFacts = brought }));
    }

    [Fact]
    public void The_system_filters_leave_out_the_detector_rows_that_never_fire()
    {
        Assert.DoesNotContain(SystemFilters.Triggers, trigger => trigger.StartsWith("server_analytics.", StringComparison.Ordinal));
        Assert.Contains("onvif_profile_m.person", SystemFilters.Triggers);
        Assert.Contains(NotificationTriggers.CameraOffline, SystemFilters.Triggers);
        Assert.True(SystemFilters.IsRetired("system:server_analytics.person"));
        Assert.False(SystemFilters.IsRetired("system:onvif_profile_m.person"));
        Assert.False(SystemFilters.IsRetired(null));
    }

    [Fact]
    public void A_later_update_of_an_alerted_event_that_brings_no_new_alert_is_no_trigger()
    {
        BoxEvent alerted = CameraEvent("server_analytics", "person") with { Data = new Dictionary<string, string> { ["alert"] = "z1", ["alertAt"] = Start.ToString("O") } };

        // The alert is still in the event's data, but this update brought something else, or nothing.
        Assert.Null(NotificationRules.TriggerOf(new EventChange(alerted, EventPhase.Updated)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(alerted, EventPhase.Updated) { NewFacts = ["lastHeard"] }));
    }

    [Fact]
    public void Our_person_and_the_camera_person_are_two_rows_that_reach_only_users_who_may_watch_the_camera()
    {
        var gateOnly = User.Viewer("a", CameraScope.NoneExcept("gate"));

        Assert.NotEqual(NotificationTriggers.ForCameraEvent("server_analytics", "person"), NotificationTriggers.ForCameraEvent("onvif_profile_m", "person"));
        Assert.True(NotificationTriggers.IsAboutACamera("server_analytics.person"));
        Assert.True(NotificationRules.MayReceive(gateOnly, "server_analytics.person", "gate"));
        Assert.False(NotificationRules.MayReceive(gateOnly, "server_analytics.person", "yard"));
        Assert.True(NotificationRules.IsListedFor(isAdmin: false, "server_analytics.animal"));
    }

    [Fact]
    public void A_camera_coming_back_is_the_camera_online_trigger()
    {
        BoxEvent offline = Event(SystemEventKinds.CameraOffline, "gate") with { Data = new Dictionary<string, string> { [HealthData.Told] = "true" } };
        BoxEvent back = offline with { EndUtc = Start.AddMinutes(4) };

        Assert.Equal("camera_offline", NotificationRules.TriggerOf(new EventChange(offline, EventPhase.Updated) { NewFacts = [HealthData.Told] }));
        Assert.Equal("camera_online", NotificationRules.TriggerOf(new EventChange(back, EventPhase.Ended)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(offline, EventPhase.Updated)));
        Assert.Equal("recorder_unreachable", NotificationRules.TriggerOf(new EventChange(Event(SystemEventKinds.RecorderUnreachable, null), EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(Event(SystemEventKinds.RecorderUnreachable, null, Start.AddMinutes(1)), EventPhase.Ended)));
        Assert.Equal("storage_problem", NotificationRules.TriggerOf(new EventChange(Event(SystemEventKinds.StorageProblem, null), EventPhase.Started)));

        // Another source's event of the same kind is not the box's own (sources are never merged).
        Assert.Null(NotificationRules.TriggerOf(new EventChange(offline with { Source = "onvif_profile_t" }, EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(Event("something_new", "gate"), EventPhase.Started)));
    }

    [Fact]
    public void A_camera_trigger_reaches_only_users_who_may_watch_the_camera()
    {
        var gateOnly = User.Viewer("a", CameraScope.NoneExcept("gate"));
        var yardOnly = User.Viewer("b", CameraScope.NoneExcept("yard"));
        var withoutLive = User.Viewer("c", CameraScope.All) with { Permissions = Permissions.None };

        Assert.True(NotificationRules.MayReceive(gateOnly, NotificationTriggers.CameraOffline, "gate"));
        Assert.True(NotificationRules.MayReceive(gateOnly, NotificationTriggers.CameraOnline, "gate"));
        Assert.False(NotificationRules.MayReceive(yardOnly, NotificationTriggers.CameraOffline, "gate"));
        Assert.False(NotificationRules.MayReceive(withoutLive, NotificationTriggers.CameraOffline, "gate"));
        Assert.False(NotificationRules.MayReceive(gateOnly, NotificationTriggers.CameraOffline, null));
        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.CameraOffline, "gate"));
    }

    [Fact]
    public void System_triggers_reach_admins_only()
    {
        var viewer = User.Viewer("a", CameraScope.All);
        var editor = User.Editor("e", CameraScope.All, CameraScope.All);

        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.StorageProblem, null));
        Assert.False(NotificationRules.MayReceive(viewer, NotificationTriggers.StorageProblem, null));
        Assert.False(NotificationRules.MayReceive(editor, NotificationTriggers.StorageProblem, null));
        Assert.False(NotificationRules.MayReceive(viewer, "something_else", null));
    }

    [Fact]
    public void The_recorder_not_answering_reaches_everyone_because_their_live_view_stops_too()
    {
        // The one box-wide event everyone is told of.
        Assert.True(NotificationRules.MayReceive(User.Viewer("a", CameraScope.NoneExcept("gate")), NotificationTriggers.RecorderUnreachable, null));
        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.RecorderUnreachable, null));
    }


    private static BoxEvent Outage(Dictionary<string, string>? data = null) =>
        Event(SystemEventKinds.BullseyeOffline, null, Start.AddMinutes(6)) with { Data = data ?? new Dictionary<string, string> { ["reason"] = "lost_power" } };

    [Fact]
    public void An_outage_notifies_when_it_ends()
    {
        Assert.Equal("bullseye_offline", NotificationRules.TriggerOf(new EventChange(Outage(), EventPhase.Ended)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(Outage(), EventPhase.Started)));
        Assert.Null(NotificationRules.TriggerOf(new EventChange(Outage(), EventPhase.Updated)));
    }

    [Theory]
    [InlineData("stopped", false)]
    [InlineData("updated", false)]
    [InlineData("lost_power", true)]
    [InlineData("stopped_unexpectedly", true)]
    [InlineData("a_reason_from_a_newer_release", true)]
    public void Only_an_outage_nobody_planned_notifies(string reason, bool notifies)
    {
        BoxEvent outage = Outage(new Dictionary<string, string> { ["reason"] = reason });

        Assert.Equal(notifies ? "bullseye_offline" : null, NotificationRules.TriggerOf(new EventChange(outage, EventPhase.Ended)));
    }

    [Fact]
    public void A_quiet_outage_does_not_notify()
    {
        BoxEvent quiet = Outage(new Dictionary<string, string> { ["reason"] = "lost_power", ["quiet"] = "true" });

        Assert.Null(NotificationRules.TriggerOf(new EventChange(quiet, EventPhase.Ended)));
    }

    [Fact]
    public void Admins_get_outages_by_push_and_email_by_default_and_others_get_none()
    {
        Assert.Contains(new RuleSetting("bullseye_offline", true, true), NotificationRules.Defaults(isAdmin: true));
        Assert.Contains(new RuleSetting("bullseye_offline", false, false), NotificationRules.Defaults(isAdmin: false));
    }

    [Fact]
    public void Outages_are_listed_for_everyone_and_anyone_may_receive_them()
    {
        Assert.True(NotificationRules.IsListedFor(isAdmin: false, NotificationTriggers.BullseyeOffline));
        Assert.True(NotificationRules.MayReceive(User.Viewer("a", CameraScope.NoneExcept("gate")), NotificationTriggers.BullseyeOffline, null));
        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.BullseyeOffline, null));
    }
    [Fact]
    public void The_coalescer_sends_one_notice_in_five_minutes_and_counts_the_rest_into_the_next()
    {
        var coalescer = new NoticeCoalescer();

        Assert.Equal(new CoalesceDecision(true, 0), coalescer.Offer("u", "camera_offline", "gate", Start));
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Window, LastSent: Start), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(1)));
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Window, LastSent: Start), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(4)));
        Assert.Equal(new CoalesceDecision(true, 2), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(5)));
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Window, LastSent: Start.AddMinutes(5)), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(6)));
        Assert.Equal(new CoalesceDecision(true, 1), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(10)));
    }

    [Fact]
    public void A_held_notice_says_what_held_it_the_break_the_filters_own_break_the_window_or_the_hourly_cap()
    {
        var coalescer = new NoticeCoalescer();
        TimeSpan pause = TimeSpan.FromMinutes(2);
        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "gate", Start, pause).Send);
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Break, LastSent: Start), coalescer.Offer("u", "onvif_profile_m.vehicle", "gate", Start.AddMinutes(1), pause));

        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "yard", Start, pause, "f-yard").Send);
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.OwnBreak, LastSent: Start), coalescer.Offer("u", "onvif_profile_m.person", "yard", Start.AddMinutes(1), pause, "f-yard"));

        var capped = new NoticeCoalescer();
        for (int camera = 0; camera < NoticeCoalescer.MaxPerHour; camera++)
        {
            Assert.True(capped.Offer("u", "camera_offline", $"cam-{camera}", Start).Send);
        }

        CoalesceDecision over = capped.Offer("u", "camera_offline", "cam-over", Start.AddSeconds(1));
        Assert.Equal(HoldReason.HourlyCap, over.HeldBy);
        Assert.Null(over.LastSent);
    }

    [Fact]
    public void A_critical_notice_skips_the_break_carries_what_it_held_and_leaves_the_break_running()
    {
        var coalescer = new NoticeCoalescer();
        TimeSpan pause = TimeSpan.FromSeconds(60);
        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "gate", Start, pause).Send);
        Assert.False(coalescer.Offer("u", "onvif_profile_m.vehicle", "gate", Start.AddSeconds(10), pause).Send);

        // Critical goes inside the break and carries the one it held.
        Assert.Equal(new CoalesceDecision(true, 0, HeldInBreak: 1), coalescer.Offer("u", "onvif_profile_m.person", "gate", Start.AddSeconds(20), pause, critical: true));

        // The break from the first push still runs for the normal ones, and ends when it would have.
        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Break, LastSent: Start), coalescer.Offer("u", "onvif_profile_m.vehicle", "gate", Start.AddSeconds(30), pause));
        Assert.Equal(new CoalesceDecision(true, 0, HeldInBreak: 1), coalescer.Offer("u", "onvif_profile_m.line_cross", "gate", Start.AddSeconds(61), pause));
    }

    [Fact]
    public void A_critical_notice_skips_the_filters_own_break()
    {
        var coalescer = new NoticeCoalescer();
        TimeSpan pause = TimeSpan.FromMinutes(10);
        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "gate", Start, pause, "f-gate").Send);

        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "gate", Start.AddMinutes(1), pause, "f-gate", critical: true).Send);
        Assert.Equal(HoldReason.OwnBreak, coalescer.Offer("u", "onvif_profile_m.person", "gate", Start.AddMinutes(2), pause, "f-gate").HeldBy);
    }

    [Fact]
    public void A_critical_notice_skips_the_window_carries_what_it_held_and_leaves_the_window_running()
    {
        var coalescer = new NoticeCoalescer();
        Assert.True(coalescer.Offer("u", "camera_offline", "gate", Start).Send);
        Assert.False(coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(1)).Send);

        Assert.Equal(new CoalesceDecision(true, 1), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(2), critical: true));

        Assert.Equal(new CoalesceDecision(false, 0, HeldBy: HoldReason.Window, LastSent: Start), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(3)));
        Assert.Equal(new CoalesceDecision(true, 1), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(5)));
    }

    [Fact]
    public void A_critical_notice_starts_no_break_and_no_window_for_the_normal_ones_after_it()
    {
        var coalescer = new NoticeCoalescer();
        TimeSpan pause = TimeSpan.FromSeconds(60);
        Assert.Equal(new CoalesceDecision(true, 0), coalescer.Offer("u", "onvif_profile_m.person", "gate", Start, pause, critical: true));

        Assert.Equal(new CoalesceDecision(true, 0), coalescer.Offer("u", "onvif_profile_m.person", "gate", Start.AddSeconds(5), pause));
        Assert.False(coalescer.Offer("u", "onvif_profile_m.vehicle", "gate", Start.AddSeconds(10), pause).Send);
    }

    [Fact]
    public void A_critical_notice_goes_over_the_hourly_cap_and_does_not_count_towards_it()
    {
        var coalescer = new NoticeCoalescer();
        for (int camera = 0; camera < NoticeCoalescer.MaxPerHour - 1; camera++)
        {
            Assert.True(coalescer.Offer("u", "camera_offline", $"cam-{camera}", Start).Send);
        }

        Assert.True(coalescer.Offer("u", "camera_offline", "cam-critical", Start.AddSeconds(1), critical: true).Send);
        Assert.True(coalescer.Offer("u", "camera_offline", "cam-last", Start.AddSeconds(2)).Send);
        Assert.Equal(HoldReason.HourlyCap, coalescer.Offer("u", "camera_offline", "cam-over", Start.AddSeconds(3)).HeldBy);
        Assert.True(coalescer.Offer("u", "camera_offline", "cam-critical-2", Start.AddSeconds(4), critical: true).Send);
    }

    [Fact]
    public void The_coalescer_counts_each_user_trigger_and_camera_on_its_own()
    {
        var coalescer = new NoticeCoalescer();
        coalescer.Offer("u", "camera_offline", "gate", Start);

        Assert.True(coalescer.Offer("other-user", "camera_offline", "gate", Start).Send);
        Assert.True(coalescer.Offer("u", "camera_online", "gate", Start).Send);
        Assert.True(coalescer.Offer("u", "camera_offline", "yard", Start).Send);
        Assert.False(coalescer.Offer("u", "camera_offline", "gate", Start).Send);
    }

    [Fact]
    public void The_coalescer_never_sends_a_user_more_than_sixty_notices_in_an_hour()
    {
        var coalescer = new NoticeCoalescer();
        int sent = 0;

        // A hundred cameras failing one after another, each a notice of its own.
        for (int camera = 0; camera < 100; camera++)
        {
            if (coalescer.Offer("u", "camera_offline", $"cam-{camera}", Start.AddSeconds(camera)).Send)
            {
                sent++;
            }
        }

        Assert.Equal(NoticeCoalescer.MaxPerHour, sent);
        Assert.True(coalescer.Offer("u", "camera_offline", "cam-0", Start.AddHours(1).AddSeconds(1)).Send);
        Assert.True(coalescer.Offer("someone-else", "camera_offline", "cam-0", Start.AddSeconds(30)).Send);
    }

    [Fact]
    public void Camera_events_have_an_hourly_cap_of_their_own_and_never_hold_back_a_camera_offline()
    {
        var coalescer = new NoticeCoalescer();
        int sent = 0;
        int summaries = 0;
        for (int camera = 0; camera < 100; camera++)
        {
            CoalesceDecision decision = coalescer.Offer("u", "onvif_profile_m.person", $"cam-{camera}", Start.AddSeconds(camera));
            sent += decision.Send ? 1 : 0;
            summaries += decision.Summarise ? 1 : 0;
        }

        Assert.Equal(NoticeCoalescer.MaxPerHour, sent);
        Assert.Equal(1, summaries);
        Assert.True(coalescer.Offer("u", "camera_offline", "cam-0", Start.AddSeconds(200)).Send);
        Assert.True(coalescer.Offer("u", "recorder_unreachable", null, Start.AddSeconds(201)).Send);

        // The camera events' own cap still holds the next one back, with no second summary in the hour.
        CoalesceDecision held = coalescer.Offer("u", "onvif_profile_m.person", "cam-200", Start.AddSeconds(300));
        Assert.False(held.Send);
        Assert.False(held.Summarise);
    }

    [Fact]
    public void The_box_cap_does_not_hold_back_camera_events()
    {
        var coalescer = new NoticeCoalescer();
        for (int camera = 0; camera < 100; camera++)
        {
            coalescer.Offer("u", "camera_offline", $"cam-{camera}", Start.AddSeconds(camera));
        }

        Assert.True(coalescer.Offer("u", "onvif_profile_m.person", "cam-0", Start.AddSeconds(200)).Send);
        Assert.True(coalescer.Offer("u", "camera_offline", "cam-0", Start.AddHours(1).AddSeconds(1)).Send);
        Assert.True(coalescer.Offer("someone-else", "camera_offline", "cam-0", Start.AddSeconds(30)).Send);
    }
}
