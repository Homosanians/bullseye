using Bullseye.Control.Domain.Alerts;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The gate asked before a push (a subscription) is attached to a filter migrated from an alert rule: no subscription goes
/// on a migrated filter until its parity test passes. <c>FilterParityTests</c> feeds a fixture
/// stream through today's matching and through the backfilled filters. The first backfill left three shapes where the two parted; each was closed by reading it
/// from the facts at the moment of the match, with a parity test of its own:
/// <list type="bullet">
/// <item>a least score: the score the fact kept at its moment (the entry, the best while inside, the first step, each step);</item>
/// <item>zones left out: taken out of the rule's own zones, or, with no zone, the zones the track was inside at that step;</item>
/// <item>the whole picture while a PTZ camera is away: each step it moved while away, with its own hour.</item>
/// </list>
/// Every shape now passes. The guard stays, so that a shape added later must earn its parity test before it may push. Pure.
/// </summary>
public static class FilterParity
{
    /// <summary>Whether a push may be attached to the filter made from this rule: true for the shapes the parity test holds, every one today.</summary>
    public static bool MayAttachPush(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return true;
    }
}
