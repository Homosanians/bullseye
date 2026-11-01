using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// What the alert rule needs of one camera, read when one of its tracks could alert: its zones as kept, whether a PTZ camera away from home
/// alerts for the whole frame (<c>detection.ptz_away_alerts</c>), and the box's time zone, in which the schedules are read (<c>time.zone</c>).
/// </summary>
public sealed record CameraAlerting(IReadOnlyList<Zone> Zones, bool PtzAwayAlerts, TimeZoneInfo BoxZone);
