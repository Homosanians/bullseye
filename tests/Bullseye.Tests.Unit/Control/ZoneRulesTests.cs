using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class ZoneRulesTests
{
    private static readonly ZonePoint?[] Triangle = [new ZonePoint(0.1, 0.1), new ZonePoint(0.9, 0.1), new ZonePoint(0.5, 0.8)];

    private static ZoneDraft Draft(string name, string kind = "zone", IReadOnlyList<ZonePoint?>? points = null, IReadOnlyList<string?>? labels = null, double? minBoxHeight = null, string? id = null) =>
        new(id, name, kind, points ?? Triangle, labels ?? [], null, minBoxHeight, "zone-blue");

    private static int _made;

    private static ZoneCheck Check(IReadOnlyList<ZoneDraft?>? drafts, params string[] kept) =>
        ZoneRules.Check(drafts, kept, () => $"new-{Interlocked.Increment(ref _made)}");

    [Fact]
    public void More_than_sixteen_zones_and_masks_are_refused_on_the_list()
    {
        ZoneDraft[] sixteen = [.. Enumerable.Range(1, 16).Select(i => Draft($"Zone {i}", i % 2 == 0 ? "zone" : "object_mask"))];

        Assert.Equal(16, Check(sixteen).Zones.Count);
        ZoneCheck seventeen = Check([.. sixteen, Draft("Mask 17", "motion_mask")]);

        ZoneProblem problem = Assert.Single(seventeen.Problems);
        Assert.Equal(new ZoneProblem("zones", "A camera has at most 16 zones and masks together."), problem);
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
    public void A_zone_or_mask_has_three_to_twenty_four_points()
    {
        ZonePoint?[] many = [.. Enumerable.Range(0, 25).Select(i => (ZonePoint?)new ZonePoint(i / 40.0, 0.5))];
        var problem = new ZoneProblem("zones[0].points", "A zone or mask has 3 to 24 points.");

        Assert.Equal(problem, Assert.Single(Check([Draft("Line", points: [.. Triangle.Take(2)])]).Problems));
        Assert.Equal(problem, Assert.Single(Check([Draft("Many", points: many)]).Problems));
        Assert.Equal(problem, Assert.Single(Check([Draft("Many", "object_mask", points: many)]).Problems));
        Assert.Empty(Check([Draft("Most", points: many[..24])]).Problems);
    }

    [Fact]
    public void The_kinds_are_named_by_what_they_do_and_the_old_names_are_still_read()
    {
        ZoneCheck check = Check([Draft("Gate", "zone"), Draft("Cars", "object_mask"), Draft("Trees", "motion_mask"), Draft("Old gate", "alert"), Draft("Old tree", "exclude")]);

        Assert.Equal([ZoneKind.Zone, ZoneKind.ObjectMask, ZoneKind.MotionMask, ZoneKind.Zone, ZoneKind.ObjectMask], check.Zones.Select(zone => zone.Kind));
        Assert.Equal(["zone", "object_mask", "motion_mask"], new[] { ZoneKind.Zone, ZoneKind.ObjectMask, ZoneKind.MotionMask }.Select(ZoneRules.NameOf));
    }

    [Fact]
    public void A_privacy_mask_is_a_fourth_kind_with_no_labels_schedule_or_size()
    {
        string[] week = [.. Enumerable.Repeat(new string('1', 24), 7)];
        ZoneCheck check = Check([Draft("Neighbour", "privacy_mask")]);

        Zone mask = Assert.Single(check.Zones);
        Assert.Equal(ZoneKind.PrivacyMask, mask.Kind);
        Assert.Equal("privacy_mask", ZoneRules.NameOf(ZoneKind.PrivacyMask));
        Assert.Equal(
            [
                new ZoneProblem("zones[0].labels", "Only an object mask has labels."),
                new ZoneProblem("zones[1].schedule", "A mask has no schedule."),
                new ZoneProblem("zones[2].minBoxHeight", "A privacy mask has no minimum size."),
            ],
            Check([
                Draft("Window", "privacy_mask", labels: ["person"]),
                Draft("Door", "privacy_mask") with { Schedule = week },
                Draft("Yard", "privacy_mask", minBoxHeight: 5),
            ]).Problems);
    }

    [Fact]
    public void Privacy_masks_count_towards_the_sixteen()
    {
        ZoneDraft[] sixteen = [.. Enumerable.Range(1, 16).Select(i => Draft($"Mask {i}", "privacy_mask"))];

        Assert.Equal(16, Check(sixteen).Zones.Count);
        Assert.Equal(new ZoneProblem("zones", "A camera has at most 16 zones and masks together."), Assert.Single(Check([.. sixteen, Draft("Zone 17")]).Problems));
    }

    [Fact]
    public void An_object_mask_takes_labels_and_none_means_every_label()
    {
        ZoneCheck check = Check([Draft("Parked cars", "object_mask", labels: ["vehicle"]), Draft("Hedge", "object_mask")]);

        Assert.Equal([["vehicle"], []], check.Zones.Select(zone => zone.Labels));
        Assert.Equal(
            new ZoneProblem("zones[0].labels", "Only an object mask has labels."),
            Assert.Single(Check([Draft("Road", "motion_mask", labels: ["vehicle"])]).Problems));
    }

    [Fact]
    public void A_zones_labels_and_schedule_from_an_older_client_are_taken_and_dropped()
    {
        string[] week = [.. Enumerable.Repeat(new string('1', 24), 7)];

        // A tab of the web app from before a project decision sends an alert zone with labels and hours: they live on filters now.
        Zone zone = Assert.Single(Check([Draft("Gate", "alert", labels: ["person", "cat"]) with { Schedule = week }]).Zones);

        Assert.Equal((ZoneKind.Zone, 0, (WeekSchedule?)null), (zone.Kind, zone.Labels.Count, zone.Schedule));
        Assert.Equal(new ZoneProblem("zones[0].schedule", "A mask has no schedule."), Assert.Single(Check([Draft("Tree", "object_mask") with { Schedule = week }]).Problems));
    }

    [Fact]
    public void An_object_mask_takes_person_vehicle_and_animal_each_once()
    {
        ZoneCheck check = Check([Draft("Gate", "object_mask", labels: ["person", "cat", "person"])]);

        Assert.Equal(
            [
                new ZoneProblem("zones[0].labels[1]", "Must be person, vehicle or animal."),
                new ZoneProblem("zones[0].labels[2]", "Each label may be listed once."),
            ],
            check.Problems);
    }

    [Fact]
    public void A_shape_of_more_than_twenty_four_corners_is_simplified_to_twenty_four_keeping_its_corners_in_order()
    {
        // A square with seven extra corners on each side, nearly on its edges: those go first, the square's corners stay.
        var corners = new List<ZonePoint>();
        (double X, double Y)[] square = [(0.1, 0.1), (0.9, 0.1), (0.9, 0.9), (0.1, 0.9)];
        for (int side = 0; side < 4; side++)
        {
            (double x0, double y0) = square[side];
            (double x1, double y1) = square[(side + 1) % 4];
            corners.Add(new ZonePoint(x0, y0));
            for (int step = 1; step <= 7; step++)
            {
                double t = step / 8.0;
                corners.Add(new ZonePoint(x0 + ((x1 - x0) * t) + (step % 2 * 0.001), y0 + ((y1 - y0) * t) + (step % 2 * 0.001)));
            }
        }

        IReadOnlyList<ZonePoint> kept = ZoneRules.Simplify(corners);

        Assert.Equal(32, corners.Count);
        Assert.Equal(24, kept.Count);
        Assert.All(square, corner => Assert.Contains(new ZonePoint(corner.X, corner.Y), kept));
        Assert.Equal(kept, corners.Where(kept.Contains));
        Assert.Equal(3, ZoneRules.Simplify([.. Triangle.Select(point => point!.Value)]).Count);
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
    public void A_kind_and_a_colour_are_needed()
    {
        ZoneCheck check = Check([Draft("Gate", "fence"), Draft("Yard") with { Color = "Blue!" }, Draft("Drive") with { Color = null }, null]);

        Assert.Equal(
            [
                new ZoneProblem("zones[0].kind", "Must be zone, object_mask, motion_mask or privacy_mask."),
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
