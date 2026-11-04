using Bullseye.Control.Domain.Alerts;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// What the alert rules need of one camera, read when one of its tracks could alert: the rules, in their order; the camera's
/// zones by id and name, and whether its detector is on and what it looks for; and the box's time zone, in which the schedules are read
/// (<c>time.zone</c>). Armed and Disarmed join it in 1d Task 15b.
/// </summary>
public sealed record CameraAlerting(IReadOnlyList<Rule> Rules, CameraZones Zones, TimeZoneInfo BoxZone);
