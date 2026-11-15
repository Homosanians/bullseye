using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// Which filters refer to a zone: the zone editor's "Used by". A filter refers to a zone when any of its conditions picks it,
/// to include or to leave out, inside an OR group too: an In zone condition, or a fact's zones (stays, moving, first step, count). A pick by
/// id names that one zone; a pick by name names every zone of that name, whatever its case, on the cameras the filter covers (a camera
/// condition of the filter's own that leaves this camera out means it is not covered).
/// </summary>
public static class ZoneUses
{
    /// <summary>True when the filter's conditions pick this zone of this camera.</summary>
    public static bool Refers(FilterConditions? conditions, string cameraId, Zone zone)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(zone);
        if (conditions is null)
        {
            return false;
        }

        bool covered = conditions.All.OfType<CameraCondition>().All(camera => Picks.In(camera.Cameras, cameraId));
        return PicksOf(conditions.All).Any(pick => pick.Id is not null ? pick.Names(zone) : covered && pick.Names(zone));
    }

    private static IEnumerable<ZonePick> PicksOf(IEnumerable<FilterCondition> conditions)
    {
        foreach (FilterCondition condition in conditions)
        {
            IEnumerable<ZonePick> picks = condition switch
            {
                ZoneCondition zones => [.. zones.Zones.Include, .. zones.Zones.LeaveOut],
                DwellCondition dwell => [.. dwell.Zones, .. dwell.LeaveOut ?? []],
                MovingCondition moving => [.. moving.Zones, .. moving.LeaveOut ?? []],
                FirstStepCondition first => first.LeaveOut ?? [],
                CountCondition count => count.Zones,
                AnyOfCondition any => any.Groups.SelectMany(PicksOf),
                _ => [],
            };
            foreach (ZonePick pick in picks)
            {
                yield return pick;
            }
        }
    }
}
