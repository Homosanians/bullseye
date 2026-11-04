using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The alert engine: which rules an object or a camera event matches.</summary>
public class AlertRulesTests
{
    private static readonly DateTimeOffset Monday9 = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly ZonePoint[] Square = [new(0, 0), new(1, 0), new(1, 1)];
    private static readonly Zone GateZone = new("z-gate", "Gate", ZoneKind.Alert, Square, ["person"], null, null, "zone-1");
    private static readonly Zone StreetZone = new("z-street", "Street", ZoneKind.Alert, Square, [], null, null, "zone-2");
    private static readonly Zone YardGate = new("z-yard-gate", "gate", ZoneKind.Alert, Square, [], null, null, "zone-1");
    private static readonly CameraZones Gate = new([GateZone, StreetZone], true, DetectorLabels.All);
    private static readonly CameraZones Yard = new([YardGate], true, DetectorLabels.All);

    private static Rule NewRule(string id, int position = 0, RuleConditions? conditions = null, Priority priority = Priority.Normal, WeekSchedule? schedule = null,
        double? minScore = null, bool enabled = true, bool ptzAway = false) =>
        new(id, id, enabled, null, conditions ?? RuleConditions.Any, RuleTrigger.Enters, schedule, minScore, priority, true, null, false, ptzAway, null, [], position);

    private static RuleConditions InZones(params ZonePick[] zones) => RuleConditions.Any with { Zones = Pick.Only(zones) };

    private static ObjectFacts Facts(string camera = "gate", string label = "person", double score = 0.8, bool firstSeen = false, bool ptzAway = false, params string[] entered) =>
        new(camera, AnalysisSources.ServerAnalytics, label, score, [.. entered.Select(zone => new ZoneEntry(zone, Monday9))], firstSeen, ptzAway);

    private static IReadOnlyList<string> Ids(ObjectFacts facts, CameraZones zones, params Rule[] rules) =>
        [.. AlertRules.Match(facts, rules, zones, Monday9, TimeZoneInfo.Utc).Select(match => match.Rule.Id)];

