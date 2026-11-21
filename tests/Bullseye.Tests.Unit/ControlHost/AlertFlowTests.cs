using System.Security.Cryptography;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using AlertRule = Bullseye.Control.Domain.Analysis.AlertRule;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;
using Zone = Bullseye.Control.Domain.Analysis.Zone;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The alert flow on a real host (1d D10, D26, Q6): the AI host's track changes, as the fake AI host would replay a walk, go
/// through the ingest, which asks the alert rule, onto the bus, and through the notification dispatcher and its matrix to a push channel.
/// </summary>
public sealed class AlertFlowTests
{
    [Fact]
    public async Task Feet_entering_an_alert_zone_send_one_alert_and_make_the_item_an_alert()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();

        await walk.WalkAsync(
            walk.Track("confirmed", 1),
            walk.Track("updated", 1),
            walk.Track("updated", 1, entered: [AlertWalk.GateZone]),
            walk.Track("updated", 1),
            walk.Track("ended", 1, ended: true));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal((walk.RuleTrigger(AlertWalk.GateZone), "gate", "updated"), (call.Notice.Trigger, call.Notice.CameraId, call.Notice.Phase));
        Assert.Equal("Person at the Gate", call.Notice.Title);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
        BoxEvent e = walk.EventOf(1);
        Assert.Equal((AlertWalk.GateZone, "the Gate"), (e.Data[AlertData.Zone], e.Data[AlertData.ZoneName]));
        Assert.Equal(walk.ObjectOf(1).Id, e.Data[AlertData.ObjectId]);
    }

    [Fact]
    public async Task A_track_kept_only_as_it_ended_makes_its_object_and_event_and_alerts_no_one()
    {
        // The AI host reported it only at its end (followed by autotrack, or a person a PTZ move ended, short of the moved test): its path holds
        // autotrack's own moves, so neither its zone nor the whole frame away from home may push for someone long gone.
        await using AlertWalk walk = await AlertWalk.StartAsync(ptzAwayAlerts: true);
        TrackChange late = walk.Track("ended", 1, entered: [AlertWalk.GateZone], ended: true, ptzAway: true);
        late.LateKept = true;

        await walk.WalkAsync(late);

        Assert.Empty(walk.Push.Calls);
        ObjectRow kept = walk.ObjectOf(1);
        Assert.NotNull(kept.End);
        BoxEvent e = walk.EventOf(1);
        Assert.True(LateKept.Of(e.Data));
        Assert.NotNull(e.EndUtc);
        Assert.False(e.Data.ContainsKey(AlertData.Rule));
        Assert.NotEqual(ObjectStore.Alert, walk.SeverityOf(1));

        // Not a detection found later: the event log's found_later column and search's flag both read this mark, so search does not call it one.
        Assert.False(FoundLater.Of(e.Data));

        // The same end reported as an ordinary one pushes.
        await walk.WalkAsync(walk.Track("ended", 2, entered: [AlertWalk.GateZone], ended: true, ptzAway: true));
        Assert.NotEmpty(walk.Push.Calls);
    }

    [Fact]
    public async Task A_track_kept_late_keeps_its_footage_as_the_same_live_event_and_takes_no_critical_urgency()
    {
        // A keep-footage rule and a critical urgency rule on a filter of people at the gate: the late-kept event keeps its footage as the live one does,
        // and stays normal (no critical lane, no "Critical:").
        await using AlertWalk walk = await AlertWalk.StartAsync();
        IServiceProvider services = walk.Host.Services;
        Bullseye.Control.Domain.Filters.Filter filter = services.GetRequiredService<FilterStore>().AddPublic("admin", "Gate people",
            new Bullseye.Control.Domain.Filters.FilterConditions([new Bullseye.Control.Domain.Filters.LabelCondition(Pick.Only("person"), null)])).Filter!;
        FilterRuleStore rules = services.GetRequiredService<FilterRuleStore>();
        User admin = User.Admin("admin");
        Assert.NotNull(rules.Add(admin, filter.Id, Bullseye.Control.Domain.Filters.FilterRuleKinds.KeepFootage, new Bullseye.Control.Domain.Filters.KeepFootageParams()).Rule);
        Assert.NotNull(rules.Add(admin, filter.Id, Bullseye.Control.Domain.Filters.FilterRuleKinds.Urgency, new Bullseye.Control.Domain.Filters.UrgencyParams(NoticeLevel.Critical)).Rule);
        TrackChange late = walk.Track("ended", 1, ended: true);
        late.LateKept = true;
        await walk.WalkAsync(late, walk.Track("confirmed", 2));

        EventRules verdicts = services.GetRequiredService<EventRules>();
        StoredVerdict kept = verdicts.NoteFull(walk.EventOf(1));
        StoredVerdict live = verdicts.NoteFull(walk.EventOf(2));

        Assert.Equal((NoticeLevel.Critical, true), (live.Verdict.Urgency, live.Verdict.KeepsFootage));
        Assert.Equal((NoticeLevel.Normal, true), (kept.Verdict.Urgency, kept.Verdict.KeepsFootage));
        Assert.Empty(kept.Critical);
        Assert.Contains(filter.Id, kept.Filters);
    }

    [Fact]
    public async Task A_user_who_switched_the_detectors_person_row_off_gets_no_push_and_the_others_still_do()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        string admin = accounts.ListUsers().Single(user => user.Role == Role.Admin).Id;
        UserRecord vera = accounts.CreateUser(new NewUser("Vera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        walk.Host.Services.GetRequiredService<NotificationStore>().Save(admin, [new RuleSetting(walk.RuleTrigger(AlertWalk.GateZone), Push: false, Email: false)], CameraScope.All);

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        Assert.Equal([vera.Id], walk.Push.Calls.Select(call => call.UserId));
    }

    [Fact]
    public async Task A_person_beside_the_zone_with_only_the_head_over_it_is_a_detection_that_alerts_nobody()
    {
        // The AI host tests the ground point (D10): a box that only overlaps the zone enters nothing, so no change names the zone.
        await using AlertWalk walk = await AlertWalk.StartAsync();

        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("updated", 1), walk.Track("ended", 1, ended: true));

        Assert.Empty(walk.Push.Calls);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
        Assert.False(walk.EventOf(1).Data.ContainsKey(AlertData.Zone));
    }

    [Fact]
    public async Task Re_entering_the_same_zone_does_not_alert_again()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        // Long past the five minutes that fold notices: what holds the second entry back is the rule, not the coalescer.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("updated", 1), walk.Track("updated", 1, entered: [AlertWalk.GateZone]), walk.Track("ended", 1, ended: true));

        Assert.Single(walk.Push.Calls);
    }

    [Fact]
    public async Task A_later_alert_zone_of_the_same_track_is_recorded_on_its_item_and_does_not_push_again()
    {
        // One push per track, not per zone.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.PorchZone]), walk.Track("ended", 1, ended: true));

        Assert.Single(walk.Push.Calls);
        Assert.Equal(AlertWalk.GateZone, walk.EventOf(1).Data[AlertData.Zone]);
        Assert.Contains(AlertWalk.PorchZone, walk.ObjectOf(1).ZonesEntered!);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
    }

    [Fact]
    public async Task A_removed_camera_stops_waking_its_detector()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.CameraEvents]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        BoxEvent motion = walk.Host.Services.GetRequiredService<OpenEvents>().Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);
        Assert.Single(ai.Triggers);

        walk.Host.Services.GetRequiredService<CameraStore>().Delete("gate");
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);

        Assert.Single(ai.Triggers);
    }

    [Fact]
    public async Task Switching_detection_off_stops_the_renewals()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.CameraEvents]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        BoxEvent motion = walk.Host.Services.GetRequiredService<OpenEvents>().Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);

        walk.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = false, DetectionWake = [DetectorWake.CameraEvents] });
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);

        Assert.Single(ai.Triggers);
    }

    [Fact]
    public async Task A_detection_outside_every_alert_zone_alerts_nobody()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();

        // An exclusion zone, an alert zone for vehicles only, and a zone the camera does not have.
        await walk.WalkAsync(
            walk.Track("confirmed", 1, entered: [AlertWalk.ExcludeZone]),
            walk.Track("updated", 1, entered: [AlertWalk.DriveZone]),
            walk.Track("updated", 1, entered: ["gone"]),
            walk.Track("ended", 1, ended: true));

        Assert.Empty(walk.Push.Calls);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
    }

    [Fact]
    public async Task A_camera_motion_event_triggers_tier_one_when_the_camera_wakes_on_camera_events()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.CameraEvents]);
        AlertWalk.AddCamera(walk.Host, "yard", "Yard");
        walk.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { DetectionEnabled = true, DetectionWake = [DetectorWake.Motion] });
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        OpenEvents open = walk.Host.Services.GetRequiredService<OpenEvents>();
        DateTimeOffset now = walk.Host.Time.GetUtcNow();

        BoxEvent motion = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        BoxEvent tamper = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate", "t1", EventSeverity.Info, "Tamper");
        BoxEvent yard = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "yard", "m2", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);
        await wake.HandleAsync(new EventChange(tamper, EventPhase.Started), CancellationToken.None);
        await wake.HandleAsync(new EventChange(yard, EventPhase.Started), CancellationToken.None);

        // Only the camera's motion on the camera that takes the camera's word wakes the detector, for ten seconds.
        Assert.Equal([("gate", now + CameraWakeSchedule.Window, CameraEventSources.ProfileT, CameraEventKinds.Motion)], ai.Triggers);

        // Renewed while the event is open, and no longer once it ends.
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);
        Assert.Equal(2, ai.Triggers.Count);
        Assert.Equal(now + CameraWakeSchedule.RenewEvery + CameraWakeSchedule.Window, ai.Triggers[^1].Until);
        BoxEvent ended = open.Close(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1")!;
        await wake.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);
        walk.Host.Time.Advance(CameraWakeSchedule.Window);
        Assert.Equal(2, ai.Triggers.Count);

        // An AI host that is not dialled is no error: the next event wakes it again.
        ai.TriggerUnavailable = true;
        BoxEvent again = open.Ensure(CameraEventSources.ProfileM, CameraEventKinds.Person, "gate", "p1", EventSeverity.Info, "Person");
        await wake.HandleAsync(new EventChange(again, EventPhase.Started), CancellationToken.None);
        Assert.DoesNotContain(walk.Host.Logs.Lines, line => line.Level >= Microsoft.Extensions.Logging.LogLevel.Warning && line.Category == ControlLog.AiCategory);
    }

    /// <summary>The triggers each wake setting sends for the gate camera's motion, person and audio alarm starting at once.</summary>
    private static async Task<List<string>> WokenBy(params string[] wakeBy)
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: wakeBy);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        OpenEvents open = walk.Host.Services.GetRequiredService<OpenEvents>();
        BoxEvent[] started =
        [
            open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion"),
            open.Ensure(CameraEventSources.ProfileM, CameraEventKinds.Person, "gate", "p1", EventSeverity.Info, "Person"),
            open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm, "gate", "a1", EventSeverity.Info, "Audio alarm"),
        ];
        foreach (BoxEvent e in started)
        {
            await wake.HandleAsync(new EventChange(e, EventPhase.Started), CancellationToken.None);
        }

        return [.. ai.Triggers.Select(trigger => trigger.Kind)];
    }

    [Fact]
    public async Task Each_wake_setting_wakes_the_detector_on_the_camera_events_it_names_and_on_no_other()
    {
        Assert.Equal([CameraEventKinds.Motion, CameraEventKinds.Person], await WokenBy(DetectorWake.CameraEvents));
        Assert.Equal([CameraEventKinds.AudioAlarm], await WokenBy(DetectorWake.Sound));
        Assert.Equal([CameraEventKinds.Motion, CameraEventKinds.Person, CameraEventKinds.AudioAlarm], await WokenBy(DetectorWake.Motion, DetectorWake.CameraEvents, DetectorWake.Sound));

        // The box's own motion and always need no trigger: the AI host wakes itself, or never sleeps.
        Assert.Empty(await WokenBy(DetectorWake.Motion));
        Assert.Empty(await WokenBy(DetectorWake.Always));
    }

    [Fact]
    public async Task A_sound_wake_is_renewed_while_the_audio_alarm_is_open_and_stops_at_its_end()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.Sound]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        OpenEvents open = walk.Host.Services.GetRequiredService<OpenEvents>();
        BoxEvent sound = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm, "gate", "a1", EventSeverity.Info, "Audio alarm");
        await wake.HandleAsync(new EventChange(sound, EventPhase.Started), CancellationToken.None);
        walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);
        Assert.Equal(2, ai.Triggers.Count);

        BoxEvent ended = open.Close(CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm, "gate", "a1")!;
        await wake.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);
        walk.Host.Time.Advance(CameraWakeSchedule.Window);
        Assert.Equal(2, ai.Triggers.Count);
    }

    [Fact]
    public async Task A_camera_event_whose_end_never_arrives_stops_waking_the_detector_at_the_longest_event()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.Motion, DetectorWake.CameraEvents]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        BoxEvent motion = walk.Host.Services.GetRequiredService<OpenEvents>().Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);

        // The bus may drop a slow listener's oldest changes, the end among them: the box ends an event itself at events.max_duration.
        TimeSpan longest = walk.Host.Services.GetRequiredService<SettingsStore>().Resolve("gate").Settings.MaxEventDuration;
        for (TimeSpan passed = TimeSpan.Zero; passed < longest; passed += CameraWakeSchedule.RenewEvery)
        {
            walk.Host.Time.Advance(CameraWakeSchedule.RenewEvery);
        }

        int woken = ai.Triggers.Count;
        Assert.InRange(woken, 2, (int)(longest / CameraWakeSchedule.RenewEvery) + 1);
        walk.Host.Time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(woken, ai.Triggers.Count);
    }

    /// <summary>
    /// Live wakes as <see cref="CameraEventWake"/> sent them before <c>CameraWakeSchedule</c> existed, captured on that code: the
    /// schedule must not move one of them.
    /// </summary>
    [Fact]
    public async Task Live_wakes_are_unchanged_by_the_schedule()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.CameraEvents]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        OpenEvents open = walk.Host.Services.GetRequiredService<OpenEvents>();
        DateTimeOffset now = walk.Host.Time.GetUtcNow();

        // An event that ends 12 s in: woken at 0, 5 and 10 s, ten seconds each.
        BoxEvent motion = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);
        walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        walk.Host.Time.Advance(TimeSpan.FromSeconds(2));
        BoxEvent ended = open.Close(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1")!;
        await wake.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);
        walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal([10, 15, 20], ai.Triggers.Select(trigger => (trigger.Until - now).TotalSeconds));

        // An event whose end never comes, under the default events.max_duration of 10 min: 120 wakes, the last at 595 s.
        DateTimeOffset second = walk.Host.Time.GetUtcNow();
        BoxEvent person = open.Ensure(CameraEventSources.ProfileM, CameraEventKinds.Person, "gate", "p1", EventSeverity.Info, "Person");
        await wake.HandleAsync(new EventChange(person, EventPhase.Started), CancellationToken.None);
        for (int tick = 0; tick < 200; tick++)
        {
            walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        }

        double[] untils = [.. ai.Triggers.Skip(3).Select(trigger => (trigger.Until - second).TotalSeconds)];
        Assert.Equal(120, untils.Length);
        Assert.Equal((10, 605), (untils[0], untils[^1]));
    }

    [Fact]
    public async Task CameraEventWake_sends_the_schedule_wakes()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(wake: [DetectorWake.CameraEvents, DetectorWake.Sound]);
        var ai = (FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>();
        CameraEventWake wake = walk.Host.Services.GetRequiredService<CameraEventWake>();
        OpenEvents open = walk.Host.Services.GetRequiredService<OpenEvents>();
        DateTimeOffset from = walk.Host.Time.GetUtcNow();

        // A camera motion that ends 17 s in, and an audio alarm 3 s after its start that runs past the end of the check.
        BoxEvent motion = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        await wake.HandleAsync(new EventChange(motion, EventPhase.Started), CancellationToken.None);
        walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        BoxEvent sound = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm, "gate", "a1", EventSeverity.Info, "Audio alarm");
        await wake.HandleAsync(new EventChange(sound, EventPhase.Started), CancellationToken.None);
        for (int second = 3; second < 17; second++)
        {
            walk.Host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        BoxEvent ended = open.Close(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1")!;
        await wake.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);
        for (int second = 17; second < 30; second++)
        {
            walk.Host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        DateTimeOffset to = walk.Host.Time.GetUtcNow();
        TimeSpan longest = walk.Host.Services.GetRequiredService<SettingsStore>().Resolve("gate").Settings.MaxEventDuration;
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> schedule =
            CameraWakeSchedule.Wakes([ended, sound], [DetectorWake.CameraEvents, DetectorWake.Sound], longest, from, to);

        Assert.Equal(schedule.Select(w => w.Until), ai.Triggers.Select(trigger => trigger.Until).Order());
        Assert.Equal(10, schedule.Count);
    }

    [Fact]
    public async Task An_alert_item_never_goes_back_to_detection()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));

        // A second track of the same moment joins the item and alerts nobody; both end, and the item is settled again.
        await walk.WalkAsync(walk.Track("confirmed", 2), walk.Track("ended", 2, ended: true), walk.Track("ended", 1, ended: true));

        Assert.Equal(walk.ObjectOf(1).ReviewItemId, walk.ObjectOf(2).ReviewItemId);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
        ObjectStore objects = walk.Host.Services.GetRequiredService<ObjectStore>();
        ReviewItemRow item = objects.ItemsAround("gate", walk.ObjectOf(1).Start).AtOrBefore!;
        objects.Upsert(item with { Severity = ObjectStore.Detection });
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
    }

    [Fact]
    public async Task Away_from_home_with_the_option_off_no_alert_fires()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();

        await walk.WalkAsync(walk.Track("confirmed", 1, ptzAway: true), walk.Track("updated", 1, ptzAway: true), walk.Track("ended", 1, ended: true, ptzAway: true));

        Assert.Empty(walk.Push.Calls);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
    }

    [Fact]
    public async Task Away_from_home_with_the_option_on_a_confirmed_person_alerts_once_for_the_whole_frame()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(ptzAwayAlerts: true);

        // A person, whom the Gate zone lists, alerts once; an animal, whom no alert zone lists, does not.
        await walk.WalkAsync(
            walk.Track("confirmed", 1, ptzAway: true),
            walk.Track("confirmed", 2, label: "animal", ptzAway: true),
            walk.Track("updated", 1, ptzAway: true),
            walk.Track("ended", 1, ended: true, ptzAway: true));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal((walk.RuleTrigger(AlertWalk.GateZone), "Person seen"), (call.Notice.Trigger, call.Notice.Title));
        Assert.EndsWith("while the camera was away from its home view.", call.Notice.Body, StringComparison.Ordinal);
        Assert.Equal(AlertRule.WholeFrame, walk.EventOf(1).Data[AlertData.Zone]);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
    }

    [Fact]
    public async Task Back_at_home_zone_alerts_fire_again()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(ptzAwayAlerts: true);
        await walk.WalkAsync(walk.Track("confirmed", 1, ptzAway: true), walk.Track("ended", 1, ended: true, ptzAway: true));

        // Home again: the next track's entry is a zone alert, its zone named.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("confirmed", 2, entered: [AlertWalk.GateZone]), walk.Track("ended", 2, ended: true));

        Assert.Equal(2, walk.Push.Calls.Count);
        Assert.Equal((AlertRule.WholeFrame, AlertWalk.GateZone), (walk.EventOf(1).Data[AlertData.Zone], walk.EventOf(2).Data[AlertData.Zone]));
    }

    [Fact]
    public async Task On_a_camera_with_our_detector_the_camera_person_is_silent_and_its_tamper_still_pushes()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        AlertWalk.AddCamera(walk.Host, "yard", "Yard");

        await walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "gate");
        await walk.RaiseAsync(CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        await walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "yard");

        // The yard has no detector of ours: its camera's person keeps the 1b row.
        Assert.Equal(
            [("onvif_profile_t.tamper", "gate"), ("onvif_profile_m.person", "yard")],
            walk.Push.Calls.Select(call => (call.Notice.Trigger, call.Notice.CameraId!)));
    }

    [Fact]
    public async Task A_label_switched_off_makes_no_event_no_object_and_no_alert_and_another_label_is_still_recorded()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        walk.Switch(("events.record.server_analytics.person", false));

        await walk.WalkAsync(
            walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]),
            walk.Track("updated", 1),
            walk.Track("ended", 1, ended: true),
            walk.Track("confirmed", 2, label: "vehicle", entered: [AlertWalk.DriveZone]));

        Assert.Null(walk.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", walk.TrackId(1), walk.ObjectOf(2).Start));
        Assert.Single(walk.Host.Services.GetRequiredService<ObjectStore>().OpenDetector());
        Assert.Equal(["vehicle"], walk.Host.Events.List(new EventQuery(null, null, AnalysisSources.ServerAnalytics, null, null, null, 10)).Select(e => e.Kind));
        Assert.Equal([walk.RuleTrigger(AlertWalk.DriveZone)], walk.Push.Calls.Select(call => call.Notice.Trigger));
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(2));
    }

    [Fact]
    public async Task Our_motion_switched_off_makes_no_motion_event_and_the_track_it_woke_still_becomes_a_detection()
    {
        // The detector wakes on motion in the AI host, which is told nothing of the switch: the replay is its motion, then the track it found.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        walk.Switch(("events.record.server_motion.motion", false));
        AnalysisResultsIngest ingest = walk.Host.Services.GetRequiredService<AnalysisResultsIngest>();
        DateTimeOffset now = walk.Host.Time.GetUtcNow();

        ingest.Apply(new AnalysisResult { Motion = new MotionChange { CameraId = "gate", Started = true, AtUnixMs = now.ToUnixTimeMilliseconds() } });
        await walk.WalkAsync(walk.Track("confirmed", 1));
        ingest.Apply(new AnalysisResult { Motion = new MotionChange { CameraId = "gate", Started = false, AtUnixMs = now.AddSeconds(3).ToUnixTimeMilliseconds() } });

        Assert.Empty(walk.Host.Events.List(new EventQuery(null, null, AnalysisSources.ServerMotion, null, null, null, 10)));
        Assert.Equal(AnalysisSources.ServerAnalytics, walk.EventOf(1).Source);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
    }

    [Fact]
    public async Task Our_motion_is_off_from_the_start_on_a_camera_with_the_detector_on_and_a_switch_on_brings_it_back()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        AnalysisResultsIngest ingest = walk.Host.Services.GetRequiredService<AnalysisResultsIngest>();
        void Motion(bool started) => ingest.Apply(new AnalysisResult { Motion = new MotionChange { CameraId = "gate", Started = started, AtUnixMs = walk.Host.Time.GetUtcNow().ToUnixTimeMilliseconds() } });

        Motion(true);
        Assert.Empty(walk.Host.Events.List(new EventQuery(null, null, AnalysisSources.ServerMotion, null, null, null, 10)));

        walk.Switch(("events.record.server_motion.motion", true));
        Motion(true);

        Assert.Single(walk.Host.Events.List(new EventQuery(null, null, AnalysisSources.ServerMotion, null, null, null, 10)));
    }

    [Fact]
    public async Task A_label_the_counted_list_leaves_out_still_alerts_in_its_zone_while_it_is_recorded()
    {
        // The counted list keeps our footage only: our alerts come from the zone rule and the label's own switch.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        CountedBox.Set(walk.Host.Services, [new CountedEvent(EventSource.OnvifProfileT, "tamper")]);

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        Assert.Equal([walk.RuleTrigger(AlertWalk.GateZone)], walk.Push.Calls.Select(call => call.Notice.Trigger));
    }

    [Fact]
    public async Task A_track_open_when_its_label_is_switched_off_ends_as_it_would_and_alerts_no_more()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1));

        walk.Switch(("events.record.server_analytics.person", false));
        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]), walk.Track("ended", 1, ended: true));

        Assert.Empty(walk.Push.Calls);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
        Assert.NotNull(walk.ObjectOf(1).End);
    }

    [Fact]
    public async Task With_no_alert_zone_a_confirmed_person_alerts_once_for_the_whole_frame()
    {
        // Until the camera has an alert zone, the whole frame stands for it; the exclusion zone it has does not count.
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);

        await walk.WalkAsync(
            walk.Track("confirmed", 1),
            walk.Track("updated", 1),
            walk.Track("confirmed", 1),
            walk.Track("ended", 1, ended: true));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal((walk.AnywhereTrigger, "Person seen"), (call.Notice.Trigger, call.Notice.Title));
        Assert.DoesNotContain("home view", call.Notice.Body, StringComparison.Ordinal);
        Assert.Equal(AlertRule.WholeFrame, walk.EventOf(1).Data[AlertData.Zone]);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(1));
    }

    [Fact]
    public async Task With_no_alert_zone_a_second_track_pushes_again_after_the_break_time()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("ended", 1, ended: true));

        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("confirmed", 2), walk.Track("ended", 2, ended: true));

        Assert.Equal(2, walk.Push.Calls.Count);
        Assert.Equal(ObjectStore.Alert, walk.SeverityOf(2));
    }

    [Fact]
    public async Task With_no_alert_zone_an_update_whose_confirmation_never_came_does_not_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);

        await walk.WalkAsync(walk.Track("updated", 1), walk.Track("updated", 1));

        Assert.Empty(walk.Push.Calls);
    }

    [Fact]
    public async Task With_no_alert_zone_a_label_the_detector_does_not_look_for_does_not_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        walk.Save(walk.Layer with { DetectionLabels = ["person"] });

        await walk.WalkAsync(walk.Track("confirmed", 1, label: "vehicle"), walk.Track("ended", 1, label: "vehicle", ended: true));

        Assert.Empty(walk.Push.Calls);
        Assert.Equal(ObjectStore.Detection, walk.SeverityOf(1));
    }

    [Fact]
    public async Task With_no_alert_zone_a_label_switched_off_does_not_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        walk.Switch(("events.record.server_analytics.person", false));

        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("ended", 1, ended: true));

        Assert.Empty(walk.Push.Calls);
    }

    [Fact]
    public async Task Drawing_a_zone_keeps_the_camera_in_objects_anywhere_and_makes_no_rule_of_its_own()
    {
        // A project decision and 1d question 2: "Objects anywhere" lists the camera and keeps it when a zone is drawn later,
        // where PR 27 ended the whole picture's alerts at the first alert zone. Since zones are places the new zone notifies
        // nobody by itself: only a filter that refers to it would.
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("ended", 1, ended: true));
        Assert.Single(walk.Push.Calls);

        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(walk.Host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone(AlertWalk.DriveZone, "Drive", ZoneKind.Zone, square, ["vehicle"], null, null, "zone-2")]));
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("confirmed", 2), walk.Track("ended", 2, ended: true));
        Assert.Equal(2, walk.Push.Calls.Count);

        // A vehicle seen, then entering Drive: one row of the feed, Objects anywhere's, and its push.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("confirmed", 3, label: "vehicle"), walk.Track("updated", 3, label: "vehicle", entered: [AlertWalk.DriveZone]));
        Assert.Equal(3, walk.Push.Calls.Count);
        Assert.Equal(walk.AnywhereTrigger, walk.Push.Calls[^1].Notice.Trigger);
        Assert.Equal(AlertRule.WholeFrame, walk.EventOf(3).Data[AlertData.Zone]);
        IReadOnlyList<AlertMatchRow> rows = walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(walk.EventOf(3).Id);
        Assert.Equal([(MatchTriggers.NoZone, true)], rows.Select(row => (row.Trigger, row.Pushed)));
    }

    [Fact]
    public async Task With_no_alert_zone_a_camera_with_the_detector_off_does_not_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        walk.Save(walk.Layer with { DetectionEnabled = false });

        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("ended", 1, ended: true));

        Assert.Empty(walk.Push.Calls);
    }

    [Fact]
    public async Task A_track_matching_two_rules_is_two_rows_and_one_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone, AlertWalk.PorchZone]), walk.Track("ended", 1, ended: true));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.GateZone), call.Notice.Trigger);
        IReadOnlyList<AlertMatchRow> rows = walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(walk.EventOf(1).Id);
        Assert.Equal(["the Gate", "the Porch"], rows.Select(row => row.RuleName).Order());
        Assert.All(rows, row => Assert.Equal(walk.ObjectOf(1).End, row.End));
        Assert.Equal(1, rows.Count(row => row.Pushed));
    }

    [Fact]
    public async Task A_user_opted_in_only_on_the_second_rule_still_gets_one_push()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        string admin = accounts.ListUsers().Single(user => user.Role == Role.Admin).Id;
        walk.Host.Services.GetRequiredService<NotificationStore>().Save(admin, [new RuleSetting(walk.RuleTrigger(AlertWalk.GateZone), Push: false, Email: false)], CameraScope.All);

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone, AlertWalk.PorchZone]));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal((admin, walk.RuleTrigger(AlertWalk.PorchZone), "Person at the Porch"), (call.UserId, call.Notice.Trigger, call.Notice.Title));
    }

    [Fact]
    public async Task An_urgent_rule_pushes_before_a_normal_one_matched_at_the_same_step()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        walk.EditRule(AlertWalk.PorchZone, rule => rule with { Urgency = NoticeLevel.Critical });

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone, AlertWalk.PorchZone]));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal((walk.RuleTrigger(AlertWalk.PorchZone), "Critical: Person at the Porch"), (call.Notice.Trigger, call.Notice.Title));
    }

    [Fact]
    public async Task A_later_rule_with_push_on_pushes_when_the_first_had_push_off()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        walk.EditRule(AlertWalk.GateZone, rule => rule with { Push = false });

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]), walk.Track("updated", 1, entered: [AlertWalk.PorchZone]));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.PorchZone), call.Notice.Trigger);
        // The push-off rule's match is still a row of the feed, and still made the item an alert.
        Assert.Equal(2, walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(walk.EventOf(1).Id).Count);
        Assert.Equal(AlertWalk.PorchZone, walk.EventOf(1).Data[AlertData.Zone]);
    }

    [Fact]
    public async Task Two_zones_of_one_label_still_share_the_five_minute_window()
    {
        // As before the rules: the Gate's and the Porch's person alerts fold in the one window of the detector's person row.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await walk.WalkAsync(walk.Track("confirmed", 2, entered: [AlertWalk.PorchZone]));

        Assert.Single(walk.Push.Calls);
    }

    [Fact]
    public async Task Two_labels_of_one_zone_still_have_a_window_each()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(walk.Host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone(AlertWalk.GateZone, "the Gate", ZoneKind.Zone, square, ["person"], null, null, "zone-1")]));
        // The Gate's rule looks for vehicles too, edited in Rules (the zone no longer writes its labels, 1d Task 15f).
        walk.EditRule(AlertWalk.GateZone, rule => rule with { Conditions = rule.Conditions with { Labels = new Pick<string>(["person", "vehicle"], []) } });
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await walk.WalkAsync(walk.Track("confirmed", 2, label: "vehicle", entered: [AlertWalk.GateZone]));

        Assert.Equal(["Person at the Gate", "Vehicle at the Gate"], walk.Push.Calls.Select(call => call.Notice.Title));
    }

    [Fact]
    public void An_old_event_with_only_a_zone_alert_is_never_told_and_its_old_notice_still_renders()
    {
        // An event the detector alerted before the rules: its alert under the zone's names only. It is told no more; a notice of then still reads.
        var data = new Dictionary<string, string>
        {
            [AlertData.Zone] = AlertWalk.GateZone,
            [AlertData.ZoneName] = "the Gate",
            [AlertData.At] = "2026-11-02T09:00:00.0000000Z",
            [AlertData.ObjectId] = "o1",
        };
        var e = new BoxEvent("e1", AnalysisSources.ServerAnalytics, "person", "gate", EventSeverity.Info, DateTimeOffset.UnixEpoch, null, "Detector: person", data);

        Assert.Null(NotificationRules.TriggerOf(new EventChange(e, EventPhase.Updated) { NewFacts = [AlertData.Zone] }));
        Notice notice = NoticeTexts.For("server_analytics.person", e, EventPhase.Updated, "Gate", TimeZoneInfo.Utc, ClockFormat.H24, 0);
        Assert.Equal("Person at the Gate", notice.Title);
    }
}

