using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// F4 (R5): the rules on filters. Their params are typed JSON with a version, a kind this release does not know is kept and does
/// nothing, and the reader gives an event's priority and whether it keeps footage from the on rules and their filters' predicates only (R7).
/// </summary>
public sealed class FilterRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly FilterContext Context = new([], TimeZoneInfo.Utc);

    private static Filter Filter(string id, string camera) =>
        new(id, id, null, FilterVisibility.Public, null, new FilterConditions([new CameraCondition(Pick.Only(camera))]), 1, null, Now, Now);

    private static FilterRule Rule(string filter, string kind, FilterRuleParams? @params, bool on = true, DateTimeOffset? offUntil = null) =>
        new($"r-{filter}-{kind}", filter, kind, @params, on, offUntil, null, Now, Now);

    private static FilterEvent On(string camera) => new("e1", camera, "server_analytics", "person", Now, [], new Dictionary<string, string>());

    [Theory]
    [InlineData(NoticeLevel.Normal, """{"version":1,"level":"normal"}""")]
    [InlineData(NoticeLevel.Important, """{"version":1,"level":"important"}""")]
    [InlineData(NoticeLevel.Critical, """{"version":1,"level":"critical"}""")]
    public void An_urgency_rule_keeps_its_level_as_typed_json_with_a_version(NoticeLevel level, string json)
    {
        Assert.Equal(json, FilterRuleParams.ToJson(new UrgencyParams(level)));
        Assert.Equal(new UrgencyParams(level), FilterRuleParams.FromJson(FilterRuleKinds.Urgency, json));
    }

    [Theory]
    [InlineData("""{"version":1,"level":"urgent"}""", NoticeLevel.Critical)]
    [InlineData("""{"version":1,"level":"normal"}""", NoticeLevel.Normal)]
    [InlineData("""{"version":1,"level":"important"}""", NoticeLevel.Important)]
    public void A_priority_rule_from_before_decision_79_reads_as_the_filters_urgency_urgent_being_critical(string json, NoticeLevel level)
    {
        Assert.Equal(new UrgencyParams(level), FilterRuleParams.FromJson(FilterRuleKinds.LegacyPriority, json));
    }

    [Theory]
    [InlineData(NoticeLevel.Normal, 1, NoticeLevel.Important)]
    [InlineData(NoticeLevel.Critical, 1, NoticeLevel.Critical)]
    [InlineData(NoticeLevel.Important, -1, NoticeLevel.Normal)]
    [InlineData(NoticeLevel.Normal, -1, NoticeLevel.Normal)]
    [InlineData(NoticeLevel.Normal, 2, NoticeLevel.Critical)]
    [InlineData(NoticeLevel.Critical, -2, NoticeLevel.Normal)]
    public void A_nudge_moves_the_filters_urgency_within_normal_and_critical(NoticeLevel urgency, int nudge, NoticeLevel level)
    {
        Assert.Equal(level, Urgencies.Nudged(urgency, nudge));
    }

    [Fact]
    public void A_users_own_quieter_nudge_on_a_critical_filter_lowers_the_channels_but_keeps_the_guarantee_and_a_kept_one_goes_as_before()
    {
        var mine = new Subscription("s", "u", "f", [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null) { Nudge = -1 };
        Subscription own = Urgencies.Effective(mine, NoticeLevel.Critical);
        Assert.Equal((NoticeLevel.Important, true, NoticeLevel.Critical), (own.Level, own.Guaranteed, Urgencies.TimingLevel(own, own.Level)));
        Subscription kept = Urgencies.Effective(mine with { NudgeKept = true }, NoticeLevel.Critical);
        Assert.Equal((NoticeLevel.Important, false, NoticeLevel.Important), (kept.Level, kept.Guaranteed, Urgencies.TimingLevel(kept, kept.Level)));
        Assert.False(Urgencies.Effective(mine, NoticeLevel.Important).Guaranteed);
    }

    [Fact]
    public void A_subscription_from_before_with_no_nudge_goes_at_its_own_level()
    {
        var old = new Subscription("s", "u", "f", [], NoticeLevel.Important, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null);
        Assert.Equal(NoticeLevel.Important, Urgencies.LevelOf(old, NoticeLevel.Critical));
        Assert.Equal(NoticeLevel.Critical, Urgencies.LevelOf(old with { Nudge = 0 }, NoticeLevel.Critical));
    }

    [Fact]
    public void An_urgency_never_reads_the_old_word_urgent_under_its_own_kind()
    {
        Assert.Null(FilterRuleParams.FromJson(FilterRuleKinds.Urgency, """{"version":1,"level":"urgent"}"""));
    }

    [Fact]
    public void A_filters_urgency_is_its_rules_level_normal_without_one_and_the_rules_off_for_a_while_do_not_move_it()
    {
        FilterRule critical = Rule("gate", FilterRuleKinds.Urgency, new UrgencyParams(NoticeLevel.Critical));
        Assert.Equal(NoticeLevel.Critical, FilterRuleReader.UrgencyOf([critical], "gate"));
        Assert.Equal(NoticeLevel.Normal, FilterRuleReader.UrgencyOf([critical], "yard"));
        Assert.Equal(NoticeLevel.Critical, FilterRuleReader.UrgencyOf([critical with { On = false, OffUntil = Now.AddHours(1) }], "gate"));
    }

    [Fact]
    public void Keep_footage_has_no_params_but_its_version()
    {
        Assert.Equal("""{"version":1}""", FilterRuleParams.ToJson(new KeepFootageParams()));
        Assert.Equal(new KeepFootageParams(), FilterRuleParams.FromJson(FilterRuleKinds.KeepFootage, """{"version":1}"""));
    }

    [Fact]
    public void A_follow_rule_names_its_camera_and_gives_no_verdict_and_a_filter_covers_the_cameras_it_lets_through()
    {
        Assert.Equal("""{"version":1,"camera_id":"gate"}""", FilterRuleParams.ToJson(new PtzAutotrackParams("gate")));
        Assert.Equal(new PtzAutotrackParams("gate"), FilterRuleParams.FromJson(FilterRuleKinds.PtzAutotrack, """{"version":1,"camera_id":"gate"}"""));
        Assert.Null(FilterRuleParams.FromJson(FilterRuleKinds.PtzAutotrack, """{"version":1,"camera_id":""}"""));
        Assert.Null(FilterRuleParams.FromJson(FilterRuleKinds.PtzAutotrack, """{"version":1}"""));
        Assert.Equal(RuleVerdict.None, FilterRuleReader.Of([Rule("f", FilterRuleKinds.PtzAutotrack, new PtzAutotrackParams("gate"))], new Dictionary<string, Filter> { ["f"] = Filter("f", "gate") }, On("gate"), Context, Now));

        Assert.True(FilterConditions.Everything.Covers("gate"));
        Assert.True(new FilterConditions([new CameraCondition(Pick.Only("gate", "yard"))]).Covers("gate"));
        Assert.False(new FilterConditions([new CameraCondition(Pick.Only("yard"))]).Covers("gate"));
        Assert.False(new FilterConditions([new CameraCondition(new Pick<string>([], ["gate"]))]).Covers("gate"));
        Assert.True(new FilterConditions([new AnyOfCondition([[new CameraCondition(Pick.Only("yard"))], [new CameraCondition(Pick.Only("gate"))]])]).Covers("gate"));
        Assert.False(new FilterConditions([new AnyOfCondition([[new CameraCondition(Pick.Only("yard"))]])]).Covers("gate"));
    }

    [Theory]
    [InlineData("priority", """{"version":2,"level":"urgent"}""")]
    [InlineData("priority", """{"version":1,"level":"loud"}""")]
    [InlineData("priority", "not json")]
    [InlineData("webhook", """{"version":1,"url":"https://example.invalid/"}""")]
    public void Params_this_release_cannot_read_are_null_and_their_rule_does_nothing(string kind, string json)
    {
        Assert.Null(FilterRuleParams.FromJson(kind, json));
        RuleVerdict verdict = FilterRuleReader.Of([Rule("f", kind, null)], new Dictionary<string, Filter> { ["f"] = Filter("f", "gate") }, On("gate"), Context, Now);
        Assert.Equal(RuleVerdict.None, verdict);
    }

    [Fact]
    public void An_event_is_urgent_and_keeps_footage_when_a_filter_it_passes_carries_those_rules()
    {
        var filters = new Dictionary<string, Filter> { ["gate"] = Filter("gate", "gate"), ["yard"] = Filter("yard", "yard") };
        FilterRule[] rules =
        [
            Rule("gate", FilterRuleKinds.Urgency, new UrgencyParams(NoticeLevel.Critical)),
            Rule("yard", FilterRuleKinds.Urgency, new UrgencyParams(NoticeLevel.Normal)),
            Rule("yard", FilterRuleKinds.KeepFootage, new KeepFootageParams()),
        ];

        Assert.Equal(new RuleVerdict(NoticeLevel.Critical, false), FilterRuleReader.Of(rules, filters, On("gate"), Context, Now));
        Assert.Equal(new RuleVerdict(NoticeLevel.Normal, true), FilterRuleReader.Of(rules, filters, On("yard"), Context, Now));
        Assert.Equal(RuleVerdict.None, FilterRuleReader.Of(rules, filters, On("drive"), Context, Now));
    }

    [Fact]
    public void A_rule_that_is_off_or_off_until_later_does_nothing_and_comes_back_on_its_own()
    {
        var filters = new Dictionary<string, Filter> { ["gate"] = Filter("gate", "gate") };
        FilterRule urgent = Rule("gate", FilterRuleKinds.Urgency, new UrgencyParams(NoticeLevel.Critical));

        Assert.Equal(RuleVerdict.None, FilterRuleReader.Of([urgent with { On = false }], filters, On("gate"), Context, Now));
        FilterRule muted = urgent with { OffUntil = Now.AddHours(1) };
        Assert.Equal(RuleVerdict.None, FilterRuleReader.Of([muted], filters, On("gate"), Context, Now));
        Assert.Equal(NoticeLevel.Critical, FilterRuleReader.Of([muted], filters, On("gate"), Context, Now.AddHours(1)).Urgency);
    }

    [Fact]
    public void Only_filters_that_carry_an_on_rule_are_checked()
    {
        var checkedFilters = new List<string>();
        var filters = new Dictionary<string, Filter> { ["gate"] = Filter("gate", "gate"), ["plain"] = Filter("plain", "gate"), ["off"] = Filter("off", "gate") };
        FilterRule[] rules =
        [
            Rule("gate", FilterRuleKinds.KeepFootage, new KeepFootageParams()),
            Rule("off", FilterRuleKinds.KeepFootage, new KeepFootageParams(), on: false),
        ];

        Assert.Equal(["gate"], FilterRuleReader.Carrying(rules, Now));
        Assert.True(FilterRuleReader.Of(rules, filters, On("gate"), Context, Now, checkedFilters.Add).KeepsFootage);
        Assert.Equal(["gate"], checkedFilters);
    }
}
