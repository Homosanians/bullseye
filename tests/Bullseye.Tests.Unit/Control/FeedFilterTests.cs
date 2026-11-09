using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The one filter of the Alerts feed, Search and the timeline (1d Task 15d): include, leave out, zones by name.</summary>
public sealed class FeedFilterTests
{
    private static readonly (string CameraId, string ZoneId, string Name)[] Zones =
    [
        ("gate", "z-gate-street", "Street"),
        ("gate", "z-gate-drive", "Dune"),
        ("yard", "z-yard-street", "street"),
        ("yard", "z-yard-lawn", "Lawn"),
    ];

    private static FeedFilter Parse(params (string Name, string Value)[] query)
    {
        (FeedFilter filter, IReadOnlyList<RuleProblem> problems) = FeedFilter.FromQuery(name => [.. query.Where(pair => pair.Name == name).Select(pair => pair.Value)]);
        Assert.Empty(problems);
        return filter;
    }

    private static FeedFacts At(string camera, string? zone = null, string label = "person", string source = "server_analytics") =>
        new(camera, zone is null ? [] : [zone], label, source, label);

    [Fact]
    public void Leave_out_street_on_two_cameras_keeps_everything_else()
    {
        ResolvedFilter filter = Parse(("notZone", "name:Street")).Resolve(Zones);

        Assert.False(filter.Passes(At("gate", "z-gate-street")));
        Assert.False(filter.Passes(At("yard", "z-yard-street")));
        Assert.True(filter.Passes(At("gate", "z-gate-drive")));
        Assert.True(filter.Passes(At("yard", "z-yard-lawn")));
        Assert.True(filter.Passes(At("porch")));
    }

    [Fact]
    public void A_zone_name_picks_that_zone_on_every_camera_and_a_camera_given_one_later_joins()
    {
        FeedFilter filter = Parse(("zone", "name:street"));
        Assert.Equal(["z-gate-street", "z-yard-street"], filter.Resolve(Zones).ZoneIn!.Order());

        // The name is kept as a name: resolved again against the zones of the moment, a new camera's Street joins.
        ResolvedFilter later = filter.Resolve([.. Zones, ("porch", "z-porch-street", "STREET")]);
        Assert.True(later.Passes(At("porch", "z-porch-street")));
        Assert.False(later.Passes(At("porch")));
    }

    [Fact]
    public void A_zone_asked_by_a_name_no_zone_has_passes_nothing()
    {
        ResolvedFilter filter = Parse(("zone", "name:Pool")).Resolve(Zones);

        Assert.Empty(filter.ZoneIn!);
        Assert.False(filter.Passes(At("gate", "z-gate-street")));
    }

    [Fact]
    public void Leave_out_lists_cover_cameras_labels_and_sources()
    {
        ResolvedFilter filter = Parse(("notCamera", "yard"), ("notLabel", "animal"), ("notSource", "onvif_profile_m")).Resolve(Zones);

        Assert.True(filter.Passes(At("gate")));
        Assert.False(filter.Passes(At("yard")));
        Assert.False(filter.Passes(At("gate", label: "animal")));
        Assert.False(filter.Passes(At("gate", source: "onvif_profile_m")));
    }

    [Fact]
    public void An_event_without_objects_fails_an_asked_label_and_passes_a_label_left_out()
    {
        var motion = new FeedFacts("gate", [], null, "onvif_profile_m", "motion");

        Assert.False(Parse(("label", "person")).Resolve(Zones).Passes(motion));
        Assert.True(Parse(("notLabel", "person")).Resolve(Zones).Passes(motion));
        Assert.True(Parse(("notZone", "z-gate-street")).Resolve(Zones).Passes(motion));
    }

    [Fact]
    public void Every_problem_is_reported_at_its_parameter()
    {
        string[] many = [.. Enumerable.Range(0, AlertRuleRules.MaxEntries + 1).Select(n => $"c{n}")];
        (_, IReadOnlyList<RuleProblem> problems) = FeedFilter.FromQuery(name => name switch
        {
            "notCamera" => many,
            "zone" => ["name:"],
            "label" => [" person"],
            "urgency" => ["loud"],
            _ => [],
        });

        Assert.Equal(["label", "notCamera", "urgency", "zone"], problems.Select(problem => problem.Path).Distinct().Order());
    }

    [Fact]
    public void The_urgency_s_old_name_and_value_are_still_read_for_one_release()
    {
        // A cached app still sends priority=urgent; a view kept before says "priority":"urgent". Both read as critical, the
        // new name wins when both come, and only the new name is written.
        Assert.Equal(NoticeLevel.Critical, Parse(("priority", "urgent")).Urgency);
        Assert.Equal(NoticeLevel.Normal, Parse(("priority", "normal")).Urgency);
        Assert.Equal(NoticeLevel.Normal, Parse(("urgency", "normal"), ("priority", "urgent")).Urgency);
        Assert.Equal(["priority"], FeedFilter.FromQuery(name => name == "priority" ? ["loud"] : []).Problems.Select(problem => problem.Path));

        FeedFilter? kept = FeedFilter.FromJson("""{"rules":{"include":["r1"]},"priority":"urgent"}""");
        Assert.NotNull(kept);
        Assert.Equal(NoticeLevel.Critical, kept.Urgency);
        Assert.Contains("\"urgency\":\"critical\"", kept.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("priority", kept.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_view_s_filter_reads_back_as_it_was_saved()
    {
        FeedFilter filter = Parse(("camera", "gate"), ("notZone", "name:Street"), ("zone", "z-gate-drive"), ("label", "person"), ("rule", "r1"), ("urgency", "critical"));

        FeedFilter? read = FeedFilter.FromJson(filter.ToJson());

        Assert.NotNull(read);
        Assert.Equal(["gate"], read.Conditions.Cameras.Include);
        Assert.Equal([ZonePick.ById("z-gate-drive")], read.Conditions.Zones.Include);
        Assert.Equal([ZonePick.ByName("Street")], read.Conditions.Zones.LeaveOut);
        Assert.Equal(["r1"], read.Rules.Include);
        Assert.Equal(NoticeLevel.Critical, read.Urgency);
        Assert.Null(FeedFilter.FromJson("not json"));
    }
}
