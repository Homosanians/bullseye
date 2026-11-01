namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// When a track of our detector alerts (1d D9, D10, D26). Alerts come from the alert zones of a camera with our detector on:
/// a track whose ground point enters such a zone alerts when its label is one of the zone's and the zone's schedule is on, once per track.
/// A PTZ camera away from its home view has no zone entries; with <c>detection.ptz_away_alerts</c> on, a track of a label some alert zone
/// of the camera lists alerts as if the whole frame were the zone, with no schedule. A camera with no alert zone at all alerts the same way
/// for a label its detector looks for, until it has one. The control host decides this, never the AI host.
/// </summary>
public static class AlertRule
{
    /// <summary>The zone an alert names when the camera was away from home and the whole frame stood for its zones (D26).</summary>
    public const string WholeFrame = "whole-frame";

    /// <summary>True when the zone is an alert zone, the track's label is in its labels, and its schedule is on at <paramref name="at"/> in the box zone.</summary>
    public static bool Fires(string label, Zone zone, DateTimeOffset at, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(boxZone);
        return zone.Kind == ZoneKind.Alert
            && zone.Labels.Contains(label, StringComparer.Ordinal)
            && (zone.Schedule is not { } schedule || schedule.IsOn(at, boxZone));
    }

    /// <summary>True when some alert zone of the camera lists the label: what a track away from home needs to alert for the whole frame (D26).</summary>
    public static bool FiresForTheWholeFrame(string label, IEnumerable<Zone> zones)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(zones);
        return zones.Any(zone => zone.Kind == ZoneKind.Alert && zone.Labels.Contains(label, StringComparer.Ordinal));
    }

    /// <summary>
    /// True when a camera with our detector on has no alert zone yet and the detector looks for the label: until the zone editor gives it one,
    /// the whole frame stands for its zones, with no schedule. Its first alert zone ends this, whatever its labels.
    /// </summary>
    public static bool FiresWithoutAlertZones(string label, IEnumerable<Zone> zones, bool detectionEnabled, IEnumerable<string> detectionLabels)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(detectionLabels);
        return detectionEnabled
            && detectionLabels.Contains(label, StringComparer.Ordinal)
            && !zones.Any(zone => zone.Kind == ZoneKind.Alert);
    }
}

/// <summary>
/// The names under which a <c>server_analytics</c> event keeps its alert in <see cref="Events.BoxEvent.Data"/> (D28). The event's data is a
/// flat map of strings, so the plan's <c>data.alert = { zone, at }</c> is <see cref="Zone"/> and <see cref="At"/>, with the zone's name and
/// the object as they were at the alert. An event without <see cref="Zone"/> never notifies.
/// </summary>
public static class AlertData
{
    /// <summary>The alert zone's id, or <see cref="AlertRule.WholeFrame"/>.</summary>
    public const string Zone = "alert";

    /// <summary>When the track entered the zone, round-trip ("O") format.</summary>
    public const string At = "alertAt";

    /// <summary>The zone's name at the alert; empty for the whole frame.</summary>
    public const string ZoneName = "alertZoneName";

    /// <summary>"true" when the whole frame alerted because the camera has no alert zone yet; absent when a PTZ camera away from home did.</summary>
    public const string NoAlertZone = "alertNoZone";

    /// <summary>The object whose best frame the alert shows.</summary>
    public const string ObjectId = "alertObject";
}