/// <summary>
/// A host with the camera "gate" (Gate) using our detector, its zones (an alert zone "the Gate" for persons, one for vehicles, an exclusion
/// zone), a push channel, and the walk's results applied to the ingest; every change on the bus is then handed to the dispatcher in order.
/// </summary>
internal sealed class AlertWalk : IAsyncDisposable
{
    public const string GateZone = "z-gate", DriveZone = "z-drive", ExcludeZone = "z-exclude", PorchZone = "z-porch";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly List<EventChange> _changes = [];
    private readonly IDisposable _subscription;
    private readonly DateTimeOffset _start;
    private readonly string _site;
    private readonly SettingsLayer _layer;

    private AlertWalk(ControlHostFixture host, FakeNotificationChannel push, SettingsLayer layer, FakeNotificationChannel? email = null)
    {
        Host = host;
        Push = push;
        Email = email;
        _layer = layer;
        _start = host.Time.GetUtcNow().AddMinutes(-1);
        _site = host.Services.GetRequiredService<ControlDatabase>().SiteId();
        _subscription = host.Services.GetRequiredService<IEventBus>().Subscribe("alert-walk", (change, _) =>
        {
            lock (_changes)
            {
                _changes.Add(change);
                Monitor.PulseAll(_changes);
            }

            return ValueTask.CompletedTask;
        });
    }

