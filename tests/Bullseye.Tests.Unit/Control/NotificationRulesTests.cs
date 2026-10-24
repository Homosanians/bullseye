using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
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
        // Q20. Admins: offline by push and e-mail, back online by push, the recorder and storage by push and e-mail.
        IReadOnlyList<RuleSetting> admin = NotificationRules.Defaults(isAdmin: true);
        Assert.Equal(NotificationTriggers.All, admin.Select(rule => rule.Trigger));
        Assert.Equal(new RuleSetting("camera_offline", true, true), admin[0]);
        Assert.Equal(new RuleSetting("camera_online", true, false), admin[1]);
        Assert.Equal(new RuleSetting("recorder_unreachable", true, true), admin[2]);
        Assert.Equal(new RuleSetting("storage_problem", true, true), admin[3]);

        // Everyone else: a camera offline by push, and nothing more.
        IReadOnlyList<RuleSetting> user = NotificationRules.Defaults(isAdmin: false);
        Assert.Equal(NotificationTriggers.All, user.Select(rule => rule.Trigger));
        Assert.Equal([new RuleSetting("camera_offline", true, false)], user.Where(rule => rule.Push || rule.Email));
    }

    [Fact]
    public void A_camera_coming_back_is_the_camera_online_trigger()
    {
        BoxEvent offline = Event(SystemEventKinds.CameraOffline, "gate");
        BoxEvent back = offline with { EndUtc = Start.AddMinutes(4) };

        Assert.Equal("camera_offline", NotificationRules.TriggerOf(new EventChange(offline, EventPhase.Started)));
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
        // Q3: the one box-wide event everyone is told of.
        Assert.True(NotificationRules.MayReceive(User.Viewer("a", CameraScope.NoneExcept("gate")), NotificationTriggers.RecorderUnreachable, null));
        Assert.True(NotificationRules.MayReceive(User.Admin("root"), NotificationTriggers.RecorderUnreachable, null));
    }

    [Fact]
    public void The_coalescer_sends_one_notice_in_five_minutes_and_counts_the_rest_into_the_next()
    {
        var coalescer = new NoticeCoalescer();

        Assert.Equal(new CoalesceDecision(true, 0), coalescer.Offer("u", "camera_offline", "gate", Start));
        Assert.Equal(new CoalesceDecision(false, 0), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(1)));
        Assert.Equal(new CoalesceDecision(false, 0), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(4)));
        Assert.Equal(new CoalesceDecision(true, 2), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(5)));
        Assert.Equal(new CoalesceDecision(false, 0), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(6)));
        Assert.Equal(new CoalesceDecision(true, 1), coalescer.Offer("u", "camera_offline", "gate", Start.AddMinutes(10)));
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
}
