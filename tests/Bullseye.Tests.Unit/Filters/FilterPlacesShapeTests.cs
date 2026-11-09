using Bullseye.Control.Domain.Filters;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The editor chooses zones in one place only (Where, per camera) and "moving" is a switch over them. A filter opened in the editor
/// has its older zone and "entered moving" conditions moved into the cameras' own OR group: a group per camera holding the camera, its zones,
/// the object condition again (so the object in the zone is the one with the label, and a least confidence still lets weak detections through),
/// and "entered them moving" over the same zones. Stored older filters are never rewritten on the box; the two shapes must let the same events
/// through, read by the domain's own reader, on the 42 events of the condition table.
/// </summary>
public sealed class FilterPlacesShapeTests
{
    public static TheoryData<string> Pairs => [.. Table.Keys];

    private static Dictionary<string, (string Old, string New)> Table { get; } = new(StringComparer.Ordinal)
    {
        ["a migrated Enters rule by zone id, with its label, least confidence, score, leave out and PTZ whole picture"] = (
            """
            [{"kind":"camera","include":["door","yard"],"leaveOut":[]},
             {"kind":"zone","include":[{"id":"z-porch"},{"id":"z-street"}],"leaveOut":[],"wholeFrameWhenPtzAway":true},
             {"kind":"label","include":["person"],"leaveOut":[],"minConfidence":0.2},
             {"kind":"moving","zones":[{"id":"z-porch"},{"id":"z-street"}],"wholeFrameWhenPtzAway":true,"minScore":0.4,"leaveOut":[{"id":"z-drive"}]}]
            """,
            """
            [{"kind":"any_of","groups":[
               [{"kind":"camera","include":["door"],"leaveOut":[]},
                {"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[],"wholeFrameWhenPtzAway":true},
                {"kind":"label","include":["person"],"leaveOut":[],"minConfidence":0.2},
                {"kind":"moving","zones":[{"id":"z-porch"}],"wholeFrameWhenPtzAway":true,"minScore":0.4,"leaveOut":[{"id":"z-drive"}]}],
               [{"kind":"camera","include":["yard"],"leaveOut":[]},
                {"kind":"zone","include":[{"id":"z-street"}],"leaveOut":[],"wholeFrameWhenPtzAway":true},
                {"kind":"label","include":["person"],"leaveOut":[],"minConfidence":0.2},
                {"kind":"moving","zones":[{"id":"z-street"}],"wholeFrameWhenPtzAway":true,"minScore":0.4,"leaveOut":[{"id":"z-drive"}]}]]},
             {"kind":"label","include":["person"],"leaveOut":[],"minConfidence":0.2}]
            """),
        ["zones named by name, any case, inside the cameras picked"] = (
            """
            [{"kind":"camera","include":["door","yard"],"leaveOut":[]},
             {"kind":"zone","include":[{"name":"Porch"},{"name":"street"}],"leaveOut":[]},
             {"kind":"label","include":["car"],"leaveOut":[]},
             {"kind":"moving","zones":[{"name":"porch"},{"name":"Street"}]}]
            """,
            """
            [{"kind":"any_of","groups":[
               [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},
                {"kind":"label","include":["car"],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-porch"}]}],
               [{"kind":"camera","include":["yard"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-street"}],"leaveOut":[]},
                {"kind":"label","include":["car"],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-street"}]}]]},
             {"kind":"label","include":["car"],"leaveOut":[]}]
            """),
        ["no camera picked: each zone's own camera"] = (
            """
            [{"kind":"zone","include":[{"id":"z-porch"},{"id":"z-gate-street"},{"id":"z-yard"}],"leaveOut":[]},
             {"kind":"moving","zones":[{"id":"z-porch"},{"id":"z-gate-street"},{"id":"z-yard"}]}]
            """,
            """
            [{"kind":"any_of","groups":[
               [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-porch"}]}],
               [{"kind":"camera","include":["gate"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-gate-street"}],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-gate-street"}]}],
               [{"kind":"camera","include":["yard"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-yard"}],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-yard"}]}]]}]
            """),
        ["a zone moved without moving, beside a label: the object in the zone has the label"] = (
            """
            [{"kind":"camera","include":["door"],"leaveOut":[]},
             {"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},
             {"kind":"label","include":["person"],"leaveOut":[]}]
            """,
            """
            [{"kind":"any_of","groups":[
               [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},
                {"kind":"label","include":["person"],"leaveOut":[]}]]},
             {"kind":"label","include":["person"],"leaveOut":[]}]
            """),
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void The_older_shape_and_the_cameras_own_group_let_the_same_events_through(string pair)
    {
        (string old, string moved) = Table[pair];
        FilterConditions before = Read(old);
        FilterConditions after = Read(moved);

        string[] passedBefore = Passing(before);
        string[] passedAfter = Passing(after);

        Assert.Equal(passedBefore, passedAfter);
        // The box takes the new shape on Save: no problem with a label or "moving" inside the cameras' groups.
        Assert.Empty(FilterConditions.Check(after));
        Assert.NotEmpty(passedBefore);
        Assert.NotEqual(FilterConditionEquivalenceTests.FixtureEvents.Count, passedBefore.Length);
    }

    [Fact]
    public void Moving_anywhere_beside_a_zone_is_not_the_same_filter_as_entering_the_zone_moving()
    {
        // Why the switch is written inside each camera's group with that group's zones, never as one "moving" beside the places.
        FilterConditions besideTheZone = Read(
            """
            [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},{"kind":"moving","zones":[]}]
            """);
        FilterConditions intoTheZone = Read(
            """
            [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},{"kind":"moving","zones":[{"id":"z-porch"}]}]
            """);

        Assert.NotEqual(Passing(besideTheZone), Passing(intoTheZone));
    }

    [Fact]
    public void Without_the_label_in_the_group_a_car_in_the_zone_beside_a_person_outside_it_would_pass()
    {
        // The reason the editor writes the object condition into each group: bound to one object only inside a group.
        FilterConditions labelOutside = Read(
            """
            [{"kind":"any_of","groups":[[{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]}]]},
             {"kind":"label","include":["person"],"leaveOut":[]}]
            """);
        FilterConditions older = Read(
            """
            [{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"zone","include":[{"id":"z-porch"}],"leaveOut":[]},
             {"kind":"label","include":["person"],"leaveOut":[]}]
            """);

        Assert.NotEqual(Passing(older), Passing(labelOutside));
    }

    private static FilterConditions Read(string all) =>
        FilterConditions.FromJson($$"""{"version":1,"all":{{all}}}""") ?? throw new InvalidOperationException("The domain reader refused: " + all);

    private static string[] Passing(FilterConditions conditions) =>
        [.. FilterConditionEquivalenceTests.FixtureEvents
            .Where(e => conditions.Passes(e, FilterConditionEquivalenceTests.FixtureContext))
            .Select(e => e.Id)
            .Order(StringComparer.Ordinal)];
}
