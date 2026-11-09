using Bullseye.Media.Host;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The kept ranges that recently left the event footage set (<see cref="DroppedRanges"/>): one entry per distinct range however many sets
/// drop it, gone when it comes back or when its window passes, and bounded.
/// </summary>
public class DroppedRangesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private static RecordedEvent Range(string camera, int minute) =>
        new(camera, T0.AddHours(-2).AddMinutes(minute), T0.AddHours(-2).AddMinutes(minute).AddSeconds(30), true, TimeSpan.Zero, TimeSpan.Zero);

    private static void Replace(DroppedRanges dropped, IReadOnlyList<RecordedEvent> old, IReadOnlyList<RecordedEvent> next, DateTimeOffset now) =>
        dropped.Replaced(old, next, camera => camera == "gate", now, now + Window);

    [Fact]
    public void A_hundred_rebuilds_of_a_shrinking_set_keep_one_entry_per_range_that_left()
    {
        var dropped = new DroppedRanges();
        List<RecordedEvent> set = [.. Enumerable.Range(0, 100).Select(minute => Range("gate", minute))];
        for (int i = 0; i < 100; i++)
        {
            List<RecordedEvent> next = set[1..];
            Replace(dropped, set, next, T0.AddSeconds(i));
            set = next;
        }

        Assert.Equal(100, dropped.Count);
        Assert.Equal(100, dropped.Live(T0.AddMinutes(1)).Count);
    }

    [Fact]
    public void A_range_dropped_by_set_after_set_is_one_entry_that_keeps_its_first_window()
    {
        var dropped = new DroppedRanges();
        RecordedEvent range = Range("gate", 0);
        Replace(dropped, [range], [], T0);
        for (int i = 1; i <= 100; i++)
        {
            // An empty set sent again and again, or another range coming and going beside it.
            Replace(dropped, [range, Range("gate", 1)], [], T0.AddSeconds(i));
        }

        Assert.Equal(2, dropped.Count);
        Assert.Contains(range, dropped.Live(T0.AddMinutes(9)));
        Assert.DoesNotContain(range, dropped.Live(T0 + Window));
    }

    [Fact]
    public void A_range_that_comes_back_leaves_and_one_that_leaves_again_starts_a_new_window()
    {
        var dropped = new DroppedRanges();
        RecordedEvent range = Range("gate", 0);
        Replace(dropped, [range], [], T0);
        Replace(dropped, [], [range], T0.AddMinutes(1));
        Assert.Equal(0, dropped.Count);

        Replace(dropped, [range], [], T0.AddMinutes(5));

        Assert.Contains(range, dropped.Live(T0.AddMinutes(14)));
        Assert.Empty(dropped.Live(T0.AddMinutes(15)));
        Assert.Equal(0, dropped.Count);
    }

    [Fact]
    public void Only_the_cameras_in_events_only_are_held()
    {
        var dropped = new DroppedRanges();

        Replace(dropped, [Range("gate", 0), Range("yard", 0)], [], T0);

        Assert.Equal(["gate"], dropped.Live(T0).Select(range => range.CameraId));
    }

    [Fact]
    public void Past_the_bound_each_cameras_ranges_become_one_over_all_of_them()
    {
        var dropped = new DroppedRanges(max: 3);
        List<RecordedEvent> set = [.. Enumerable.Range(0, 5).Select(minute => Range("gate", minute))];

        Replace(dropped, set, [], T0);

        RecordedEvent merged = Assert.Single(dropped.Live(T0));
        Assert.Equal((set[0].StartUtc, set[^1].EndUtc), (merged.StartUtc, merged.EndUtc));
    }

    [Fact]
    public void What_is_held_starts_again_from_a_snapshot()
    {
        var dropped = new DroppedRanges();
        RecordedEvent open = new("gate", T0.AddHours(-1), null, true, TimeSpan.Zero, TimeSpan.Zero);
        Replace(dropped, [Range("gate", 0), open], [], T0);

        var restarted = new DroppedRanges(dropped.Snapshot());

        Assert.Equal(dropped.Live(T0).ToHashSet(), restarted.Live(T0).ToHashSet());
        Assert.Empty(restarted.Live(T0 + Window));
    }
}
