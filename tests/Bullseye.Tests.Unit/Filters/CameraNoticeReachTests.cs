using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// Which filters can notify about one camera (the camera's Notifications tab): what the dispatcher lets through, read from
/// the filter alone. A system filter by its trigger; any other by its camera conditions, an OR group's own included.
/// </summary>
public sealed class CameraNoticeReachTests
{
    private static Filter Of(FilterConditions? conditions, string? builtIn = null) =>
        new("f1", "A filter", null, FilterVisibility.Public, builtIn, conditions, 1, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static Filter System(string trigger) => Of(SystemFilters.ConditionsOf(trigger), SystemFilters.BuiltInOf(trigger));

    [Fact]
    public void A_filter_with_no_camera_condition_notifies_about_every_camera()
    {
        Assert.True(CameraNoticeReach.MayNotifyAbout(Of(FilterConditions.Everything), "gate"));
        Assert.True(CameraNoticeReach.MayNotifyAbout(Of(new([new LabelCondition(Pick.Only("person"), null)])), "gate"));
    }

    [Fact]
    public void A_camera_condition_includes_and_leaves_out()
    {
        Filter gate = Of(new([new CameraCondition(Pick.Only("gate"))]));
        Filter notYard = Of(new([new CameraCondition(new Pick<string>([], ["yard"]))]));

        Assert.True(CameraNoticeReach.MayNotifyAbout(gate, "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(gate, "yard"));
        Assert.True(CameraNoticeReach.MayNotifyAbout(notYard, "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(notYard, "yard"));
    }

    [Fact]
    public void An_or_group_notifies_about_the_cameras_of_any_of_its_groups()
    {
        // Camera alarms with lists of the cameras' own: a group per list (CameraAlarmsPlan).
        Filter alarms = Of(new(
        [
            new AnyOfCondition(
            [
                [new CameraCondition(Pick.Only("gate")), new SourceCondition(Pick.Only("onvif_profile_t"))],
                [new CameraCondition(Pick.Only("door")), new KindCondition(Pick.Only("motion"))],
            ]),
        ]));

        Assert.True(CameraNoticeReach.MayNotifyAbout(alarms, "gate"));
        Assert.True(CameraNoticeReach.MayNotifyAbout(alarms, "door"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(alarms, "yard"));
    }

    [Fact]
    public void A_camera_condition_beside_an_or_group_still_holds()
    {
        Filter both = Of(new(
        [
            new CameraCondition(Pick.Only("gate")),
            new AnyOfCondition([[new CameraCondition(Pick.Only("gate"))], [new CameraCondition(Pick.Only("yard"))]]),
        ]));

        Assert.True(CameraNoticeReach.MayNotifyAbout(both, "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(both, "yard"));
    }

    [Fact]
    public void Conditions_this_release_cannot_read_notify_about_nothing() =>
        Assert.False(CameraNoticeReach.MayNotifyAbout(Of(null), "gate"));

    [Fact]
    public void A_system_filter_notifies_about_a_camera_only_for_a_trigger_about_one()
    {
        Assert.True(CameraNoticeReach.MayNotifyAbout(System(NotificationTriggers.CameraOffline), "gate"));
        Assert.True(CameraNoticeReach.MayNotifyAbout(System(NotificationTriggers.CameraOnline), "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(System(NotificationTriggers.RecorderUnreachable), "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(System(NotificationTriggers.BullseyeOffline), "gate"));
        Assert.False(CameraNoticeReach.MayNotifyAbout(System(NotificationTriggers.StorageProblem), "gate"));
    }
}
