using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// Whether a filter can notify about one camera (a camera's Notifications tab), read from the filter and the camera's zones
/// as the dispatcher lets notices through (<c>NotificationDispatcher.NoticingOf</c>):
/// <list type="bullet">
/// <item>a system filter by its trigger alone: one about a camera (offline, back online, a camera event's own row) about every camera, the
/// box-wide ones about none;</item>
/// <item>a filter an alert rule made, whose rule does not push (<paramref name="rulePushOff"/>), about none;</item>
/// <item>any other by its conditions, each AND group's and an OR group's when any of its groups lets the camera through (Camera alarms' group
/// per list): a camera condition by its lists; a zone, dwell, moving or count condition that names zones only when the camera has one of
/// them, by id or by name (a zone condition that takes the whole frame while a PTZ camera is away, or one of no zones, ties to no camera; a
/// count of no zones never passes). Every other condition is about the event, not the camera, so the camera's events may pass it.</item>
/// </list>
/// Conditions this release cannot read match nothing, so they notify about nothing. Lines are not stored per camera (a crossing names its
/// line in the event), so a line condition never leaves a camera out: the answer may list too much, never too little.
/// </summary>
public static class CameraNoticeReach
{
    /// <param name="cameraZones">The camera's zones; others' are ignored.</param>
    public static bool MayNotifyAbout(Filter filter, string cameraId, IReadOnlyCollection<FilterZone> cameraZones, bool rulePushOff = false)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(cameraZones);
        if (SystemFilters.TriggerOf(filter.BuiltIn) is { } trigger)
        {
            return NotificationTriggers.IsAboutACamera(trigger);
        }

        FilterZone[] zones = [.. cameraZones.Where(zone => zone.CameraId == cameraId)];
        return !rulePushOff && filter.Conditions is { } conditions && GroupMay(conditions.All, cameraId, zones);
    }

    private static bool GroupMay(IReadOnlyList<FilterCondition> group, string cameraId, FilterZone[] zones) =>
        group.All(condition => condition switch
        {
            CameraCondition camera => Picks.In(camera.Cameras, cameraId),
            AnyOfCondition any => any.Groups.Any(inner => GroupMay(inner, cameraId, zones)),
            ZoneCondition zone => zone.Zones.Include.Count == 0 || zone.WholeFrameWhenPtzAway || Has(zones, zone.Zones.Include),
            DwellCondition dwell => dwell.Zones.Count == 0 || Has(zones, dwell.Zones),
            MovingCondition moving => moving.Zones.Count == 0 || moving.WholeFrameWhenPtzAway || Has(zones, moving.Zones),
            CountCondition count => Has(zones, count.Zones),
            _ => true,
        });

    /// <summary>The camera has one of the zones picked, by id, or by name as <see cref="FilterContext.ZoneIds"/> reads one.</summary>
    private static bool Has(FilterZone[] zones, IReadOnlyList<ZonePick> picks) =>
        picks.Any(pick => zones.Any(zone => pick.Id is { } id
            ? zone.ZoneId == id
            : string.Equals(zone.Name, pick.Name, StringComparison.OrdinalIgnoreCase)));
}
