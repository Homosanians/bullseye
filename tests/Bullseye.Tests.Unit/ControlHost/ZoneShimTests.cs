using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;
using Zone = Bullseye.Control.Domain.Analysis.Zone;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The zone editor's write-through to the alert rules (1d Task 15a), until the Rules tab ships.</summary>
public sealed class ZoneShimTests
{
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static Zone Gate(params string[] labels) => new(AlertWalk.GateZone, "the Gate", ZoneKind.Alert, Square, labels, null, null, "zone-1");

    private static Zone Porch => new(AlertWalk.PorchZone, "the Porch", ZoneKind.Alert, Square, ["person"], null, null, "zone-4");

    private static Zone Drive => new(AlertWalk.DriveZone, "Drive", ZoneKind.Alert, Square, ["vehicle"], null, null, "zone-2");

    private static void Save(AlertWalk walk, params Zone[] zones) => Assert.True(walk.Host.Services.GetRequiredService<ZoneStore>().Replace("gate", zones));

    private static IReadOnlyList<Rule> Rules(AlertWalk walk) => walk.Host.Services.GetRequiredService<AlertRuleStore>().List();

    private static Rule? RuleOf(AlertWalk walk, string zoneId) => Rules(walk).SingleOrDefault(rule => rule.FromZoneId == zoneId);

    private static IReadOnlyList<RuleSetting> AdminMatrix(AlertWalk walk)
    {
        string admin = walk.Host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        return walk.Host.Services.GetRequiredService<NotificationStore>().Rules(admin, isAdmin: true);
    }

    [Fact]
    public async Task Labels_saved_on_an_alert_zone_with_a_rule_leave_the_rule_as_it_is()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('0', 20) + "1111", 7)], out WeekSchedule? nights));

        // Since the Rules tab (1d Task 15f) the rule is the one place of its labels and schedule.
        Save(walk, Gate("person", "animal") with { Schedule = nights }, Drive, Porch);
        Save(walk, Gate() with { Schedule = nights }, Drive, Porch);

        Rule rule = RuleOf(walk, AlertWalk.GateZone)!;
        Assert.Equal(["person"], rule.Conditions.Labels.Include);
        Assert.Null(rule.Schedule);
        Assert.True(rule.Enabled);
        Assert.Equal(["Camera events ticked Alert", "Drive", "the Gate", "the Porch"], Rules(walk).Select(made => made.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_new_alert_zone_makes_a_rule_with_push_on()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();

        Save(walk, Gate("person"), Drive, Porch, new Zone("z-shed", "Shed", ZoneKind.Alert, Square, ["animal"], null, null, "zone-5"));

        Rule shed = RuleOf(walk, "z-shed")!;
        Assert.Equal(("Shed", true, true), (shed.Name, shed.Push, shed.Enabled));
        Assert.Equal(["gate"], shed.Conditions.Cameras.Include);
        Assert.Equal([ZonePick.ById("z-shed")], shed.Conditions.Zones.Include);
        Assert.True(AdminMatrix(walk).Single(row => row.Trigger == shed.MatrixTrigger).Push);
    }

    [Fact]
    public async Task Removing_the_zone_removes_its_rule()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        string porch = RuleOf(walk, AlertWalk.PorchZone)!.MatrixTrigger;

        Save(walk, Gate("person"), Drive);

        Assert.Null(RuleOf(walk, AlertWalk.PorchZone));
        Assert.DoesNotContain(AdminMatrix(walk), row => row.Trigger == porch);

        // The camera keeps alert zones: it does not join Objects anywhere.
        Assert.DoesNotContain(Rules(walk), Bullseye.Control.Host.Alerts.ZoneRuleShim.IsObjectsAnywhere);
    }

    [Fact]
    public async Task A_rule_edited_to_name_other_zones_is_left_alone()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        walk.EditRule(AlertWalk.GateZone, rule => rule with { Conditions = rule.Conditions with { Zones = Pick.Only(ZonePick.ByName("the Gate")) } });

        Save(walk, Gate("vehicle"), Drive, Porch);
        Assert.Equal(["person"], RuleOf(walk, AlertWalk.GateZone)!.Conditions.Labels.Include);

        Save(walk, Drive, Porch);
        Assert.NotNull(RuleOf(walk, AlertWalk.GateZone));
    }
}
