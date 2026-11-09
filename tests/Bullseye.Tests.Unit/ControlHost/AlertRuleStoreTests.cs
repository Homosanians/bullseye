using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The alert rules in the control database: what is written reads back the same, and the database keeps the limits.</summary>
public sealed class AlertRuleStoreTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.Zero));
    private readonly ControlDatabase _database;
    private readonly AlertRuleStore _rules;

    public AlertRuleStoreTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _rules = new AlertRuleStore(_database, _time);
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    private static Rule NewRule(int n, string? name = null) =>
        new($"r{n}", name ?? $"Rule {n}", true, null, RuleConditions.Any, RuleTrigger.Enters, null, null, NoticeLevel.Normal, false, null, false, false, null, [], n);

    private void Insert(params Rule[] rules) => _database.Write((connection, transaction) =>
    {
        foreach (Rule rule in rules)
        {
            _rules.Insert(connection, transaction, rule);
        }

        return 0;
    });

    [Fact]
    public void A_rule_reads_back_as_it_was_written()
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('0', 20) + "1111", 7)], out WeekSchedule? nights));
        Rule rule = NewRule(3, "Everything but the street") with
        {
            Conditions = new RuleConditions(
                new Pick<string>(["gate", "yard"], []),
                new Pick<ZonePick>([ZonePick.ByName("Gate")], [ZonePick.ById("z-street")]),
                Pick.Only("person"),
                Pick.Any<string>(),
                new Pick<string>([], ["animal"])),
            Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30),
            Schedule = nights,
            MinScore = 0.6,
            Urgency = NoticeLevel.Critical,
            Push = true,
            Cooldown = TimeSpan.FromMinutes(10),
            ArmedOnly = true,
            PtzAwayWholeFrame = true,
            FromZoneId = "z-gate",
            MatrixFrom = ["server_analytics.person"],
        };

        Insert(rule, NewRule(1));

        Assert.Equal(["r1", "r3"], _rules.List().Select(read => read.Id));
        Rule read = _rules.Find("r3")!;
        Assert.Equal(AlertRuleStore.ConditionsText(rule.Conditions), AlertRuleStore.ConditionsText(read.Conditions));
        Assert.Equal(rule.Schedule!.Days, read.Schedule!.Days);
        Assert.Equal(rule with { Conditions = read.Conditions, Schedule = read.Schedule, MatrixFrom = read.MatrixFrom }, read);
        Assert.Equal(rule.MatrixFrom, read.MatrixFrom);
    }

    [Fact]
    public void The_database_refuses_a_65th_rule_and_a_name_taken_whatever_the_case()
    {
        Insert([.. Enumerable.Range(0, 64).Select(n => NewRule(n))]);

        Assert.Throws<SqliteException>(() => Insert(NewRule(64)));
        Assert.Throws<SqliteException>(() => _database.Write((connection, transaction) =>
        {
            Rule first = _rules.List()[0];
            AlertRuleStore.Delete(connection, transaction, first);
            _rules.Insert(connection, transaction, NewRule(99, "RULE 1"));
            return 0;
        }));
        Assert.Equal(64, _rules.List().Count);
    }
}