    private static WeekSchedule Hours(int from, int to)
    {
        string day = string.Concat(Enumerable.Range(0, 24).Select(hour => hour >= from && hour < to ? '1' : '0'));
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, 7)], out WeekSchedule? schedule));
        return schedule;
    }

    [Fact]
    public void A_rule_matches_its_label_in_its_zone_in_its_hours()
    {
        Rule rule = NewRule("r", conditions: InZones(ZonePick.ById("z-gate")) with { Labels = Pick.Only("person") }, schedule: Hours(8, 18));
        Rule night = rule with { Id = "night", Schedule = Hours(20, 24) };

        RuleMatch match = Assert.Single(AlertRules.Match(Facts(entered: "z-gate"), [rule, night], Gate, Monday9, TimeZoneInfo.Utc));
        Assert.Equal(("r", MatchTriggers.Enters, "z-gate"), (match.Rule.Id, match.Trigger, Assert.Single(match.Zones).Id));
        Assert.Empty(Ids(Facts(label: "vehicle", entered: "z-gate"), Gate, rule));
        Assert.Empty(Ids(Facts(entered: "z-street"), Gate, rule));
        Assert.Empty(Ids(Facts(), Gate, rule));
    }

    [Fact]
    public void A_left_out_zone_never_matches_even_when_the_camera_is_included()
    {
        // Every zone named gate, but the yard's: the yard is still one of the rule's cameras.
        Rule gates = NewRule("gates", conditions: RuleConditions.Any with
        {
            Cameras = Pick.Only("gate", "yard"),
            Zones = new Pick<ZonePick>([ZonePick.ByName("Gate")], [ZonePick.ById("z-yard-gate")]),
        });
        // Everything but the street: no zone condition, the street left out.
        Rule notStreet = NewRule("not-street", conditions: RuleConditions.Any with { Zones = new Pick<ZonePick>([], [ZonePick.ByName("street")]) });

        Assert.Equal(["gates"], Ids(Facts(entered: "z-gate"), Gate, gates));
        Assert.Empty(Ids(Facts(camera: "yard", entered: "z-yard-gate"), Yard, gates));
        Assert.Empty(Ids(Facts(firstSeen: true, entered: "z-street"), Gate, notStreet));
        Assert.Equal(["not-street"], Ids(Facts(firstSeen: true, entered: "z-gate"), Gate, notStreet));
    }

    [Fact]
    public void Zones_picked_by_name_match_on_every_camera_that_has_one()
    {
        Rule rule = NewRule("r", conditions: InZones(ZonePick.ByName("GATE")));

        Assert.Equal(["r"], Ids(Facts(entered: "z-gate"), Gate, rule));
        Assert.Equal(["r"], Ids(Facts(camera: "yard", entered: "z-yard-gate"), Yard, rule));
        Assert.Empty(Ids(Facts(entered: "z-street"), Gate, rule));
    }

    [Fact]
    public void A_rule_without_zones_matches_on_the_first_confirmed_step()
    {
        Rule rule = NewRule("r", conditions: RuleConditions.Any with { Cameras = Pick.Only("gate") });

        RuleMatch match = Assert.Single(AlertRules.Match(Facts(firstSeen: true), [rule], Gate, Monday9, TimeZoneInfo.Utc));
        Assert.Equal(MatchTriggers.NoZone, match.Trigger);
        Assert.Empty(Ids(Facts(entered: "z-gate"), Gate, rule));
        Assert.Empty(Ids(Facts(camera: "yard", firstSeen: true), Yard, rule));

        // Only for a label the camera's detector looks for, while it is on (the whole-picture alerts of a camera with no alert zone).
        Assert.Empty(Ids(Facts(firstSeen: true), Gate with { DetectorOn = false }, rule));
        Assert.Empty(Ids(Facts(label: "vehicle", firstSeen: true), Gate with { DetectorLabels = ["person"] }, rule));
    }

    [Fact]
    public void A_score_below_the_minimum_does_not_match()
    {
        Rule rule = NewRule("r", conditions: InZones(ZonePick.ById("z-gate")), minScore: 0.7);

        Assert.Empty(Ids(Facts(score: 0.69, entered: "z-gate"), Gate, rule));
        Assert.Equal(["r"], Ids(Facts(score: 0.7, entered: "z-gate"), Gate, rule));
    }

    [Fact]
    public void Urgent_rules_come_first_then_position()
    {
        RuleConditions gate = InZones(ZonePick.ById("z-gate"));
        Rule first = NewRule("first", 0, gate), second = NewRule("second", 1, gate), urgent = NewRule("urgent", 2, gate, Priority.Urgent);

        Assert.Equal(["urgent", "first", "second"], Ids(Facts(entered: "z-gate"), Gate, second, urgent, first));
    }

    [Fact]
    public void Away_from_home_only_the_whole_picture_option_matches()
    {
        RuleConditions gate = InZones(ZonePick.ById("z-gate")) with { Labels = Pick.Only("person") };
        Rule off = NewRule("off", 0, gate), on = NewRule("on", 1, gate, ptzAway: true);

        RuleMatch match = Assert.Single(AlertRules.Match(Facts(ptzAway: true), [off, on], Gate, Monday9, TimeZoneInfo.Utc));
        Assert.Equal(("on", MatchTriggers.WholeFrame), (match.Rule.Id, match.Trigger));
        Assert.Empty(match.Zones);
        Assert.Empty(Ids(Facts(label: "animal", ptzAway: true), Gate, off, on));
        Assert.Empty(Ids(Facts(), Gate, off, on));
    }

    [Fact]
    public void A_disabled_rule_never_matches()
    {
        Rule rule = NewRule("r", conditions: InZones(ZonePick.ById("z-gate")), enabled: false);
        Rule stays = NewRule("stays", conditions: InZones(ZonePick.ById("z-gate"))) with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) };
        Rule builtin = NewRule("builtin") with { Builtin = BuiltinRules.CameraEvents };

        Assert.Empty(Ids(Facts(firstSeen: true, entered: "z-gate"), Gate, rule, stays, builtin));
    }

    [Fact]
    public void The_camera_events_rule_keeps_the_detector_gate_and_events_counted()
    {
        EffectiveSettings Camera(bool detector, params CountedEvent[] counted) =>
            SettingsResolver.Resolve(BuiltInDefaults.Settings, SettingsLayer.Empty, new SettingsLayer { DetectionEnabled = detector, CountedEvents = counted }).Settings;
        var person = new CountedEvent(EventSource.OnvifProfileM, CameraEventKinds.Person);
        var tamper = new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper);
        var line = new CountedEvent(EventSource.OnvifProfileM, CameraEventKinds.LineCross);

        Assert.False(AlertRules.MatchesCameraEvent(CameraEventSources.ProfileM, CameraEventKinds.Person, Camera(true, person, tamper)));
        Assert.True(AlertRules.MatchesCameraEvent(CameraEventSources.ProfileT, CameraEventKinds.Tamper, Camera(true, person, tamper)));
        Assert.True(AlertRules.MatchesCameraEvent(CameraEventSources.ProfileM, CameraEventKinds.LineCross, Camera(true, line)));
        Assert.True(AlertRules.MatchesCameraEvent(CameraEventSources.ProfileM, CameraEventKinds.Person, Camera(false, person)));
        Assert.False(AlertRules.MatchesCameraEvent(CameraEventSources.ProfileM, CameraEventKinds.Person, Camera(false, tamper)));
        Assert.False(AlertRules.MatchesCameraEvent(AnalysisSources.ServerAnalytics, "person", Camera(true, person)));
    }

    private static Rule Stays(string id, int seconds, RuleConditions? conditions = null, int position = 0, WeekSchedule? schedule = null) =>
        NewRule(id, position, conditions, schedule: schedule) with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, seconds) };

    private static StayFacts Inside(DateTimeOffset start, bool ptzAway = false, params (string Zone, DateTimeOffset In)[] inside) =>
        new("gate", AnalysisSources.ServerAnalytics, "person", 0.8, start, [.. inside.Select(visit => new ZoneStay(visit.Zone, visit.In))], ptzAway);

    [Fact]
    public void Enters_never_matches_an_object_standing_still()
    {
        // The "never for standing still" (1d Task 15c); the whole picture and the rules without zones are Enters too.
        Rule zone = NewRule("zone", conditions: InZones(ZonePick.ById("z-gate")), ptzAway: true);
        Rule anywhere = NewRule("anywhere", position: 1);
        ObjectFacts standing = Facts(firstSeen: true, entered: "z-gate") with { Moving = false };

        Assert.Empty(Ids(standing, Gate, zone, anywhere));
        Assert.Empty(Ids(standing with { EnteredNow = [], PtzAway = true }, Gate, zone));
        Assert.Equal(["zone", "anywhere"], Ids(standing with { Moving = true }, Gate, zone, anywhere));
    }

    [Fact]
    public void A_stays_rule_matches_once_its_visit_is_n_seconds_old_and_never_as_enters()
    {
        Rule rule = Stays("stays", 30, InZones(ZonePick.ByName("gate")));
        DateTimeOffset inAt = Monday9.AddSeconds(-29);

        Assert.Empty(AlertRules.MatchStays(Inside(inAt, false, ("z-gate", inAt)), [rule], Gate, Monday9, TimeZoneInfo.Utc));
        StayMatch stay = Assert.Single(AlertRules.MatchStays(Inside(inAt, false, ("z-gate", inAt)), [rule], Gate, Monday9.AddSeconds(1), TimeZoneInfo.Utc));
        Assert.Equal((MatchTriggers.Stays, inAt.AddSeconds(30), inAt, "z-gate"), (stay.Match.Trigger, stay.Match.At, stay.VisitIn, Assert.Single(stay.Match.Zones).Id));
        Assert.Empty(Ids(Facts(firstSeen: true, entered: "z-gate"), Gate, rule));

        // In another zone, away from home, or in the rule's zone and one left out of it: no stay.
        Assert.Empty(AlertRules.MatchStays(Inside(inAt, false, ("z-street", inAt)), [rule], Gate, Monday9.AddSeconds(1), TimeZoneInfo.Utc));
        Assert.Empty(AlertRules.MatchStays(Inside(inAt, true, ("z-gate", inAt)), [rule], Gate, Monday9.AddSeconds(1), TimeZoneInfo.Utc));
        Rule notStreet = Stays("r", 30, RuleConditions.Any with { Zones = new Pick<ZonePick>([], [ZonePick.ById("z-street")]) });
        Assert.Empty(AlertRules.MatchStays(Inside(inAt, false, ("z-street", inAt)), [notStreet], Gate, Monday9.AddSeconds(1), TimeZoneInfo.Utc));
    }

    [Fact]
    public void A_stays_rule_without_zones_counts_from_the_object_s_start_in_its_hours()
    {
        DateTimeOffset start = Monday9.AddSeconds(-60);
        Assert.Equal(start.AddSeconds(30), Assert.Single(AlertRules.MatchStays(Inside(start), [Stays("r", 30)], Gate, Monday9, TimeZoneInfo.Utc)).Match.At);
        Assert.Empty(AlertRules.MatchStays(Inside(start), [Stays("r", 30, schedule: Hours(20, 24))], Gate, Monday9, TimeZoneInfo.Utc));
        Assert.Empty(AlertRules.MatchStays(Inside(start), [Stays("r", 30)], Gate with { DetectorOn = false }, Monday9, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_stays_wake_lasts_until_the_visit_n_seconds_and_the_margin()
    {
        Rule rule = Stays("stays", 30, InZones(ZonePick.ById("z-gate")));
        DateTimeOffset inAt = Monday9;

        Assert.Equal(inAt.AddSeconds(40), AlertRules.StaysWakeUntil(Inside(inAt, false, ("z-gate", inAt)), [rule], Gate, inAt, TimeZoneInfo.Utc));
        Assert.Equal(inAt.AddSeconds(40), AlertRules.StaysWakeUntil(Inside(inAt, false, ("z-gate", inAt)), [rule], Gate, inAt.AddSeconds(39), TimeZoneInfo.Utc));
        Assert.Null(AlertRules.StaysWakeUntil(Inside(inAt, false, ("z-gate", inAt)), [rule], Gate, inAt.AddSeconds(40), TimeZoneInfo.Utc));
        Assert.Null(AlertRules.StaysWakeUntil(Inside(inAt), [rule], Gate, inAt, TimeZoneInfo.Utc));
        Assert.Null(AlertRules.StaysWakeUntil(Inside(inAt, false, ("z-gate", inAt)), [NewRule("enters", conditions: InZones(ZonePick.ById("z-gate")))], Gate, inAt, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_ground_reader_and_the_moving_distance_are_the_ai_host_s()
    {
        byte[] path = Bullseye.Ai.Domain.Paths.PathCodec.WriteGround([(0, 0.25f, 0.5f), (400, 0.26f, 0.5f), (2400, 0.25f, 0.53f)]);
        IReadOnlyList<GroundPoint> points = GroundTravel.Read(path);

        Assert.Equal([0, 400, 2400], points.Select(point => point.Ms));
        Assert.Equal(Bullseye.Ai.Domain.Paths.PathCodec.ReadGround(path).Select(record => (record.X, record.Y)), points.Select(point => (point.X, point.Y)));
        Assert.Equal(Bullseye.Ai.Domain.Pipeline.CameraPipeline.MovedDistance, GroundTravel.MovedDistance);
        Assert.False(GroundTravel.Moved(points[0], points.Take(2)));
        Assert.True(GroundTravel.Moved(points[0], points));
        Assert.False(GroundTravel.Moved(points[2], points));
        Assert.Empty(GroundTravel.Read([9]));
    }
}
