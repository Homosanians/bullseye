using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// What the alert rule needs of one camera, read when one of its tracks could alert: its zones as kept, whether a PTZ camera away from home
/// alerts for the whole frame (<c>detection.ptz_away_alerts</c>), the box's time zone, in which the schedules are read (<c>time.zone</c>),
/// and whether the detector is on and what it looks for (<c>detection.enabled</c>, <c>detection.labels</c>), which a camera with no alert
/// zone alerts on for the whole frame.
/// </summary>
public sealed record CameraAlerting(IReadOnlyList<Zone> Zones, bool PtzAwayAlerts, TimeZoneInfo BoxZone, bool DetectionEnabled, IReadOnlyList<string> DetectionLabels);
