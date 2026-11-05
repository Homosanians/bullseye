using Bullseye.Control.Domain.Alerts;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The gate F3 must ask before it attaches a push (a subscription) to a filter migrated from an alert rule (the controller's
/// ruling after F1: "F3 attaches no subscription to a migrated filter until its parity test passes"). <c>FilterParityTests</c> feeds a fixture
/// stream through today's matching and through the backfilled filters; the shapes it holds pass here, and a shape where the two part is
/// refused until a later task closes the gap:
/// <list type="bullet">
/// <item>a least score: today read at the entry, by the filter whenever the event is next updated (the parity test shows the two parting);</item>
/// <item>zones left out: today read against the zones of the moment, by the filter against every zone the track entered;</item>
/// <item>the whole picture while a PTZ camera is away: the filter keeps the first moment the track moved while away, so a schedule is read at
/// that moment only, where today each step while away is read.</item>
/// </list>
/// Pure.
/// </summary>
public static class FilterParity
{
    /// <summary>Whether a push may be attached to the filter made from this rule: true for the shapes the parity test holds.</summary>
    public static bool MayAttachPush(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Builtin == BuiltinRules.CameraEvents)
        {
            return true;
        }

        return rule.MinScore is null && rule.Conditions.Zones.LeaveOut.Count == 0 && !rule.PtzAwayWholeFrame;
    }
}
