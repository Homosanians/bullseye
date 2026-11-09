using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Notifications;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The limits of alert rules (1d question 13).</summary>
public class AlertRuleRulesTests
{
    private static Rule NewRule(int n, string? name = null) =>
        new($"r{n}", name ?? $"Rule {n}", true, null, RuleConditions.Any, RuleTrigger.Enters, null, null, NoticeLevel.Normal, false, null, false, false, null, [], n);

    [Fact]
    public void A_65th_rule_is_refused()
    {
        Assert.Empty(AlertRuleRules.Check([.. Enumerable.Range(0, 64).Select(n => NewRule(n))]));

        RuleProblem problem = Assert.Single(AlertRuleRules.Check([.. Enumerable.Range(0, 65).Select(n => NewRule(n))]));
        Assert.Equal("rules", problem.Path);
    }

    [Fact]
    public void A_name_is_unique_whatever_the_case()
    {
        RuleProblem problem = Assert.Single(AlertRuleRules.Check([NewRule(0, "Gate"), NewRule(1, "GATE")]));

        Assert.Equal(("rules[1].name", "Another rule has this name."), (problem.Path, problem.Message));
    }

    [Fact]
    public void Stays_needs_5_to_600_seconds()
    {
        Rule Stays(int? seconds) => NewRule(0) with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, seconds) };

        Assert.Empty(AlertRuleRules.Check([Stays(5)]));
        Assert.Empty(AlertRuleRules.Check([Stays(600)]));
        Assert.All([Stays(4), Stays(601), Stays(null)], rule => Assert.Equal("rules[0].trigger.staysSeconds", Assert.Single(AlertRuleRules.Check([rule])).Path));
        Assert.Equal("rules[0].trigger.staysSeconds", Assert.Single(AlertRuleRules.Check([NewRule(0) with { Trigger = new RuleTrigger(RuleTriggerKind.Enters, 30) }])).Path);
    }

    [Fact]
    public void Every_problem_is_reported_at_its_field()
    {
        Rule wrong = NewRule(0, new string('a', 61)) with
        {
            MinScore = 1.5,
            Cooldown = TimeSpan.FromDays(2),
            Conditions = RuleConditions.Any with
            {
                Labels = new Pick<string>([.. Enumerable.Range(0, 65).Select(n => $"l{n}")], []),
                Zones = new Pick<ZonePick>([], [new ZonePick("Gate", "z1")]),
            },
        };

        Assert.Equal(
            ["rules[0].name", "rules[0].conditions.labels.include", "rules[0].conditions.zones.leaveOut[0]", "rules[0].minScore", "rules[0].cooldown"],
            AlertRuleRules.Check([wrong]).Select(problem => problem.Path));
        Assert.Equal("rules[0].name", Assert.Single(AlertRuleRules.Check([NewRule(0, " ")])).Path);
    }
}
