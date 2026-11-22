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

    /// <summary>The gate has the Porch (z-porch); the yard has the Lawn (z-lawn).</summary>
    private static readonly FilterZone[] Zones = [new("gate", "z-porch", "Porch"), new("yard", "z-lawn", "Lawn")];

    private static bool May(Filter filter, string camera, bool rulePushOff = false) => CameraNoticeReach.MayNotifyAbout(filter, camera, Zones, rulePushOff);

    private static Filter With(params FilterCondition[] all) => Of(new FilterConditions(all));

    [Fact]
    public void A_filter_with_no_camera_condition_notifies_about_every_camera()
    {
        Assert.True(May(Of(FilterConditions.Everything), "gate"));
        Assert.True(May(Of(new([new LabelCondition(Pick.Only("person"), null)])), "gate"));
    }

    [Fact]
    public void A_camera_condition_includes_and_leaves_out()
    {
        Filter gate = Of(new([new CameraCondition(Pick.Only("gate"))]));
        Filter notYard = Of(new([new CameraCondition(new Pick<string>([], ["yard"]))]));

        Assert.True(May(gate, "gate"));
        Assert.False(May(gate, "yard"));
        Assert.True(May(notYard, "gate"));
        Assert.False(May(notYard, "yard"));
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

        Assert.True(May(alarms, "gate"));
        Assert.True(May(alarms, "door"));
        Assert.False(May(alarms, "yard"));
    }

    [Fact]
    public void A_camera_condition_beside_an_or_group_still_holds()
    {
        Filter both = Of(new(
        [
            new CameraCondition(Pick.Only("gate")),
            new AnyOfCondition([[new CameraCondition(Pick.Only("gate"))], [new CameraCondition(Pick.Only("yard"))]]),
        ]));

        Assert.True(May(both, "gate"));
        Assert.False(May(both, "yard"));
    }

    [Fact]
    public void Conditions_this_release_cannot_read_notify_about_nothing() =>
        Assert.False(May(Of(null), "gate"));

    [Fact]
    public void A_system_filter_notifies_about_a_camera_only_for_a_trigger_about_one()
    {
        Assert.True(May(System(NotificationTriggers.CameraOffline), "gate"));
        Assert.True(May(System(NotificationTriggers.CameraOnline), "gate"));
        Assert.False(May(System(NotificationTriggers.RecorderUnreachable), "gate"));
        Assert.False(May(System(NotificationTriggers.BullseyeOffline), "gate"));
        Assert.False(May(System(NotificationTriggers.StorageProblem), "gate"));
    }

    [Fact]
    public void A_zone_picked_by_id_or_by_name_ties_a_filter_to_the_camera_that_has_it()
    {
        Filter byId = With(new ZoneCondition(Pick.Only(ZonePick.ById("z-porch"))));
        Filter byName = With(new ZoneCondition(Pick.Only(ZonePick.ByName("porch"))));
        Filter nowhere = With(new ZoneCondition(Pick.Only(ZonePick.ByName("Gantry"))));
        Filter leftOutOnly = With(new ZoneCondition(new Pick<ZonePick>([], [ZonePick.ById("z-porch")])));
        Filter ptzAway = With(new ZoneCondition(Pick.Only(ZonePick.ById("z-porch")), WholeFrameWhenPtzAway: true));

        Assert.True(May(byId, "gate"));
        Assert.False(May(byId, "yard"));
        Assert.True(May(byName, "gate"));
        Assert.False(May(byName, "yard"));
        Assert.False(May(nowhere, "gate"));
        Assert.True(May(leftOutOnly, "yard"));
        // The whole frame while a PTZ camera is turned is the zone's own camera's: it ties to the same cameras.
        Assert.True(May(ptzAway, "gate"));
        Assert.False(May(ptzAway, "yard"));
    }

    [Fact]
    public void Dwell_moving_and_count_tie_a_filter_to_the_cameras_of_their_zones()
    {
        ZonePick[] porch = [ZonePick.ById("z-porch")];

        Assert.True(May(With(new DwellCondition(porch, 30)), "gate"));
        Assert.False(May(With(new DwellCondition(porch, 30)), "yard"));
        Assert.True(May(With(new DwellCondition([], 30)), "yard"));
        Assert.True(May(With(new MovingCondition(porch)), "gate"));
        Assert.False(May(With(new MovingCondition(porch)), "yard"));
        Assert.True(May(With(new MovingCondition([])), "yard"));
        Assert.True(May(With(new CountCondition([ZonePick.ByName("Lawn")], 2)), "yard"));
        Assert.False(May(With(new CountCondition([ZonePick.ByName("Lawn")], 2)), "gate"));
        // A count of no zones has no visits to count: it never passes.
        Assert.False(May(With(new CountCondition([], 2)), "gate"));
    }

    [Fact]
    public void A_zone_in_one_group_of_an_or_leaves_the_other_groups_their_cameras()
    {
        Filter either = With(new AnyOfCondition([[new ZoneCondition(Pick.Only(ZonePick.ById("z-porch")))], [new CameraCondition(Pick.Only("yard"))]]));

        Assert.True(May(either, "gate"));
        Assert.True(May(either, "yard"));
        Assert.False(May(either, "door"));
    }

    [Fact]
    public void A_line_never_leaves_a_camera_out_as_lines_are_not_kept_per_camera() =>
        Assert.True(May(With(new LineCrossedCondition(Pick.Only("Gate line"))), "yard"));

    [Fact]
    public void A_filter_whose_alert_rule_does_not_push_notifies_about_nothing()
    {
        Assert.False(May(Of(FilterConditions.Everything), "gate", rulePushOff: true));
        // A system filter is told by its trigger, never by a rule.
        Assert.True(May(System(NotificationTriggers.CameraOffline), "gate", rulePushOff: true));
    }
}
