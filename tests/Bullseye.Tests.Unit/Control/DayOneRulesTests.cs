using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Day one of alert rules: today's setup becomes rules, and nobody's pushes change.</summary>
public class DayOneRulesTests
{
    private static readonly ZonePoint[] Square = [new(0, 0), new(1, 0), new(1, 1)];

    private static WeekSchedule Nights()
    {
        string day = new string('0', 20) + "1111";
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, 7)], out WeekSchedule? schedule));
        return schedule;
    }

    private static Zone AlertZone(string id, string name, params string[] labels) => new(id, name, ZoneKind.Zone, Square, labels, null, null, "zone-1");

    private static readonly Zone Hedge = new("z-hedge", "Hedge", ZoneKind.ObjectMask, Square, [], null, null, "zone-3");

    private static DayOneCamera Camera(string id, bool detector = true, bool ptzAway = false, params Zone[] zones) => new(id, id.ToUpperInvariant(), zones, detector, DetectorLabels.All, ptzAway);

    /// <summary>A user on the defaults: every detector row pushes.</summary>
    private static DayOneUser OnDefaults(string id) => new(id, DetectorLabels.All.ToDictionary(DayOneRules.DetectorTrigger, label => new RuleSetting(DayOneRules.DetectorTrigger(label), true, false)));

    private static DayOneResult Make(IReadOnlyList<DayOneCamera> cameras, params DayOneUser[] users)
    {
        int n = 0;
        return DayOneRules.Make(cameras, users.Length == 0 ? [OnDefaults("admin")] : users, () => $"id{n++}");
    }

    [Fact]
    public void Each_alert_zone_becomes_a_rule_with_its_name_labels_schedule_and_push()
    {
        Zone gate = AlertZone("z-gate", "Gate", "person", "vehicle") with { Schedule = Nights() };

        DayOneResult day = Make([Camera("gate", zones: [gate, Hedge])]);

        Rule rule = day.Rules[0];
        Assert.Equal(("Gate", true, true, NoticeLevel.Normal, RuleTriggerKind.Enters, "z-gate"), (rule.Name, rule.Enabled, rule.Push, rule.Urgency, rule.Trigger.Kind, rule.FromZoneId));
        Assert.Equal(["gate"], rule.Conditions.Cameras.Include);
        Assert.Equal([ZonePick.ById("z-gate")], rule.Conditions.Zones.Include);
        Assert.Equal(["person", "vehicle"], rule.Conditions.Labels.Include);
        Assert.Same(gate.Schedule, rule.Schedule);
        Assert.Equal(["server_analytics.person", "server_analytics.vehicle"], rule.MatrixFrom);
        Assert.Equal([0, 1], day.Rules.Select(made => made.Position));
    }

    [Fact]
    public void An_alert_zone_with_no_label_never_alerted_and_becomes_a_rule_switched_off()
    {
        Rule rule = Make([Camera("gate", zones: AlertZone("z-gate", "Gate"))]).Rules[0];

        Assert.False(rule.Enabled);
        Assert.Equal(DetectorLabels.All, rule.Conditions.Labels.Include);
    }

    [Fact]
    public void Cameras_without_an_alert_zone_share_one_objects_anywhere_rule()
    {
        DayOneResult day = Make([Camera("gate", zones: AlertZone("z-gate", "Gate", "person")), Camera("yard", zones: Hedge), Camera("drive"), Camera("off", detector: false)]);

        Assert.Equal(["Gate", "Objects anywhere", "Camera events ticked Alert"], day.Rules.Select(rule => rule.Name));
        Rule anywhere = day.Rules[1];
        Assert.Equal(["yard", "drive"], anywhere.Conditions.Cameras.Include);
        Assert.True(anywhere.Conditions.Zones.IsAny && anywhere.Conditions.Labels.IsAny);
        Assert.True(anywhere.Push);
        Assert.Null(anywhere.Builtin);
    }

    [Fact]
    public void No_such_camera_no_objects_anywhere()
    {
        DayOneResult day = Make([Camera("gate", zones: AlertZone("z-gate", "Gate", "person")), Camera("off", detector: false)]);

        Assert.DoesNotContain(day.Rules, rule => rule.Name == DayOneRules.ObjectsAnywhereName);
    }

    [Fact]
    public void The_camera_events_rule_is_made_once()
    {
        DayOneResult day = Make([Camera("gate"), Camera("yard")]);

        Rule builtin = Assert.Single(day.Rules, rule => rule.Builtin is not null);
        Assert.Equal((BuiltinRules.CameraEvents, "Camera events ticked Alert", day.Rules.Count - 1), (builtin.Builtin, builtin.Name, builtin.Position));
        Assert.DoesNotContain(day.Rows, row => row.Row.Trigger == builtin.MatrixTrigger);
    }

    [Fact]
    public void A_user_who_pushed_people_but_not_vehicles_gets_two_rules_and_the_same_pushes()
    {
        DayOneUser userf = OnDefaults("userf");
        var rows = new Dictionary<string, RuleSetting>(userf.Rows) { ["server_analytics.vehicle"] = new("server_analytics.vehicle", false, true) };
        userf = userf with { Rows = rows };

        DayOneResult day = Make([Camera("gate", zones: AlertZone("z-gate", "Gate", "person", "vehicle"))], OnDefaults("admin"), userf);

        Assert.Equal(["Gate: people", "Gate: vehicles", "Camera events ticked Alert"], day.Rules.Select(rule => rule.Name));
        Assert.Equal(["person"], day.Rules[0].Conditions.Labels.Include);
        Assert.Equal(["vehicle"], day.Rules[1].Conditions.Labels.Include);
        RuleSetting Row(string user, Rule rule) => day.Rows.Single(row => row.UserId == user && row.Row.Trigger == rule.MatrixTrigger).Row;
        Assert.Equal((true, false), (Row("userf", day.Rules[0]).Push, Row("userf", day.Rules[0]).Email));
        Assert.Equal((false, true), (Row("userf", day.Rules[1]).Push, Row("userf", day.Rules[1]).Email));
        Assert.True(Row("admin", day.Rules[0]).Push && Row("admin", day.Rules[1]).Push);
    }

    [Fact]
    public void A_user_on_the_default_gets_an_explicit_row()
    {
        DayOneResult day = Make([Camera("gate", zones: AlertZone("z-gate", "Gate", "person")), Camera("yard")], OnDefaults("admin"), OnDefaults("userf"));

        foreach (Rule rule in day.Rules.Where(rule => rule.Builtin is null))
        {
            Assert.All(day.Rows.Select(row => row.UserId).Distinct(), user => Assert.Equal(new RuleSetting(rule.MatrixTrigger, true, false), day.Rows.Single(row => row.UserId == user && row.Row.Trigger == rule.MatrixTrigger).Row));
        }
    }

    [Fact]
    public void The_ptz_away_option_moves_to_that_camera_s_rules()
    {
        DayOneResult day = Make([Camera("ptz", ptzAway: true, zones: AlertZone("z-a", "Gate", "person")), Camera("fixed", zones: AlertZone("z-b", "Gate", "person"))]);

        Assert.Equal([("Gate", true), ("Gate (FIXED)", false)], day.Rules.Take(2).Select(rule => (rule.Name, rule.PtzAwayWholeFrame)));
    }
}
