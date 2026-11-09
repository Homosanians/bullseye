using Bullseye.Control.Domain.Filters;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// Whether a filter can notify about one camera (a camera's Notifications tab), read from the filter alone, as the dispatcher
/// lets notices through (<c>NotificationDispatcher.NoticingOf</c>): a system filter by its trigger alone, so one about a camera (offline, back
/// online, a camera event's own row) notifies about every camera and the box-wide ones about none; any other filter by its camera conditions,
/// each AND group's own and an OR group's when any of its groups lets the camera through (Camera alarms' group per list). Every other
/// condition is about the event, not the camera, so it is taken as one the camera's events may pass. Conditions this release cannot read
/// match nothing, so they notify about nothing.
/// </summary>
public static class CameraNoticeReach
{
    public static bool MayNotifyAbout(Filter filter, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(cameraId);
        if (SystemFilters.TriggerOf(filter.BuiltIn) is { } trigger)
        {
            return NotificationTriggers.IsAboutACamera(trigger);
        }

        return filter.Conditions is { } conditions && GroupMay(conditions.All, cameraId);
    }

    private static bool GroupMay(IReadOnlyList<FilterCondition> group, string cameraId) =>
        group.All(condition => condition switch
        {
            CameraCondition camera => Picks.In(camera.Cameras, cameraId),
            AnyOfCondition any => any.Groups.Any(inner => GroupMay(inner, cameraId)),
            _ => true,
        });
}
