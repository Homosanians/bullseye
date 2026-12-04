using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Zones;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class ZoneTrackerTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    // The zone is the square x 0.4..0.8, y 0.2..0.5.
    private static Polygon Square() => new([(0.4f, 0.2f), (0.8f, 0.2f), (0.8f, 0.5f), (0.4f, 0.5f)]);

    private static ZoneSpec Alert(string id = "gate") => new(id, "alert", Square(), ["person"], null);

    private static ZoneSpec Exclude(string id = "road") => new(id, "exclude", Square(), [], null);

    // Ground point (0.6, 0.45): inside.
    private static readonly Box Inside = new(0.5f, 0.1f, 0.7f, 0.45f);

    // Ground point (0.6, 0.9): outside.
    private static readonly Box Outside = new(0.5f, 0.5f, 0.7f, 0.9f);

    private static DateTimeOffset At(int step) => Start.AddMilliseconds(step * 200);

    [Fact]
    public void An_object_mask_hides_only_its_labels_and_one_without_labels_hides_every_label()
    {
        // An object mask of "vehicles" for parked cars, so a person walking past them is still a detection.
        var cars = new ZoneTracker([new ZoneSpec("cars", ZoneKinds.ObjectMask, Square(), ["vehicle"], null)]);
        Assert.True(cars.Step(1, At(0), Inside, "vehicle").Excluded);
        Assert.False(cars.Step(2, At(0), Inside, "person").Excluded);

        var hedge = new ZoneTracker([new ZoneSpec("hedge", ZoneKinds.ObjectMask, Square(), [], null)]);
        Assert.True(hedge.Step(1, At(0), Inside, "person").Excluded);

        // A configuration from before the kinds were renamed still names the kinds alert and exclude.
        Assert.True(new ZoneTracker([Exclude()]).Step(1, At(0), Inside, "animal").Excluded);
        var zone = new ZoneTracker([new ZoneSpec("gate", ZoneKinds.Zone, Square(), [], null)]);
        ZoneStep step = default!;
        for (int i = 0; i < ZoneTracker.EnterAfter; i++)
        {
            step = zone.Step(1, At(i), Inside, "person");
        }

        Assert.Equal(["gate"], step.Entered);
        Assert.False(step.Excluded);
    }

    [Fact]
    public void A_label_that_flickers_between_steps_never_flips_what_an_object_mask_hides()
    {
        var people = new ZoneTracker([new ZoneSpec("porch", ZoneKinds.ObjectMask, Square(), ["person"], null)]);

        // A person the detector now and then calls a car: hidden at every step, by the label most of its detections name.
        string[] flicker = ["person", "vehicle", "person", "vehicle", "person", "vehicle", "person"];
        for (int i = 0; i < flicker.Length; i++)
        {
            Assert.True(people.Step(1, At(i), Inside, flicker[i]).Excluded);
        }

        // A car called a person once in a while stays a car: never hidden by a mask of people.
        string[] car = ["vehicle", "vehicle", "person", "vehicle", "person", "vehicle"];
        for (int i = 0; i < car.Length; i++)
        {
            Assert.False(people.Step(2, At(i), Inside, car[i]).Excluded);
        }
    }

    [Fact]
    public void A_box_whose_top_overlaps_the_zone_and_whose_bottom_centre_is_outside_is_not_in_it()
    {
        var tracker = new ZoneTracker([Alert()]);
        var overlapping = new Box(0.5f, 0.3f, 0.7f, 0.8f);
        Assert.NotEqual(0f, Box.IoU(overlapping, new Box(0.4f, 0.2f, 0.8f, 0.5f)));

        for (int i = 0; i < 10; i++)
        {
            Assert.Empty(tracker.Step(1, At(i), overlapping).Entered);
        }

        Assert.Empty(tracker.Visits(1));
    }

    [Fact]
    public void A_box_whose_bottom_centre_is_inside_is_in_it_whatever_the_rest()
    {
        var tracker = new ZoneTracker([Alert()]);
        var tall = new Box(0.0f, 0.0f, 1.0f, 0.45f);
        ZoneStep step = default!;

        for (int i = 0; i < ZoneTracker.EnterAfter; i++)
        {
            step = tracker.Step(1, At(i), tall);
        }

        Assert.Equal(["gate"], step.Entered);
    }

    [Fact]
    public void A_track_enters_after_three_detections_inside_and_leaves_after_three_outside()
    {
        var tracker = new ZoneTracker([Alert()]);

        Assert.Empty(tracker.Step(1, At(0), Inside).Entered);
        Assert.Empty(tracker.Step(1, At(1), Inside).Entered);
        Assert.Equal(["gate"], tracker.Step(1, At(2), Inside).Entered);
        Assert.Empty(tracker.Step(1, At(3), Inside).Entered);

        Assert.Empty(tracker.Step(1, At(4), Outside).Left);
        Assert.Empty(tracker.Step(1, At(5), Outside).Left);
        Assert.Equal(["gate"], tracker.Step(1, At(6), Outside).Left);
    }

    [Fact]
    public void A_track_flickering_at_the_edge_enters_once()
    {
        var tracker = new ZoneTracker([Alert()]);
        int entries = 0;
        int step = 0;

        for (int i = 0; i < 3; i++)
        {
            entries += tracker.Step(1, At(step++), Inside).Entered.Count;
        }

        for (int i = 0; i < 20; i++)
        {
            entries += tracker.Step(1, At(step++), i % 2 == 0 ? Outside : Inside).Entered.Count;
        }

        Assert.Equal(1, entries);
        Assert.Single(tracker.Visits(1));
        Assert.Null(tracker.Visits(1)[0].Out);
    }

    [Fact]
    public void A_ground_point_in_an_exclude_zone_is_excluded_only_while_inside_with_the_same_inertia_and_still_tracked()
    {
        var tracker = new ZoneTracker([Exclude()]);

        Assert.False(tracker.Step(1, At(0), Outside).Excluded);
        Assert.False(tracker.Step(1, At(1), Inside).Excluded);
        Assert.False(tracker.Step(1, At(2), Inside).Excluded);
        Assert.True(tracker.Step(1, At(3), Inside).Excluded);

        Assert.True(tracker.Step(1, At(4), Outside).Excluded);
        Assert.True(tracker.Step(1, At(5), Outside).Excluded);
        Assert.False(tracker.Step(1, At(6), Outside).Excluded);

        // The track itself is still known: it has a visit with its dwell in the exclude zone.
        ZoneVisit visit = Assert.Single(tracker.Visits(1));
        Assert.Equal("road", visit.ZoneId);
        Assert.NotNull(visit.Out);
    }

    [Fact]
    public void A_track_excluded_from_its_start_is_released_after_three_detections_outside()
    {
        var tracker = new ZoneTracker([Exclude()]);

        Assert.True(tracker.Step(7, At(0), Inside).Excluded);
        Assert.True(tracker.Step(7, At(1), Outside).Excluded);
        Assert.True(tracker.Step(7, At(2), Outside).Excluded);
        Assert.False(tracker.Step(7, At(3), Outside).Excluded);
    }

    [Fact]
    public void The_dwell_of_a_visit_is_its_out_minus_its_in()
    {
        var tracker = new ZoneTracker([Alert()]);

        for (int i = 0; i < 10; i++)
        {
            tracker.Step(1, At(i), Inside);
        }

        for (int i = 10; i < 13; i++)
        {
            tracker.Step(1, At(i), Outside);
        }

        ZoneVisit visit = Assert.Single(tracker.Visits(1));
        Assert.Equal(At(0), visit.In);
        Assert.Equal(At(10), visit.Out);
        Assert.Equal(TimeSpan.FromSeconds(2), visit.Out - visit.In);
    }

    [Fact]
    public void A_track_that_ends_inside_a_zone_gets_its_end_time_as_out()
    {
        var tracker = new ZoneTracker([Alert()]);
        for (int i = 0; i < 5; i++)
        {
            tracker.Step(1, At(i), Inside);
        }

        ZoneVisit visit = Assert.Single(tracker.Close(1, At(9)));

        Assert.Equal(At(0), visit.In);
        Assert.Equal(At(9), visit.Out);
        Assert.Empty(tracker.Visits(1));
    }

    [Fact]
    public void Closing_an_unknown_track_gives_nothing()
    {
        Assert.Empty(new ZoneTracker([Alert()]).Close(5, At(0)));
    }

    [Fact]
    public void A_track_keeps_only_its_newest_sixty_four_visits()
    {
        var tracker = new ZoneTracker([Alert()]);
        int step = 0;
        const int cycles = 70;

        for (int c = 0; c < cycles; c++)
        {
            for (int i = 0; i < 3; i++)
            {
                tracker.Step(1, At(step++), Inside);
            }

            for (int i = 0; i < 3; i++)
            {
                tracker.Step(1, At(step++), Outside);
            }
        }

        // One more entry that stays open, to see that the open visit still closes after the eviction.
        for (int i = 0; i < 3; i++)
        {
            tracker.Step(1, At(step++), Inside);
        }

        IReadOnlyList<ZoneVisit> visits = tracker.Visits(1);
        Assert.Equal(ZoneTracker.MaxVisitsPerTrack, visits.Count);
        Assert.Null(visits[^1].Out);
        Assert.Equal(At((cycles * 6) + 0), visits[^1].In);

        for (int i = 0; i < 3; i++)
        {
            tracker.Step(1, At(step++), Outside);
        }

        Assert.NotNull(tracker.Visits(1)[^1].Out);
    }

    [Fact]
    public void A_forgotten_track_starts_afresh_and_a_motion_mask_zone_is_ignored()
    {
        var mask = new ZoneSpec("mask", "motion_mask", Square(), [], null);
        var tracker = new ZoneTracker([Alert(), mask]);

        for (int i = 0; i < 3; i++)
        {
            tracker.Step(1, At(i), Inside);
        }

        Assert.Single(tracker.Visits(1));
        tracker.Forget(1);

        Assert.Empty(tracker.Visits(1));
    }
}
