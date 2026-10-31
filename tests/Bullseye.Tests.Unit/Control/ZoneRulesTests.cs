using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class ZoneRulesTests
{
    private static readonly ZonePoint?[] Triangle = [new ZonePoint(0.1, 0.1), new ZonePoint(0.9, 0.1), new ZonePoint(0.5, 0.8)];

    private static ZoneDraft Draft(string name, string kind = "alert", IReadOnlyList<ZonePoint?>? points = null, IReadOnlyList<string?>? labels = null, double? minBoxHeight = null, string? id = null) =>
        new(id, name, kind, points ?? Triangle, labels ?? (kind == "alert" ? ["person"] : []), null, minBoxHeight, "zone-blue");

    private static int _made;

    private static ZoneCheck Check(IReadOnlyList<ZoneDraft?>? drafts, params string[] kept) =>
        ZoneRules.Check(drafts, kept, () => $"new-{Interlocked.Increment(ref _made)}");

    [Fact]
    public void More_than_sixteen_zones_are_refused_on_the_list()
    {
        ZoneDraft[] sixteen = [.. Enumerable.Range(1, 16).Select(i => Draft($"Zone {i}"))];

        Assert.Equal(16, Check(sixteen).Zones.Count);
        ZoneCheck seventeen = Check([.. sixteen, Draft("Zone 17")]);

        ZoneProblem problem = Assert.Single(seventeen.Problems);
        Assert.Equal(new ZoneProblem("zones", "A camera has at most 16 zones."), problem);
        Assert.Empty(seventeen.Zones);
    }

    [Fact]
    public void A_point_outside_zero_to_one_is_refused_on_that_point()
    {
        ZoneCheck check = Check([Draft("Gate"), Draft("Drive", points: [new ZonePoint(0, 0), new ZonePoint(1.01, 0.5), new ZonePoint(1, 1), new ZonePoint(0.5, double.NaN), null])]);

        Assert.Equal(
            [
                new ZoneProblem("zones[1].points[1]", "Must be within the picture: x and y from 0 to 1."),
                new ZoneProblem("zones[1].points[3]", "Must be within the picture: x and y from 0 to 1."),
                new ZoneProblem("zones[1].points[4]", "Must be within the picture: x and y from 0 to 1."),
            ],
            check.Problems);
    }

    [Fact]
    public void A_zone_has_three_to_thirty_two_points()
    {
        ZonePoint?[] many = [.. Enumerable.Range(0, 33).Select(i => (ZonePoint?)new ZonePoint(i / 40.0, 0.5))];

        Assert.Equal(new ZoneProblem("zones[0].points", "A zone has 3 to 32 points."), Assert.Single(Check([Draft("Line", points: [.. Triangle.Take(2)])]).Problems));
        Assert.Equal(new ZoneProblem("zones[0].points", "A zone has 3 to 32 points."), Assert.Single(Check([Draft("Many", points: many)]).Problems));
        Assert.Empty(Check([Draft("Most", points: many[..32])]).Problems);
    }

    [Fact]
    public void Labels_on_an_exclude_zone_are_refused()
    {
        ZoneCheck check = Check([Draft("Tree", "exclude", labels: ["person"]), Draft("Road", "motion_mask", labels: ["vehicle"]), Draft("Hedge", "exclude")]);

        Assert.Equal(
            [
                new ZoneProblem("zones[0].labels", "Only an alert zone has labels."),
                new ZoneProblem("zones[1].labels", "Only an alert zone has labels."),
            ],
            check.Problems);
    }

    [Fact]
    public void An_alert_zone_takes_person_vehicle_and_animal_each_once()
    {
        ZoneCheck check = Check([Draft("Gate", labels: ["person", "cat", "person"])]);

        Assert.Equal(
            [
                new ZoneProblem("zones[0].labels[1]", "Must be person, vehicle or animal."),
                new ZoneProblem("zones[0].labels[2]", "Each label may be listed once."),
            ],
            check.Problems);
    }

    [Fact]
    public void Two_zones_of_one_camera_with_one_name_are_refused()
    {
        ZoneCheck check = Check([Draft("Dune"), Draft("Gate"), Draft(" dune ")]);

        Assert.Equal(new ZoneProblem("zones[2].name", "Another zone of this camera has this name."), Assert.Single(check.Problems));

        // A name is 1 to 40 characters once the spaces around it are gone.
        Assert.Equal("zones[0].name", Assert.Single(Check([Draft("   ")]).Problems).Path);
        Assert.Equal("zones[0].name", Assert.Single(Check([Draft(new string('n', 41))]).Problems).Path);
        Assert.Equal("Gate", Assert.Single(Check([Draft("  Gate ")]).Zones).Name);
    }

    [Fact]
    public void A_zone_minimum_size_outside_zero_to_thirty_is_refused()
    {
        string message = "Must be a number from 0 to 30 percent of the picture's height, or none for the camera's own.";

        Assert.Equal(new ZoneProblem("zones[0].minBoxHeight", message), Assert.Single(Check([Draft("Far", minBoxHeight: 30.1)]).Problems));
        Assert.Equal(new ZoneProblem("zones[0].minBoxHeight", message), Assert.Single(Check([Draft("Far", minBoxHeight: -1)]).Problems));
        Assert.Single(Check([Draft("Far", minBoxHeight: double.NaN)]).Problems);
        Assert.Empty(Check([Draft("Far", minBoxHeight: 0), Draft("Near", minBoxHeight: 30), Draft("Camera's", minBoxHeight: null)]).Problems);
    }

    [Fact]
    public void A_schedule_belongs_to_an_alert_zone_and_has_seven_days_of_twenty_four_hours()
    {
        string[] week = [.. Enumerable.Repeat(new string('1', 24), 7)];

        Assert.NotNull(Assert.Single(Check([Draft("Gate") with { Schedule = week }]).Zones).Schedule);
        Assert.Equal(new ZoneProblem("zones[0].schedule", "Must be 7 days, Monday first, each of 24 hours written 0 or 1."), Assert.Single(Check([Draft("Gate") with { Schedule = [.. week.Take(6)] }]).Problems));
        Assert.Equal(new ZoneProblem("zones[0].schedule", "Only an alert zone has a schedule."), Assert.Single(Check([Draft("Tree", "exclude") with { Schedule = week }]).Problems));
    }

    [Fact]
    public void A_kind_and_a_colour_are_needed()
    {
        ZoneCheck check = Check([Draft("Gate", "fence") with { Labels = [] }, Draft("Yard") with { Color = "Blue!" }, Draft("Drive") with { Color = null }, null]);

        Assert.Equal(
            [
                new ZoneProblem("zones[0].kind", "Must be alert, exclude or motion_mask."),
                new ZoneProblem("zones[1].color", "Must be the name of a colour: lower-case letters, digits and dashes."),
                new ZoneProblem("zones[2].color", "Must be the name of a colour: lower-case letters, digits and dashes."),
                new ZoneProblem("zones[3]", "The zone is empty."),
            ],
            check.Problems);
        Assert.Equal(new ZoneProblem("zones", "The zones must be a list."), Assert.Single(Check(null).Problems));
    }

    [Fact]
    public void A_zone_keeps_its_id_only_when_it_is_one_of_the_cameras_own()
    {
        ZoneCheck check = Check([Draft("Gate", id: "kept-1"), Draft("Yard", id: "another-cameras"), Draft("Drive"), Draft("Copy", id: "kept-1")], "kept-1");

        string[] ids = [.. check.Zones.Select(zone => zone.Id)];
        Assert.Equal("kept-1", ids[0]);
        Assert.StartsWith("new-", ids[1], StringComparison.Ordinal);
        Assert.StartsWith("new-", ids[2], StringComparison.Ordinal);
        Assert.StartsWith("new-", ids[3], StringComparison.Ordinal);
        Assert.Equal(4, ids.Distinct().Count());
    }
}
