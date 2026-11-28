using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Tests.Unit.AiDomain;

/// <summary>
/// Plates stage 1: a track's reach at a moment, the union of its boxes over the frame's time slack and of the records bracketing that
/// window (a path keeps at most one record per 200 ms, and a halved long track fewer, so the window may hold one record or none).
/// </summary>
public sealed class CutOutReachTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reach_is_the_union_of_the_records_within_the_slack_and_those_bracketing_it()
    {
        // Moment 120 ms, slack 150 ms: 0 and 100 lie within, 400 is the first at or after 270, 700 lies beyond it.
        (int, Box)[] path =
        [
            (0, new Box(0.1f, 0.4f, 0.2f, 0.6f)),
            (100, new Box(0.15f, 0.35f, 0.3f, 0.55f)),
            (400, new Box(0.25f, 0.4f, 0.4f, 0.65f)),
            (700, new Box(0.6f, 0.1f, 0.9f, 0.9f)),
        ];

        Box? reach = CutOut.Reach(path, Start, Start.AddMilliseconds(120), TimeSpan.FromMilliseconds(150));

        Assert.Equal(new Box(0.1f, 0.35f, 0.4f, 0.65f), reach);
    }

    [Fact]
    public void Reach_of_a_moment_between_far_records_spans_both()
    {
        // No record within the slack: the last before the window and the first after it, the nearest among them.
        (int, Box)[] path = [(-1000, new Box(0f, 0f, 0.05f, 0.05f)), (0, new Box(0.1f, 0.4f, 0.2f, 0.6f)), (1000, new Box(0.6f, 0.4f, 0.7f, 0.6f)), (2000, new Box(0.9f, 0.9f, 1f, 1f))];

        Box? reach = CutOut.Reach(path, Start, Start.AddMilliseconds(600), TimeSpan.FromMilliseconds(150));

        Assert.Equal(new Box(0.1f, 0.4f, 0.7f, 0.6f), reach);
    }

    [Fact]
    public void Reach_of_a_still_track_is_its_box()
    {
        Box parked = new(0.1f, 0.4f, 0.3f, 0.6f);
        (int, Box)[] path = [(0, parked), (1000, parked), (2000, parked)];

        Assert.Equal(parked, CutOut.Reach(path, Start, Start.AddMilliseconds(1045), TimeSpan.FromMilliseconds(150)));
    }

    [Fact]
    public void Reach_of_an_empty_path_is_null()
    {
        Assert.Null(CutOut.Reach([], Start, Start, TimeSpan.FromMilliseconds(150)));
    }
}
