using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Notifications;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class NoticeTextsTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Start = new(2026, 10, 13, 13, 5, 0, TimeSpan.Zero);

    private static BoxEvent Offline(DateTimeOffset? end = null) =>
        new("0000000000000000000000000001", EventSources.System, SystemEventKinds.CameraOffline, "gate", EventSeverity.Warning, Start, end, "Gate stopped sending video.", new Dictionary<string, string>());

    [Fact]
    public void Durations_read_in_minutes_or_hours_and_minutes()
    {
        Assert.Equal("under 1 min", NoticeTexts.Duration(TimeSpan.FromSeconds(40)));
        Assert.Equal("4 min", NoticeTexts.Duration(TimeSpan.FromMinutes(4).Add(TimeSpan.FromSeconds(50))));
        Assert.Equal("1 h", NoticeTexts.Duration(TimeSpan.FromMinutes(60)));
        Assert.Equal("2 h 5 min", NoticeTexts.Duration(TimeSpan.FromMinutes(125)));
    }

    [Fact]
    public void Times_are_in_the_boxs_zone_and_clock_not_the_machines()
    {
        TimeZoneInfo? tokyo = SettingTimeZones.Find("Asia/Tokyo");
        Assert.NotNull(tokyo);

        Assert.Equal("13:05", NoticeTexts.Clock(Start, Utc, ClockFormat.H24));
        Assert.Equal("22:05", NoticeTexts.Clock(Start, tokyo, ClockFormat.H24));
        Assert.Equal("1:05 PM", NoticeTexts.Clock(Start, Utc, ClockFormat.H12));
        Assert.Equal("10:05 PM", NoticeTexts.Clock(Start, tokyo, ClockFormat.H12));
    }

    [Fact]
    public void The_texts_are_plain_words_with_the_cameras_name()
    {
        Notice offline = NoticeTexts.For("camera_offline", Offline(), EventPhase.Started, "Front Gate", Utc, ClockFormat.H24, folded: 0);
        Notice back = NoticeTexts.For("camera_online", Offline(Start.AddMinutes(4)), EventPhase.Ended, "Front Gate", Utc, ClockFormat.H24, folded: 0);
        BoxEvent recorderEvent = Offline() with { Kind = SystemEventKinds.RecorderUnreachable, CameraId = null };
        Notice recorder = NoticeTexts.For("recorder_unreachable", recorderEvent, EventPhase.Started, string.Empty, Utc, ClockFormat.H12, folded: 0);
        Notice storage = NoticeTexts.For("storage_problem", Offline() with { Kind = SystemEventKinds.StorageProblem, CameraId = null, Message = "The disk is full." }, EventPhase.Started, string.Empty, Utc, ClockFormat.H24, folded: 0);

        Notice token = NoticeTexts.For("access_token_expiring", Offline() with { Kind = SystemEventKinds.AccessTokenExpiring, CameraId = null, Message = "The access token Dashboard stops working on 1 November 2026." }, EventPhase.Started, string.Empty, Utc, ClockFormat.H24, folded: 0);

        Assert.Equal(("Front Gate is offline", "No video since 13:05.", "#/devices/gate"), (offline.Title, offline.Body, offline.Path));
        Assert.Equal(("Front Gate is recording again", "The problem lasted 4 min, no footage lost.", "#/devices/gate"), (back.Title, back.Body, back.Path));
        Assert.Equal(("The recorder is not answering", "Since 1:05 PM. Recording may still be running.", "#/live"), (recorder.Title, recorder.Body, recorder.Path));
        Assert.Equal(("Storage needs attention", "The disk is full.", "#/settings/storage"), (storage.Title, storage.Body, storage.Path));
        Assert.Equal(("An access token expires soon", "The access token Dashboard stops working on 1 November 2026.", "#/settings/api"), (token.Title, token.Body, token.Path));
    }

    private static BoxEvent Problem(string kind, EventSeverity severity, DateTimeOffset? end, params (string Key, string Value)[] data) =>
        Offline(end) with { Kind = kind, Severity = severity, Data = data.ToDictionary(item => item.Key, item => item.Value) };

    private static Notice Text(string trigger, BoxEvent e, Func<string, string>? nameOf = null) =>
        NoticeTexts.For(trigger, e, e.EndUtc is null ? EventPhase.Updated : EventPhase.Ended, "Depot", Utc, ClockFormat.H24, folded: 0, nameOf);

    [Fact]
    public void RecoveryNamesDurationAndLoss()
    {
        BoxEvent ended = Problem(SystemEventKinds.CameraOffline, EventSeverity.Error, Start.AddMinutes(97), (HealthData.LostSeconds, "5280"), (HealthData.Recorded, "main"));
        Notice back = Text(NotificationTriggers.CameraOnline, ended);

        Assert.Equal("Depot is recording again", back.Title);
        Assert.Equal("The problem lasted 1 h 37 min, 1 h 28 min of main-stream footage lost.", back.Body);

        Notice dropped = Text(NotificationTriggers.CameraOnline, ended with { Data = new Dictionary<string, string>(ended.Data) { [HealthData.Count] = "14" } });
        Assert.Equal("The problem lasted 1 h 37 min, 1 h 28 min of main-stream footage lost. It dropped 14 times.", dropped.Body);
    }

    [Fact]
    public void The_health_notices_have_their_own_words()
    {
        Notice notRecording = Text(NotificationTriggers.CameraStreamDown, Problem(SystemEventKinds.CameraStreamDown, EventSeverity.Error, null, (HealthData.Role, "main")));
        Assert.Equal(("Depot is not recording", "The main stream sends no video; the other stream still does."), (notRecording.Title, notRecording.Body));

        Notice detection = Text(NotificationTriggers.CameraStreamDown, Problem(SystemEventKinds.CameraStreamDown, EventSeverity.Warning, null, (HealthData.Role, "sub"), (HealthData.DetectionOnly, "true")));
        Assert.Equal(("Depot: the detection stream is down", "No video from it since 13:05."), (detection.Title, detection.Body));

        Notice degraded = Text(NotificationTriggers.RecordingDegraded, Problem(SystemEventKinds.RecordingDegraded, EventSeverity.Warning, null, (HealthData.Dropping, "true")));
        Assert.Equal(("Depot: recording low quality only", "The main stream keeps dropping; the sub stream is recorded."), (degraded.Title, degraded.Body));

        Notice flapping = Text(NotificationTriggers.CameraStreamFlapping, Problem(SystemEventKinds.CameraStreamFlapping, EventSeverity.Warning, null, (HealthData.Role, "main"), (HealthData.Drops, "4"), (HealthData.FlapWindow, "600")));
        Assert.Equal(("Depot: the main stream keeps dropping", "4 drops in the last 10 min."), (flapping.Title, flapping.Body));

        Notice gaps = Text(NotificationTriggers.RecordingGaps, Problem(SystemEventKinds.RecordingGaps, EventSeverity.Warning, null, (HealthData.LostSeconds, "300")));
        Assert.Equal(("Depot: recording has gaps", "5 min missing in the last hour."), (gaps.Title, gaps.Body));

        Notice streamBack = Text(NotificationTriggers.CameraStreamDownEnded, Problem(SystemEventKinds.CameraStreamDown, EventSeverity.Warning, Start.AddMinutes(4), (HealthData.Role, "sub")));
        Assert.Equal("Depot: the sub stream is back", streamBack.Title);

        BoxEvent group = Problem(SystemEventKinds.CamerasDownTogether, EventSeverity.Error, null, (HealthData.Members, "a,b,c")) with { CameraId = null };
        Notice together = Text(NotificationTriggers.CamerasDownTogether, group);
        Assert.Equal(("3 cameras lost their streams at once", "The network between the server and the cameras is the likely cause."), (together.Title, together.Body));

        BoxEvent groupEnded = group with { EndUtc = Start.AddMinutes(90), Data = new Dictionary<string, string> { [HealthData.Members] = "a,b", [HealthData.MemberLost] = "a:5280,b:6840" } };
        Notice backTogether = Text(NotificationTriggers.CamerasDownTogetherEnded, groupEnded, id => id == "a" ? "Gate" : "Yard");
        Assert.Equal(("2 cameras are back", "Gate lost 1 h 28 min, Yard lost 1 h 54 min."), (backTogether.Title, backTogether.Body));
    }

    [Fact]
    public void A_groups_end_counts_and_names_only_the_cameras_back()
    {
        BoxEvent ended = Problem(SystemEventKinds.CamerasDownTogether, EventSeverity.Error, Start.AddMinutes(30),
            (HealthData.Members, "a,b,c"), (HealthData.MemberLost, "a:600,b:60")) with
        { CameraId = null };
        string Name(string id) => id == "a" ? "Gate" : id == "b" ? "Yard" : "Door";

        Notice back = Text(NotificationTriggers.CamerasDownTogetherEnded, ended, Name);
        Assert.Equal(("2 cameras are back", "Gate lost 10 min, Yard lost 1 min."), (back.Title, back.Body));

        // As a viewer who sees only the Gate reads it.
        BoxEvent seen = ended with { Data = new Dictionary<string, string> { [HealthData.Members] = "a", [HealthData.MemberLost] = "a:600" } };
        Assert.Equal("Gate is back", Text(NotificationTriggers.CamerasDownTogetherEnded, seen, Name).Title);
    }

    [Fact]
    public void NoMiddleDotInNotices()
    {
        string[] triggers =
        [
            NotificationTriggers.CameraStreamDown, NotificationTriggers.CameraStreamDownEnded, NotificationTriggers.CameraStreamFlapping,
            NotificationTriggers.CameraStreamFlappingEnded, NotificationTriggers.RecordingDegraded, NotificationTriggers.RecordingDegradedEnded,
            NotificationTriggers.RecordingGaps, NotificationTriggers.RecordingGapsEnded, NotificationTriggers.CamerasDownTogether,
            NotificationTriggers.CamerasDownTogetherEnded, NotificationTriggers.CameraOffline, NotificationTriggers.CameraOnline,
        ];
        foreach (EventSeverity severity in new[] { EventSeverity.Error, EventSeverity.Warning })
        {
            foreach (string trigger in triggers)
            {
                BoxEvent e = Problem(SystemEventKinds.CameraStreamDown, severity, trigger.EndsWith("_ended", StringComparison.Ordinal) || trigger == NotificationTriggers.CameraOnline ? Start.AddMinutes(9) : null,
                    (HealthData.Count, "3"), (HealthData.LostSeconds, "120"), (HealthData.Members, "a,b"), (HealthData.MemberLost, "a:60,b:0"));
                Notice notice = Text(trigger, e);
                Assert.DoesNotContain('·', notice.Title);
                Assert.DoesNotContain('·', notice.Body);
            }
        }
    }

    [Theory]
    [InlineData("lost_power", null, "13:05–13:11: lost power.")]
    [InlineData("updated", "1.0.0+bbb", "13:05–13:11: updated.")]
    [InlineData("stopped", null, "13:05–13:11: stopped.")]
    [InlineData("stopped_unexpectedly", null, "13:05–13:11: stopped unexpectedly.")]
    public void The_outage_notice_says_when_and_why(string reason, string? version, string body)
    {
        var data = new Dictionary<string, string> { ["reason"] = reason };
        if (version is not null)
        {
            data["to_version"] = version;
        }

        BoxEvent outage = Offline(Start.AddMinutes(6)) with { Kind = SystemEventKinds.BullseyeOffline, CameraId = null, Data = data };
        Notice notice = NoticeTexts.For("bullseye_offline", outage, EventPhase.Ended, string.Empty, Utc, ClockFormat.H24, folded: 0);

        Assert.Equal(("Bullseye was down", body, "#/live"), (notice.Title, notice.Body, notice.Path));
    }

    [Fact]
    public void Held_notices_are_counted_into_the_title()
    {
        Notice notice = NoticeTexts.For("camera_offline", Offline(), EventPhase.Started, "Front Gate", Utc, ClockFormat.H24, folded: 3);

        Assert.Equal("Front Gate is offline (and 3 more)", notice.Title);
    }

    [Fact]
    public void The_test_notice_has_its_own_words()
    {
        Notice notice = NoticeTexts.Test(Start);

        Assert.Equal("Test notification", notice.Title);
        Assert.Equal("Notifications from Bullseye reach this device.", notice.Body);
        Assert.Null(notice.Image);
    }

    [Fact]
    public void A_camera_event_notice_shows_the_still_of_the_same_moment_the_app_shows()
    {
        BoxEvent person = new("0000000000000000000000000002", CameraEventSources.ProfileM, "person", "gate", EventSeverity.Info, Start, Start.AddSeconds(30), "Person.", new Dictionary<string, string>());
        Notice notice = NoticeTexts.For(NotificationTriggers.CameraOffline, Offline(), EventPhase.Started, "Gate", Utc, ClockFormat.H24, 0);

        Notice shown = NoticeTexts.WithStill(notice, person, stillReady: true);

        long moment = StillMoment.Of(Start, Start.AddSeconds(30));
        Assert.Equal(Start.AddSeconds(2).ToUnixTimeMilliseconds(), moment);
        Assert.Equal($"api/v1/devices/gate/footage/still?at={moment}&stream=sub", shown.Image);
    }

    [Fact]
    public void A_still_that_is_not_ready_yet_sends_the_notice_without_a_picture()
    {
        Notice notice = NoticeTexts.For(NotificationTriggers.CameraOffline, Offline(), EventPhase.Started, "Gate", Utc, ClockFormat.H24, 0);

        Notice shown = NoticeTexts.WithStill(notice, Offline(), stillReady: false);

        Assert.Null(shown.Image);
        Assert.Equal(notice.Title, shown.Title);
        Assert.Equal(notice.Body, shown.Body);
    }

    [Fact]
    public void The_ten_camera_event_texts_are_pinned()
    {
        (string Trigger, string Title, string Body)[] expected =
        [
            ("onvif_profile_t.motion", "Front Gate: motion", "At 13:05."),
            ("onvif_profile_t.tamper", "Front Gate: tamper", "At 13:05. The camera says it was covered, moved or blurred."),
            ("onvif_profile_t.audio_alarm", "Front Gate: loud sound", "At 13:05."),
            ("onvif_profile_t.io_input", "Front Gate: input", "At 13:05. A wired input changed."),
            ("onvif_profile_m.person", "Front Gate: person", "At 13:05."),
            ("onvif_profile_m.vehicle", "Front Gate: vehicle", "At 13:05."),
            ("onvif_profile_m.face", "Front Gate: face", "At 13:05."),
            ("onvif_profile_m.plate", "Front Gate: licence plate", "At 13:05."),
            ("onvif_profile_m.line_cross", "Front Gate: line crossed", "At 13:05."),
            ("onvif_profile_m.intrusion", "Front Gate: someone in a protected area", "At 13:05."),
        ];

        foreach ((string trigger, string title, string body) in expected)
        {
            int dot = trigger.IndexOf('.', StringComparison.Ordinal);
            BoxEvent e = Offline() with { Source = trigger[..dot], Kind = trigger[(dot + 1)..] };
            Notice notice = NoticeTexts.For(trigger, e, EventPhase.Started, "Front Gate", Utc, ClockFormat.H24, folded: 0);
            Assert.Equal(title, notice.Title);
            Assert.Equal(body, notice.Body);
            Assert.Equal("#/events?event=0000000000000000000000000001", notice.Path);
        }

        Assert.Equal(10, expected.Length);
    }

    [Fact]
    public void A_detector_alert_and_a_list_match_open_their_events_preview_and_a_camera_notice_keeps_its_camera()
    {
        static BoxEvent Detection(Dictionary<string, string> data) =>
            new("0000000000000000000000000007", AnalysisSources.ServerAnalytics, "person", "gate", EventSeverity.Info, Start, null, "Detector: person", data);
        const string Opens = "#/events?event=0000000000000000000000000007";

        Dictionary<string, string> zoned = new() { [AlertData.Zone] = "z1", [AlertData.ZoneName] = "the Gate" };
        Dictionary<string, string> noZone = new() { [AlertData.NoAlertZone] = "true" };
        Dictionary<string, string> wholeFrame = new() { [AlertData.Zone] = AlertRule.WholeFrame };
        Dictionary<string, string> ruled = new() { [AlertData.RuleTrigger] = Bullseye.Control.Domain.Alerts.MatchTriggers.Enters, [AlertData.RuleZoneNames] = "the Gate" };
        foreach (Dictionary<string, string> data in new[] { zoned, noZone, wholeFrame })
        {
            Assert.Equal(Opens, NoticeTexts.For("server_analytics.person", Detection(data), EventPhase.Updated, "Gate", Utc, ClockFormat.H24, 0).Path);
        }

        Assert.Equal(Opens, NoticeTexts.For(Bullseye.Control.Domain.Alerts.AlertRule.TriggerPrefix + "r1", Detection(ruled), EventPhase.Updated, "Gate", Utc, ClockFormat.H24, 0).Path);
        Assert.Equal(Opens, NoticeTexts.ListMatch(NotificationTriggers.ListMatchPrefix + "l1", Detection([]), EventPhase.Started, "Banned", "Gate", Utc, ClockFormat.H24, null, crop: null).Path);
        Assert.Equal("#/events?event=a%2Fb", NoticeTexts.EventPath("a/b"));
        Assert.Equal("#/devices/gate", NoticeTexts.For(NotificationTriggers.CameraOffline, Offline(), EventPhase.Started, "Gate", Utc, ClockFormat.H24, 0).Path);
    }
}
