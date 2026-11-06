using Bullseye.Control.Host.Alerts;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// F4: the guard of the flip to the rules on filters (F5). F4's copy is stale by then (rules made or changed later, admins' mutes, the pending
/// rules), and the verdicts are kept only in memory, so the flip must first build what <see cref="RulePaths"/> lists.
/// </summary>
public sealed class RulePathFlipTests
{
    [Fact]
    public void The_box_stays_on_the_alert_rules_until_F5_builds_the_preconditions_of_the_flip()
    {
        // When F5 flips RulePaths.Live, this fails until it has also built the re-run of the copy (a runner that writes ResyncKey), the kept
        // verdicts and the priority's readers; then replace this guard with their tests.
        Assert.Equal(RulePath.AlertRules, RulePaths.Live);
        Assert.Equal("filter_rules_from_alert_rules_2", FilterRuleMigration.ResyncKey);
        Assert.NotEqual(FilterRuleMigration.DoneKey, FilterRuleMigration.ResyncKey);
    }
}
