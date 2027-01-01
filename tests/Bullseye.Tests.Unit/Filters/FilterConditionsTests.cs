using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The stored form of a filter's conditions: typed, versioned JSON, kinds only added, and its limits.</summary>
public sealed class FilterConditionsTests
{
    private static WeekSchedule Mornings
    {
        get
        {
            string morning = new([.. Enumerable.Range(0, 24).Select(hour => hour is >= 6 and < 9 ? '1' : '0')]);
            Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(morning, 7)], out WeekSchedule? schedule));
            return schedule;
        }
    }

    private static FilterConditions EveryKind => new(
    [
        new CameraCondition(new Pick<string>(["door"], ["yard"])),
        new SourceCondition(Pick.Only(AnalysisSources.ServerAnalytics)),
        new KindCondition(new Pick<string>([], ["motion"])),
        new LabelCondition(Pick.Only("person", "car"), 0.75),
        new ZoneCondition(new Pick<ZonePick>([ZonePick.ByName("Porch")], [ZonePick.ById("z-drive")]), WholeFrameWhenPtzAway: true),
        new TimeCondition(Mornings),
        new AnyOfCondition([[new CameraCondition(Pick.Only("gate"))], [new LabelCondition(Pick.Any<string>(), null), new ZoneCondition(Pick.Only(ZonePick.ById("z-gate")))]]),
        new DwellCondition([ZonePick.ByName("Porch")], 30, Mornings),
        new DwellCondition([], 45),
        new MovingCondition([ZonePick.ById("z-gate")], Mornings, WholeFrameWhenPtzAway: true),
        new MovingCondition([]),
        new FirstStepCondition(Mornings),
        new CountCondition([ZonePick.ByName("Porch")], 3),
        new LineCrossedCondition(new Pick<string>(["Gate line"], ["Fence"]), LineCrossedCondition.AToB, LineCrossedCondition.FromCamera),
        new LineCrossedCondition(Pick.Any<string>()),
        new CountedCondition(),
    ]);

    [Fact]
    public void Every_kind_reads_back_as_it_was_written()
    {
        string json = EveryKind.ToJson();

        FilterConditions? read = FilterConditions.FromJson(json);

        Assert.NotNull(read);
        Assert.Equal(json, read.ToJson());
        Assert.StartsWith("""{"version":1,"all":[{"kind":"camera",""", json, StringComparison.Ordinal);
        // Every kind but the retired counted one, which a stored filter is still read with and a new one is refused.
        Assert.Equal(["conditions[" + (EveryKind.All.Count - 1) + "]"], FilterConditions.Check(read).Select(problem => problem.Path));
    }

    [Fact]
    public void A_person_an_unknown_face_and_a_list_read_back_as_written_without_their_reader_s_cameras()
    {
        // The cameras a reader may read them on are the reader's, never stored with a saved filter.
        var conditions = new FilterConditions(
        [
            new IdentityMatchCondition(["p-a", "p-b"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["p-a"] = new HashSet<string>(["gate"]) } },
            new UnknownFaceCondition { Cameras = new HashSet<string>(["gate"]) },
            new ListMatchCondition(["l-a"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["l-a"] = new HashSet<string>(["gate"]) } },
        ]);

        string json = conditions.ToJson();

        Assert.Equal("""{"version":1,"all":[{"kind":"identity_match","identities":["p-a","p-b"]},{"kind":"unknown_face"},{"kind":"list_match","lists":["l-a"]}]}""", json);
        FilterConditions read = FilterConditions.FromJson(json)!;
        Assert.Null(Assert.IsType<ListMatchCondition>(read.All[2]).Cameras);
        Assert.Equal(["p-a", "p-b"], Assert.IsType<IdentityMatchCondition>(read.All[0]).Identities);
        Assert.Null(Assert.IsType<IdentityMatchCondition>(read.All[0]).Cameras);
        Assert.Null(Assert.IsType<UnknownFaceCondition>(read.All[1]).Cameras);
        Assert.Empty(FilterConditions.Check(read));
        Assert.NotEmpty(FilterConditions.Check(new FilterConditions([new IdentityMatchCondition([])])));
    }

    [Fact]
    public void A_part_of_a_plate_is_Search_s_alone_never_a_saved_filter_s_or_an_alert_s()
    {
        // Invented plate. Search asks the text as a part; a saved text_match stays whole, so an alert never fires on a part.
        var read = new FilterEvent("e1", "gate", AnalysisSources.ServerAnalytics, "plate", DateTimeOffset.UnixEpoch, [],
            new Dictionary<string, string> { [TextMatchCondition.DataKey] = "A123BC77" });
        var view = new FilterContext([], TimeZoneInfo.Utc);
        FilterContext alerting = view with { Alerting = true };
        var searched = new TextMatchCondition("123") { Parts = true };

        Assert.True(searched.Passes(read, view));
        Assert.False(searched.Passes(read, alerting));
        Assert.False(new TextMatchCondition("123").Passes(read, view));
        Assert.False(new TextMatchCondition("123").Passes(read, alerting));

        string json = new FilterConditions([searched]).ToJson();
        Assert.Equal("""{"version":1,"all":[{"kind":"text_match","text":"123"}]}""", json);
        TextMatchCondition saved = Assert.IsType<TextMatchCondition>(Assert.Single(FilterConditions.FromJson(json)!.All));
        Assert.False(saved.Parts);
        Assert.False(saved.Passes(read, view));

        // One edit off a part, as Search asks it from four characters: found, never by an alert.
        var swapped = new FilterEvent("e2", "gate", AnalysisSources.ServerAnalytics, "plate", DateTimeOffset.UnixEpoch, [],
            new Dictionary<string, string> { [TextMatchCondition.DataKey] = "A7234BC77", [TextMatchCondition.ReadKey] = "n2" });
        Assert.True(new TextMatchCondition("1234") { Parts = true }.Passes(swapped, view));
        Assert.False(new TextMatchCondition("1234") { Parts = true }.Passes(swapped, alerting));
        // With the reads the index found, the event's read is looked up among them, in both forms.
        Assert.True(new TextMatchCondition("1234") { Parts = true, Found = new HashSet<string>(StringComparer.Ordinal) { "n2" } }.Passes(swapped, view));
        Assert.False(new TextMatchCondition("1234") { Parts = true, Found = new HashSet<string>(StringComparer.Ordinal) { "n9" } }.Passes(swapped, view));
    }

    [Theory]
    [InlineData("""{"version":2,"all":[]}""")]
    [InlineData("""{"all":[]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"dwell","zone":"z","seconds":30}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"camera","include":[1]}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"time","days":["1"]}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"zone","include":[{"name":"a","id":"b"}]}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"dwell","zones":[]}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"count","zones":[{"id":"z"}]}]}""")]
    [InlineData("""{"version":1,"all":[{"kind":"moving"}]}""")]
    [InlineData("not json")]
    public void A_text_this_release_cannot_read_is_null_never_everything(string json) => Assert.Null(FilterConditions.FromJson(json));

    [Fact]
    public void The_built_ins_written_by_the_schema_read_as_their_conditions()
    {
        Assert.Equal("""{"version":1,"all":[]}""", BuiltInFilters.AllEventsConditions.ToJson());
        Assert.Equal("""{"version":1,"all":[{"kind":"label","include":[],"leaveOut":[]}]}""", BuiltInFilters.DetectionsConditions.ToJson());
    }

    [Fact]
    public void At_most_32_conditions_those_in_OR_groups_counted()
    {
        FilterCondition one = new CameraCondition(Pick.Only("door"));
        var thirtyTwo = new FilterConditions([.. Enumerable.Repeat(one, 30), new AnyOfCondition([[one], [one]])]);
        var thirtyThree = new FilterConditions([.. Enumerable.Repeat(one, 31), new AnyOfCondition([[one], [one]])]);

        Assert.Empty(FilterConditions.Check(thirtyTwo));
        Assert.Equal(["conditions"], FilterConditions.Check(thirtyThree).Select(problem => problem.Path));
    }

    [Fact]
    public void Problems_name_the_condition_by_its_place()
    {
        var conditions = new FilterConditions(
        [
            new LabelCondition(Pick.Only("person"), 1.5),
            new ZoneCondition(Pick.Only(new ZonePick(null, null))),
            new CameraCondition(Pick.Only(" door")),
            new AnyOfCondition([[new AnyOfCondition([[new CameraCondition(Pick.Only("door"))]])], []]),
            new AnyOfCondition([]),
        ]);

        Assert.Equal(
            ["conditions[0].minConfidence", "conditions[1].include[0]", "conditions[2].include", "conditions[3].groups[0][0]", "conditions[3].groups[1]", "conditions[4].groups"],
            FilterConditions.Check(conditions).Select(problem => problem.Path));
    }

    [Fact]
    public void The_stateful_kinds_have_their_limits()
    {
        var conditions = new FilterConditions(
        [
            new DwellCondition([], AlertRuleRules.MinStaysSeconds - 1),
            new DwellCondition([ZonePick.ById("z")], AlertRuleRules.MaxStaysSeconds + 1),
            new CountCondition([], 2),
            new CountCondition([ZonePick.ById("z")], 0),
            new LineCrossedCondition(Pick.Any<string>(), "sideways", "elsewhere"),
            new MovingCondition([new ZonePick(null, null)]),
            new DwellCondition([ZonePick.ById("z")], AlertRuleRules.MinStaysSeconds),
            new CountCondition([ZonePick.ById("z")], FilterLimits.MaxZoneCount),
        ]);

        Assert.Equal(
            ["conditions[0].seconds", "conditions[1].seconds", "conditions[2].zones", "conditions[3].atLeast", "conditions[4].direction", "conditions[4].source", "conditions[5].zones[0]"],
            FilterConditions.Check(conditions).Select(problem => problem.Path));
    }

    [Fact]
    public void A_stays_rule_without_its_seconds_is_refused_and_if_stored_its_filter_matches_nothing()
    {
        // Today such a rule never matches (AlertRules.MatchStays asks seconds > 0); the rule editor refuses it. A row held anyway must not
        // become a filter that matches every visit of the zone, nor one that waits a default 30 s.
        var rule = new Bullseye.Control.Domain.Alerts.AlertRule("r", "Loitering", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z")) },
            new RuleTrigger(RuleTriggerKind.Stays), null, null, NoticeLevel.Normal, true, null, false, false, null, [], 0);
        var e = new FilterEvent("e", "door", AnalysisSources.ServerAnalytics, "person", DateTimeOffset.UnixEpoch, [new("person", 0.9, ["z"])],
            new Dictionary<string, string> { ["fact.zone.z"] = """[{"in":0,"dwell":600000,"moving":true,"count":1}]""" });

        Assert.Contains(AlertRuleRules.Check([rule]), problem => problem.Path.EndsWith("staysSeconds", StringComparison.Ordinal));
        FilterConditions conditions = FilterMigrationMap.WithFacts(rule);
        Assert.DoesNotContain(conditions.All, condition => condition is DwellCondition);
        Assert.False(conditions.Passes(e, new FilterContext([], TimeZoneInfo.Utc)));
        Assert.True(FilterMigrationMap.WithFacts(rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) }).Passes(e, new FilterContext([], TimeZoneInfo.Utc)));
    }
}