    public ControlHostFixture Host { get; }

    public FakeNotificationChannel Push { get; }

    /// <summary>The e-mail channel, when the walk was started with one.</summary>
    public FakeNotificationChannel? Email { get; }

    /// <param name="alertZones">False: the camera has the exclusion zone only, no alert zone.</param>
    /// <param name="path">The dispatcher's path (F3's gate test runs both); today's by default.</param>
    /// <param name="email">Register an e-mail channel too.</param>
    public static async Task<AlertWalk> StartAsync(bool ptzAwayAlerts = false, IReadOnlyList<string>? wake = null, bool alertZones = true,
        NotificationPath path = NotificationPath.Matrix, bool email = false, RulePath rules = RulePath.AlertRules, Action<IServiceCollection>? services = null)
    {
        var push = new FakeNotificationChannel("push");
        FakeNotificationChannel? mail = email ? new FakeNotificationChannel("email") : null;
        ControlHostFixture host = await ControlHostFixture.StartAsync(collection =>
        {
            collection.AddSingleton<INotificationChannel>(push);
            if (mail is not null)
            {
                collection.AddSingleton<INotificationChannel>(mail);
            }

            collection.AddSingleton(new NotificationPathChoice(path));
            collection.AddSingleton(new RulePathChoice(rules));

            // The walk's box is upgraded by the test, step by step: the camera alarms conversion (F8 item 7) and the delivery channels move
            // run when a test asks.
            CountedBox.Held(collection);
            collection.AddSingleton(new DeliveryChannelsChoice(Hold: true));
            services?.Invoke(collection);
        });
        AddCamera(host, "gate", "Gate");
        var layer = new SettingsLayer { DetectionEnabled = true, PtzAwayAlerts = ptzAwayAlerts, DetectionWake = wake ?? DetectorWake.Default };
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", layer);
        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        var exclude = new Zone(ExcludeZone, "Hedge", ZoneKind.ObjectMask, square, [], null, null, "zone-3");
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", alertZones
            ?
            [
                new Zone(GateZone, "the Gate", ZoneKind.Zone, square, ["person"], null, null, "zone-1"),
                new Zone(DriveZone, "Drive", ZoneKind.Zone, square, ["vehicle"], null, null, "zone-2"),
                new Zone(PorchZone, "the Porch", ZoneKind.Zone, square, ["person"], null, null, "zone-4"),
                exclude,
            ]
            : [exclude]));
        DayOneFor(host, "gate");
        return new AlertWalk(host, push, layer, mail);
    }

    /// <summary>
    /// The camera's rules and their filters as day one makes them for zones from before a project decision (one per alert zone, push on, and
    /// "Objects anywhere" for a camera with no zone): saving zones makes none since zones are places, so the walk makes them as the box's
    /// upgrade would.
    /// </summary>
    public static void DayOneFor(ControlHostFixture host, string cameraId)
    {
        AlertRuleStore rules = host.Services.GetRequiredService<AlertRuleStore>();
        AlertRuleInputs inputs = host.Services.GetRequiredService<AlertRuleInputs>();
        IReadOnlyList<Zone> zones = host.Services.GetRequiredService<ZoneStore>().List(cameraId);
        using var random = System.Security.Cryptography.RandomNumberGenerator.Create();
        DayOneResult result = DayOneRules.Make([inputs.Camera(cameraId, zones)], inputs.Users(), () => Bullseye.Security.GlobalIds.New(host.Time.GetUtcNow(), random), rules.List());
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            foreach (Rule rule in result.Rules)
            {
                rules.Insert(connection, transaction, rule);
                FilterSync.Rule(connection, transaction, rule, null, host.Time.GetUtcNow());
            }

            AlertRuleInputs.WriteRows(connection, transaction, result.Rows);
            if (Bullseye.Control.Host.Notifications.SubscriptionSync.Switched(connection, transaction))
            {
                foreach (Rule rule in result.Rules)
                {
                    Bullseye.Control.Host.Notifications.SubscriptionSync.Everyone(connection, transaction, host.Time.GetUtcNow(), rule.Id);
                }
            }

            return 0;
        });
    }

    public static void AddCamera(ControlHostFixture host, string id, string name) =>
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, name, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));

    public string TrackId(int n) => $"{_site}:{AnalysisResultsIngestTests.S1}:{n}";

    /// <summary>The matrix row of the alert rule made from this alert zone: what that zone's alerts push by.</summary>
    public string RuleTrigger(string zoneId) =>
        Host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.FromZoneId == zoneId).MatrixTrigger;

    /// <summary>Changes the rule made from this alert zone, as the rule editor of a later task will.</summary>
    public void EditRule(string zoneId, Func<Rule, Rule> change)
    {
        AlertRuleStore rules = Host.Services.GetRequiredService<AlertRuleStore>();
        Rule rule = rules.List().Single(rule => rule.FromZoneId == zoneId);
        Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            rules.Update(connection, transaction, change(rule));
            return 0;
        });
    }

    /// <summary>The matrix row of the rule "Objects anywhere": what a camera's whole-picture alerts push by while it has no alert zone.</summary>
    public string AnywhereTrigger =>
        Host.Services.GetRequiredService<AlertRuleStore>().List().Single(DayOneRules.IsMadeAnywhere).MatrixTrigger;

    /// <summary>Saves the gate's layer again with these event types switched on or off.</summary>
    public void Switch(params (string Path, bool On)[] kinds) => Save(_layer with { EventRecording = kinds.ToDictionary(kind => kind.Path, kind => kind.On, StringComparer.Ordinal) });

    /// <summary>Saves the gate's layer as given: the walk's layer with whatever the test changed.</summary>
    public void Save(SettingsLayer layer) => Assert.True(Host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", layer).IsSaved);

    /// <summary>The walk's layer for the gate, to change and <see cref="Save"/>.</summary>
    public SettingsLayer Layer => _layer;

    /// <summary>One change of track <paramref name="n"/>, as the AI host sends it; <paramref name="entered"/> are the zones its ground point entered since the last.</summary>
    public TrackChange Track(string phase, int n, string label = "person", string[]? entered = null, bool ended = false, bool ptzAway = false)
    {
        DateTimeOffset now = Host.Time.GetUtcNow();
        var change = new TrackChange
        {
            CameraId = "gate",
            TrackId = TrackId(n),
            Phase = phase,
            Label = label,
            MaxScore = 0.8,
            StartUnixMs = _start.ToUnixTimeMilliseconds(),
            EndUnixMs = ended ? now.ToUnixTimeMilliseconds() : 0,
            BoxPath = ByteString.CopyFrom([(byte)n]),
            GroundPointPath = ByteString.CopyFrom([9]),
            BestFrameAtUnixMs = _start.AddSeconds(1).ToUnixTimeMilliseconds(),
            BestFrameJpeg = phase == "confirmed" ? ByteString.CopyFrom([0xff, 0xd8, 0xff, 0xe0, (byte)n]) : ByteString.Empty,
            Model = "yolo11n",
            ModelVersion = "2026.10",
            PtzAway = ptzAway,
        };
        foreach (string zone in entered ?? [])
        {
            change.EnteredNow.Add(zone);
            change.Zones.Add(new ZoneVisit { ZoneId = zone, InUnixMs = now.ToUnixTimeMilliseconds() });
        }

        return change;
    }

    /// <summary>Applies the changes, then hands every change they put on the bus to the dispatcher, in order.</summary>
    public async Task WalkAsync(params TrackChange[] changes)
    {
        AnalysisResultsIngest ingest = Host.Services.GetRequiredService<AnalysisResultsIngest>();
        foreach (TrackChange change in changes)
        {
            ingest.Apply(new AnalysisResult { Track = change });
        }

        await DeliverAsync();
    }

    /// <summary>A change of an event the test made (a system event, a camera's), kept in the log and handed to the dispatcher.</summary>
    public async Task HandleAsync(EventChange change)
    {
        if (Host.Events.Find(change.Event.Id) is null)
        {
            Host.Events.Insert(change.Event);
        }
        else
        {
            Host.Events.Update(change.Event);
        }

        await Host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(change, CancellationToken.None);
    }

    /// <summary>A camera event that starts now, handed to the dispatcher.</summary>
    public async Task RaiseAsync(string source, string kind, string camera)
    {
        DateTimeOffset now = Host.Time.GetUtcNow();
        var e = new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "The camera says so.", new Dictionary<string, string>());
        Host.Events.Insert(e);
        await Host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(new EventChange(e, EventPhase.Started), CancellationToken.None);
    }

    public ObjectRow ObjectOf(int n) => Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", TrackId(n), _start)!;

    public BoxEvent EventOf(int n) => Host.Events.Find(ObjectOf(n).EventId!)!;

    public string SeverityOf(int n)
    {
        ObjectRow row = ObjectOf(n);
        ReviewItemRow item = Host.Services.GetRequiredService<ObjectStore>().ItemsAround("gate", row.Start).AtOrBefore!;
        Assert.Equal(row.ReviewItemId, item.Id);
        return item.Severity;
    }

    public async ValueTask DisposeAsync()
    {
        _subscription.Dispose();
        await Host.DisposeAsync();
    }

    /// <summary>Waits for a marker published after the walk, so that every change before it has reached the list, then dispatches them.</summary>
    private async Task DeliverAsync()
    {
        DateTimeOffset now = Host.Time.GetUtcNow();
        var marker = new BoxEvent(EventIds.New(now, Random), "test_marker", "marker", null, EventSeverity.Info, now, null, "-", new Dictionary<string, string>());
        Host.Services.GetRequiredService<IEventBus>().Publish(new EventChange(marker, EventPhase.Started));
        EventChange[] taken;
        lock (_changes)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            while (!_changes.Any(change => change.Event.Id == marker.Id))
            {
                TimeSpan left = limit - DateTime.UtcNow;
                Assert.True(left > TimeSpan.Zero && Monitor.Wait(_changes, left), "The bus did not deliver the walk's changes.");
            }

            taken = [.. _changes.TakeWhile(change => change.Event.Id != marker.Id)];
            _changes.Clear();
        }

        NotificationDispatcher dispatcher = Host.Services.GetRequiredService<NotificationDispatcher>();
        foreach (EventChange change in taken)
        {
            await dispatcher.HandleAsync(change, CancellationToken.None);
        }
    }
}
