using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// "Why is this here?": each condition of a filter re-checked against one stored event by the filter's own in-memory form, or
/// returned as counted at the time when it reads facts a track gathered as it went (never guessed from the one event).
/// </summary>
public sealed class FilterExplainTests
{
    private static readonly DateTimeOffset Evening = new(2026, 10, 13, 19, 30, 0, TimeSpan.Zero);

    private static readonly FilterContext Box = new(
        [new FilterZone("gate", "z-porch", "Porch"), new FilterZone("gate", "z-drive", "Drive")],
        TimeZoneInfo.Utc,
        [new FilterCamera("gate", false, [(CameraEventSources.ProfileT, CameraEventKinds.Motion)])]);

    private static readonly FilterEvent Person = new("e1", "gate", AnalysisSources.ServerAnalytics, "person", Evening,
        [new FilterObject("person", 0.87, ["z-porch"])]);

    private static readonly FilterEvent CameraMotion = new("e2", "gate", CameraEventSources.ProfileT, CameraEventKinds.Motion, Evening, []);

    private static Pick<string> Only(params string[] values) => new(values, []);

    private static WeekSchedule Hours(int from, int to)
    {
        string day = new([.. Enumerable.Range(0, WeekSchedule.HoursInDay).Select(hour => (from <= to ? hour >= from && hour < to : hour >= from || hour < to) ? '1' : '0')]);
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, WeekSchedule.DaysInWeek)], out WeekSchedule? schedule));
        return schedule;
    }

    private static ConditionCheck One(FilterCondition condition, FilterEvent e) => FilterExplain.Check(new FilterConditions([condition]), e, Box).Single().State;

    public static TheoryData<string, FilterCondition, FilterCondition> Stateless => new()
    {
        { CameraCondition.Name, new CameraCondition(Only("gate")), new CameraCondition(Only("yard")) },
        { SourceCondition.Name, new SourceCondition(Only(AnalysisSources.ServerAnalytics)), new SourceCondition(Only(CameraEventSources.ProfileM)) },
        { KindCondition.Name, new KindCondition(Only("person")), new KindCondition(new Pick<string>([], ["person"])) },
        { TimeCondition.Name, new TimeCondition(Hours(18, 7)), new TimeCondition(Hours(7, 18)) },
        { LabelCondition.Name, new LabelCondition(Only("person"), 0.6), new LabelCondition(Only("person"), 0.9) },
        { ZoneCondition.Name, new ZoneCondition(new Pick<ZonePick>([new ZonePick("Porch", null)], [])), new ZoneCondition(new Pick<ZonePick>([new ZonePick(null, "z-drive")], [])) },
        {
            AnyOfCondition.Name,
            new AnyOfCondition([[new CameraCondition(Only("yard"))], [new LabelCondition(Only("person"), null)]]),
            new AnyOfCondition([[new CameraCondition(Only("yard"))], [new LabelCondition(Only("car"), null)]])
        },
    };

    [Theory]
    [MemberData(nameof(Stateless))]
    public void A_stateless_condition_is_re_checked_both_ways(string kind, FilterCondition matched, FilterCondition notMatched)
    {
        Assert.Equal(kind, matched.Kind);
        Assert.Equal(ConditionCheck.Matched, One(matched, Person));
        Assert.Equal(ConditionCheck.NotMatched, One(notMatched, Person));
    }

    [Fact]
    public void Counted_is_re_checked_against_the_camera_as_it_is_now()
    {
        Assert.Equal(ConditionCheck.Matched, One(new CountedCondition(), CameraMotion));
        Assert.Equal(ConditionCheck.NotMatched, One(new CountedCondition(), Person));
    }

    [Fact]
    public void An_object_condition_says_what_the_object_had()
    {
        ConditionExplained label = FilterExplain.Check(new FilterConditions([new LabelCondition(Only("person"), 0.6)]), Person, Box).Single();
        ConditionExplained zone = FilterExplain.Check(new FilterConditions([new ZoneCondition(new Pick<ZonePick>([new ZonePick(null, "z-drive")], []))]), Person, Box).Single();

        Assert.Equal((0, LabelCondition.Name, 0.87), (label.Index, label.Kind, label.Score));
        Assert.Equal(["z-porch"], zone.ZonesEntered);
        Assert.Equal(ConditionCheck.NotMatched, One(new LabelCondition(Only("person"), null), CameraMotion));
    }

    public static TheoryData<FilterCondition> Stateful => new()
    {
        new DwellCondition([new ZonePick("Porch", null)], 30),
        new MovingCondition([new ZonePick("Porch", null)]),
        new FirstStepCondition(),
        new CountCondition([new ZonePick("Porch", null)], 2),
        new LineCrossedCondition(Only("Gate line")),
    };

    [Theory]
    [MemberData(nameof(Stateful))]
    public void A_stateful_condition_is_counted_at_the_time_never_guessed(FilterCondition condition)
    {
        // The event holds none of the facts these read: re-checked, each would say no.
        Assert.Equal(ConditionCheck.CountedAtTheTime, One(condition, Person));
    }

    [Fact]
    public void An_or_group_with_a_stateful_condition_is_counted_only_when_the_rest_of_it_matches()
    {
        var dwell = new DwellCondition([new ZonePick("Porch", null)], 30);
        Assert.Equal(ConditionCheck.CountedAtTheTime, One(new AnyOfCondition([[new CameraCondition(Only("gate")), dwell]]), Person));
        Assert.Equal(ConditionCheck.NotMatched, One(new AnyOfCondition([[new CameraCondition(Only("yard")), dwell]]), Person));
        Assert.Equal(ConditionCheck.Matched, One(new AnyOfCondition([[new CameraCondition(Only("yard")), dwell], [new KindCondition(Only("person"))]]), Person));
    }

    [Fact]
    public void Each_condition_keeps_its_place_in_the_filter()
    {
        IReadOnlyList<ConditionExplained> lines = FilterExplain.Check(
            new FilterConditions([new CameraCondition(Only("gate")), new FirstStepCondition(), new LabelCondition(Only("car"), null)]), Person, Box);

        Assert.Equal(
            [(0, ConditionCheck.Matched), (1, ConditionCheck.CountedAtTheTime), (2, ConditionCheck.NotMatched)],
            lines.Select(line => (line.Index, line.State)));
    }
}
