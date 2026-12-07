using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.AiDomain;

/// <summary>
/// Labels the detector mixes up on one object (person and animal) keep one track; the track's label is that of its surest box; a
/// tentative person or animal track takes an unsure box as a hit.
/// </summary>
public sealed class ByteTrackerLabelGroupTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 22, 0, 0, TimeSpan.Zero);

    // A night walk across a camera: the detector's boxes at about 5 fps, label, score and box centre as picture fractions (min_score 0.3).
    // Frames with no box between them are empty frames the detector ran on.
    private static readonly (double At, (string Label, float Score, float X, float Y)[] Boxes)[] NightWalk =
    [
        (3.30, [("person", .23f, .42f, .84f), ("person", .14f, .47f, .84f)]),
        (3.50, [("person", .58f, .43f, .83f)]),
        (3.70, [("person", .41f, .43f, .80f)]),
        (3.90, [("person", .13f, .42f, .78f)]),
        (9.10, [("animal", .25f, .49f, .57f)]),
        (9.30, [("animal", .31f, .49f, .565f)]),
        (9.50, [("animal", .34f, .49f, .56f)]),
        (9.70, [("animal", .19f, .48f, .54f)]),
        (9.90, [("animal", .29f, .48f, .49f)]),
        (10.10, [("animal", .25f, .49f, .48f)]),
        (10.30, [("animal", .42f, .50f, .51f)]),
        (10.50, [("person", .24f, .50f, .45f), ("person", .21f, .50f, .45f), ("animal", .15f, .50f, .45f), ("animal", .13f, .50f, .45f)]),
        (10.70, [("animal", .52f, .51f, .45f)]),
        (10.90, [("animal", .27f, .52f, .45f)]),
        (11.10, [("animal", .26f, .53f, .38f)]),
        (11.30, [("animal", .28f, .53f, .36f)]),
        (11.50, [("person", .78f, .54f, .34f)]),
        (11.90, [("animal", .23f, .58f, .36f), ("person", .12f, .58f, .36f)]),
        (13.49, [("animal", .22f, .60f, .25f)]),
        (13.70, [("animal", .17f, .60f, .245f)]),
        (13.89, [("animal", .12f, .60f, .24f)]),
        (14.10, [("person", .47f, .60f, .23f)]),
        (14.29, [("person", .29f, .61f, .23f), ("animal", .18f, .61f, .23f)]),
        (14.49, [("person", .15f, .61f, .20f)]),
        (14.89, [("person", .27f, .61f, .17f), ("person", .20f, .61f, .23f)]),
        (15.10, [("person", .14f, .62f, .16f)]),
    ];

    private static DateTimeOffset T(double seconds) => Start.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));

    private static Detection Box(string label, float x, float score, float y = 0.5f, float w = 0.08f, float h = 0.15f) =>
        new(new Box(x - (w / 2), y - (h / 2), x + (w / 2), y + (h / 2)), score, label, null);

    private static ByteTracker NewTracker(float minScore)
    {
        long number = 0;
        return new ByteTracker(ByteTracker.Options.FromMinScore(minScore), () => ++number);
    }

    /// <summary>Every step's updates, the night walk with the empty frames between its boxes filled in every 0.2 s.</summary>
    private static List<TrackUpdate> RunNightWalk()
    {
        ByteTracker tracker = NewTracker(0.3f);
        var steps = new SortedDictionary<double, Detection[]>();
        for (double at = 3.3; at < 15.2; at += 0.2)
        {
            steps[Math.Round(at, 2)] = [];
        }

        foreach ((double at, var boxes) in NightWalk)
        {
            steps.Remove(steps.Keys.FirstOrDefault(k => Math.Abs(k - at) < 0.12, -1));
            steps[at] = [.. boxes.Select(b => Box(b.Label, b.X, b.Score, b.Y))];
        }

        var all = new List<TrackUpdate>();
        foreach ((double at, Detection[] boxes) in steps)
        {
            all.AddRange(tracker.Step(T(at), boxes));
        }

        all.AddRange(tracker.EndAll(T(20)));
        return all;
    }

    [Fact]
    public void A_night_walk_read_as_animal_and_person_by_turns_is_confirmed_as_a_person()
    {
        List<TrackUpdate> all = RunNightWalk();

        // Per label it confirmed nothing: no three sure boxes of one label in a row. Now the walk from 9 s on is a person track
        // confirmed at 10.7 s (its start 10.3 s, then an unsure box, then 0.52), a person from the 0.78 at 11.5 s; and after the walker
        // is unseen for 1.6 s, a second person track from 14.1 s.
        var walk = all.Where(u => u.Start >= T(9)).GroupBy(u => u.Number).ToList();
        Assert.Equal(2, walk.Count);
        TrackUpdate first = Assert.Single(walk[0], u => u.Phase == TrackPhase.Confirmed);
        Assert.Equal(T(10.3), first.Start);
        Assert.Equal(T(10.7), first.At);
        Assert.Equal("person", walk[0].Last().Label);
        Assert.Contains(walk[0], u => u.Matched && u.At == T(11.5) && u.Label == "person");
        Assert.All(walk[1], u => Assert.Equal("person", u.Label));
        Assert.True(walk[1].Max(u => u.At) >= T(14.9));
    }

    [Fact]
    public void A_dog_that_is_always_an_animal_stays_one_animal_track()
    {
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        for (int step = 0; step < 15; step++)
        {
            all.AddRange(tracker.Step(T(0.2 * step), [Box("animal", 0.2f + (0.02f * step), step % 4 == 1 ? 0.3f : 0.8f, w: 0.12f, h: 0.08f)]));
        }

        Assert.All(all, u => Assert.Equal(1, u.Number));
        Assert.All(all, u => Assert.Equal("animal", u.Label));
        Assert.Single(all, u => u.Phase == TrackPhase.Confirmed);
    }

    [Fact]
    public void A_person_and_a_dog_side_by_side_stay_two_tracks_when_one_is_missed()
    {
        // The dog walks at the person's knee, the boxes overlapping; the person is missed on one picture.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        for (int step = 0; step < 12; step++)
        {
            float x = 0.2f + (0.02f * step);
            Detection person = Box("person", x, 0.85f, y: 0.5f, w: 0.08f, h: 0.3f);
            Detection dog = Box("animal", x + 0.05f, 0.8f, y: 0.58f, w: 0.1f, h: 0.12f);
            all.AddRange(tracker.Step(T(0.2 * step), step == 6 ? [dog] : [person, dog]));
        }

        Assert.Equal(2, all.Select(u => u.Number).Distinct().Count());
        Assert.All(all.Where(u => u.Number == 1), u => Assert.Equal("person", u.Label));
        Assert.All(all.Where(u => u.Number == 2), u => Assert.Equal("animal", u.Label));
        Assert.DoesNotContain(all, u => u.Number == 1 && u.Matched && u.At == T(1.2));
    }

    [Fact]
    public void A_person_and_a_car_never_share_a_track()
    {
        // A person steps out of a car: the boxes overlap, and the car is missed on one picture.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        for (int step = 0; step < 10; step++)
        {
            Detection car = Box("vehicle", 0.5f, 0.9f, w: 0.3f, h: 0.2f);
            Detection person = Box("person", 0.45f + (0.01f * step), 0.8f, w: 0.08f, h: 0.25f);
            all.AddRange(tracker.Step(T(0.2 * step), step == 5 ? [person] : [car, person]));
        }

        Assert.All(all.GroupBy(u => u.Number), track => Assert.Single(track.Select(u => u.Label).Distinct()));
        Assert.DoesNotContain(all, u => u.Label == "vehicle" && u.Matched && u.At == T(1.0));
    }

    [Fact]
    public void One_sure_box_with_nothing_after_it_confirms_nothing()
    {
        // A misfire: one sure box, then on the next picture nothing near it, or only an unsure box elsewhere.
        ByteTracker tracker = NewTracker(0.3f);
        var all = new List<TrackUpdate>();
        all.AddRange(tracker.Step(T(0), [Box("animal", 0.3f, 0.9f)]));
        all.AddRange(tracker.Step(T(0.2), [Box("person", 0.8f, 0.2f)]));
        all.AddRange(tracker.Step(T(0.4), [Box("person", 0.8f, 0.2f)]));
        all.AddRange(tracker.Step(T(0.6), []));
        all.AddRange(tracker.EndAll(T(5)));

        Assert.Empty(all);
    }

    [Fact]
    public void Unsure_person_boxes_alone_start_no_track()
    {
        ByteTracker tracker = NewTracker(0.3f);
        for (int step = 0; step < 10; step++)
        {
            Assert.Empty(tracker.Step(T(0.2 * step), [Box(step % 2 == 0 ? "person" : "animal", 0.3f + (0.01f * step), 0.29f)]));
        }
    }

    [Fact]
    public void A_vehicle_still_needs_three_sure_boxes_to_be_confirmed()
    {
        // A tentative vehicle track never takes an unsure box: three pictures in a row at or over min_score, as before.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        all.AddRange(tracker.Step(T(0), [Box("vehicle", 0.3f, 0.9f)]));
        all.AddRange(tracker.Step(T(0.2), [Box("vehicle", 0.31f, 0.3f)]));
        all.AddRange(tracker.Step(T(0.4), [Box("vehicle", 0.32f, 0.9f)]));
        all.AddRange(tracker.Step(T(0.6), [Box("vehicle", 0.33f, 0.3f)]));
        all.AddRange(tracker.EndAll(T(5)));

        Assert.Empty(all);
    }

    [Fact]
    public void A_person_is_confirmed_at_the_third_hit_whether_or_not_the_hits_are_sure()
    {
        // ConfirmHits keeps its meaning: three pictures in a row, the first sure enough to start a track.
        ByteTracker tracker = NewTracker(0.5f);
        Assert.Empty(tracker.Step(T(0), [Box("person", 0.3f, 0.7f)]));
        Assert.Empty(tracker.Step(T(0.2), [Box("animal", 0.31f, 0.2f)]));
        TrackUpdate confirmed = Assert.Single(tracker.Step(T(0.4), [Box("person", 0.32f, 0.25f)]));

        Assert.Equal(TrackPhase.Confirmed, confirmed.Phase);
        Assert.Equal(T(0), confirmed.Start);
        Assert.Equal("person", confirmed.Label);
    }

    [Fact]
    public void The_label_is_that_of_the_surest_box_and_does_not_flip_back()
    {
        // Animal and an unsure person (under the new-track score, 0.6 here) by turns: the label is the surest box's, the animal's.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        for (int step = 0; step < 10; step++)
        {
            all.AddRange(tracker.Step(T(0.2 * step), [step % 2 == 0 ? Box("animal", 0.3f + (0.01f * step), 0.8f) : Box("person", 0.3f + (0.01f * step), 0.55f)]));
        }

        Assert.All(all, u => Assert.Equal("animal", u.Label));

        // A surer animal box than any before keeps it an animal.
        all.AddRange(tracker.Step(T(2.0), [Box("animal", 0.4f, 0.9f)]));
        Assert.Equal("animal", all[^1].Label);
    }

    [Fact]
    public void One_person_box_sure_enough_to_start_a_track_makes_it_a_person_for_good()
    {
        // Confirmed as an animal at 0.9, then animal and person by turns, each box a little less sure: the first person box (0.84, over
        // the new-track score 0.6) wins, though the animal's 0.9 is surer, and later animal boxes do not take it back.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        float score = 0.9f;
        for (int step = 0; step < 12; step++, score -= 0.02f)
        {
            all.AddRange(tracker.Step(T(0.2 * step), [Box(step < 3 || step % 2 == 0 ? "animal" : "person", 0.3f + (0.01f * step), score)]));
        }

        all.AddRange(tracker.Step(T(2.0), [Box("animal", 0.4f, 0.95f)]));
        Assert.Equal(["animal", "person"], all.Select(u => u.Label).Distinct());
        Assert.Equal("person", all[^1].Label);
    }

    [Fact]
    public void A_dog_with_one_unsure_person_blip_stays_an_animal()
    {
        // A dog in daylight read once as a person at 0.45, under the new-track score of 0.6.
        ByteTracker tracker = NewTracker(0.5f);
        var all = new List<TrackUpdate>();
        for (int step = 0; step < 12; step++)
        {
            all.AddRange(tracker.Step(T(0.2 * step), [Box(step == 6 ? "person" : "animal", 0.2f + (0.02f * step), step == 6 ? 0.45f : 0.8f, w: 0.12f, h: 0.08f)]));
        }

        Assert.All(all, u => Assert.Equal("animal", u.Label));
        Assert.Single(all.Select(u => u.Number).Distinct());
    }
}
