using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// Plates precision, Task 4: the pure rules of the static places a module learns per camera (the camera's clock, a sign): when a place is
/// learned, which reads teach it, which block it, and when it is forgotten.
/// </summary>
public sealed class StaticPlacesTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);

    private static StaticPlace Place(string id, double x, double y, double w, double h, DateTimeOffset? learned = null, DateTimeOffset? blocked = null, DateTimeOffset? last = null, int tracks = 1) =>
        new(id, "plates", "gate", x, y, w, h, T, last ?? T, learned) { Blocked = blocked, Tracks = tracks };

    [Fact]
    public void A_place_is_learned_after_five_tracks_over_two_hours()
    {
        Assert.True(StaticPlaces.IsLearned(5, T, T + TimeSpan.FromMinutes(125)));
        Assert.True(StaticPlaces.Learns(5, T, T + TimeSpan.FromMinutes(125), blocked: false));
    }

    [Fact]
    public void Four_tracks_are_not_enough()
    {
        Assert.False(StaticPlaces.IsLearned(4, T, T + TimeSpan.FromHours(5)));
    }

    [Fact]
    public void Five_tracks_within_an_hour_are_not_enough()
    {
        Assert.False(StaticPlaces.IsLearned(5, T, T + TimeSpan.FromHours(1)));
        Assert.False(StaticPlaces.IsLearned(9, T, T + StaticPlaces.MinSpan - TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public void Fitted_reads_at_one_place_are_never_learned()
    {
        // The owner's car parked in one spot: six tracks over three hours, each with a read that fits a format (A123BC77) at one box.
        float[] window = [0.40f, 0.70f, 0.08f, 0.04f];
        for (int track = 0; track < 6; track++)
        {
            Assert.Equal(StaticLesson.Block, StaticPlaces.Of(fitted: true, "main", window));
        }

        // A place a fitted read was seen on is never learned, however many unfitted tracks it gathers after.
        Assert.False(StaticPlaces.Learns(6, T, T + TimeSpan.FromHours(3), blocked: true));
    }

    [Fact]
    public void Only_an_unfitted_read_of_the_main_stream_teaches_a_place()
    {
        float[] window = [0.75f, 0.0f, 0.2f, 0.05f];

        Assert.Equal(StaticLesson.Sight, StaticPlaces.Of(fitted: false, "main", window));
        Assert.Equal(StaticLesson.Sight, StaticPlaces.Of(fitted: false, string.Empty, window));

        // A sub-stream read's fractions are of another picture (its aspect may differ): it neither teaches nor blocks.
        Assert.Equal(StaticLesson.None, StaticPlaces.Of(fitted: false, "sub", window));
        Assert.Equal(StaticLesson.None, StaticPlaces.Of(fitted: true, "sub", window));

        // No window (an older AI host), or one that is no box.
        Assert.Equal(StaticLesson.None, StaticPlaces.Of(fitted: false, "main", []));
        Assert.Equal(StaticLesson.None, StaticPlaces.Of(fitted: false, "main", [0.1f, 0.1f, 0f, 0.05f]));
        Assert.Equal(StaticLesson.None, StaticPlaces.Of(fitted: true, "main", [0.1f, 0.1f, float.NaN, 0.05f]));
    }

    [Fact]
    public void Boxes_under_the_same_IoU_are_different_places()
    {
        StaticPlace clock = Place("p1", 0.75, 0.0, 0.2, 0.05);
        StaticPlace sign = Place("p2", 0.1, 0.8, 0.1, 0.05);

        // Nearly the same box: IoU above 0.8.
        Assert.Equal("p1", StaticPlaces.Match([sign, clock], (0.751, 0.001, 0.2, 0.05))?.Id);

        // Shifted by a fifth of its width: IoU about 0.67, another place.
        Assert.True(StaticPlaces.IoU((0.75, 0.0, 0.2, 0.05), (0.79, 0.0, 0.2, 0.05)) < StaticPlaces.SameIoU);
        Assert.Null(StaticPlaces.Match([sign, clock], (0.79, 0.0, 0.2, 0.05)));
    }

    [Fact]
    public void The_best_overlap_wins_among_close_places()
    {
        StaticPlace near = Place("near", 0.500, 0.5, 0.1, 0.05);
        StaticPlace nearer = Place("nearer", 0.505, 0.5, 0.1, 0.05);

        Assert.Equal("nearer", StaticPlaces.Match([near, nearer], (0.506, 0.5, 0.1, 0.05))?.Id);
    }

    [Fact]
    public void A_car_parked_in_one_spot_is_never_varied_enough_to_learn()
    {
        // One long stay split into five tracks: the vehicle's box barely moves.
        (double, double, double, double)[] parked = [(0.40, 0.50, 0.60, 0.80), (0.401, 0.50, 0.60, 0.80), (0.40, 0.502, 0.60, 0.80), (0.40, 0.50, 0.603, 0.80), (0.40, 0.50, 0.60, 0.80)];

        Assert.False(StaticPlaces.Varied(parked));
    }

    [Fact]
    public void Three_vehicle_positions_apart_from_each_other_are_varied()
    {
        (double, double, double, double)[] two = [(0.05, 0.5, 0.25, 0.7), (0.40, 0.5, 0.60, 0.7), (0.05, 0.5, 0.25, 0.7), (0.06, 0.5, 0.26, 0.7)];
        (double, double, double, double)[] three = [.. two, (0.70, 0.5, 0.90, 0.7)];

        Assert.Equal(3, StaticPlaces.MinPositions);
        Assert.False(StaticPlaces.Varied(two));
        Assert.True(StaticPlaces.Varied(three));

        // Half overlapping is one position.
        Assert.False(StaticPlaces.Varied([(0.0, 0.5, 0.2, 0.7), (0.05, 0.5, 0.25, 0.7), (0.1, 0.5, 0.3, 0.7)]));
    }

    [Fact]
    public void A_vehicle_s_box_at_the_read_moment_is_its_nearest_record()
    {
        DateTimeOffset start = T;
        byte[] path = Bullseye.Ai.Domain.Paths.PathCodec.WriteBoxes([(0, new Bullseye.Ai.Domain.Detection.Box(0.1f, 0.1f, 0.2f, 0.2f)), (4000, new Bullseye.Ai.Domain.Detection.Box(0.5f, 0.5f, 0.7f, 0.7f))]);

        (double X1, double Y1, double X2, double Y2) early = StaticPlaces.ObjectBoxAt(path, start, T.AddSeconds(1))!.Value;
        (double X1, double Y1, double X2, double Y2) late = StaticPlaces.ObjectBoxAt(path, start, T.AddHours(1))!.Value;

        Assert.Equal(0.1, early.X1, 5);
        Assert.Equal(0.5, late.X1, 5);
        Assert.Null(StaticPlaces.ObjectBoxAt(null, start, T));
        Assert.Null(StaticPlaces.ObjectBoxAt([], start, T));
    }

    [Fact]
    public void A_candidate_goes_after_two_days_and_a_learned_or_blocked_place_after_thirty()
    {
        DateTimeOffset now = T + TimeSpan.FromDays(40);

        Assert.True(StaticPlaces.IsStale(Place("c", 0, 0, 0.1, 0.1, last: now - TimeSpan.FromDays(3)), now));
        Assert.False(StaticPlaces.IsStale(Place("c", 0, 0, 0.1, 0.1, last: now - TimeSpan.FromDays(1)), now));
        Assert.False(StaticPlaces.IsStale(Place("l", 0, 0, 0.1, 0.1, learned: T, last: now - TimeSpan.FromDays(10)), now));
        Assert.True(StaticPlaces.IsStale(Place("l", 0, 0, 0.1, 0.1, learned: T, last: now - TimeSpan.FromDays(31)), now));
        Assert.False(StaticPlaces.IsStale(Place("b", 0, 0, 0.1, 0.1, blocked: T, last: now - TimeSpan.FromDays(10)), now));
        Assert.True(StaticPlaces.IsStale(Place("b", 0, 0, 0.1, 0.1, blocked: T, last: now - TimeSpan.FromDays(31)), now));

        // A passing car's fitted read that blocked nothing and was never sighted unfitted is kept as a candidate is: two days.
        Assert.False(StaticPlaces.IsStale(Place("p", 0, 0, 0.1, 0.1, blocked: T, last: now - TimeSpan.FromDays(1), tracks: 0), now));
        Assert.True(StaticPlaces.IsStale(Place("p", 0, 0, 0.1, 0.1, blocked: T, last: now - TimeSpan.FromDays(3), tracks: 0), now));
    }
}
