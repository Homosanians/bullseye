using Bullseye.Control.Host.Alerts;
using Bullseye.Tests.Unit.Filters;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The switch to the rules on filters. The box's path is the filters' rules, but it takes it only once the switchover's re-run of the rules copy has
/// written its key (<see cref="FilterRuleMigration.ResyncKey"/>): before that, or when the re-run failed, priority and footage keeping come from
/// the alert rules.
/// </summary>
public sealed class RulePathFlipTests
{
    [Fact]
    public void The_box_reads_the_rules_on_filters_only_after_the_rerun_of_the_copy_wrote_its_key()
    {
        Assert.Equal(RulePath.FilterRules, RulePaths.Live);
        Assert.Equal("filter_rules_from_alert_rules_2", FilterRuleMigration.ResyncKey);
        Assert.NotEqual(FilterRuleMigration.DoneKey, FilterRuleMigration.ResyncKey);

        using var box = new SwitchoverBox();
        box.CopyAsF3AndF4();
        FilterPaths paths = box.Paths();
        Assert.Equal(RulePath.AlertRules, paths.Rules);
        Assert.Null(paths.SwitchedAt);

        Assert.NotNull(box.Switchover().Run());
        Assert.NotNull(box.Meta(FilterRuleMigration.ResyncKey));
        Assert.Equal(RulePath.FilterRules, paths.Rules);
        Assert.Equal(SwitchoverBox.Now, paths.SwitchedAt);

        // It ran once: a second run does nothing.
        Assert.Null(box.Switchover().Run());
    }
}
