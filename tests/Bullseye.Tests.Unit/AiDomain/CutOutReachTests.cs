using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Tests.Unit.AiDomain;

/// <summary>Plates stage 1: a track's reach at a moment, the union of its boxes over the frame's time slack.</summary>
public sealed class CutOutReachTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Reach_is_the_union_of_the_records_within_the_slack()
    {
        (int, Box)[] path = [(0, new Box(0.1f, 0.4f, 0.2f, 0.6f)), (100, new Box(0.15f, 0.35f, 0.3f, 0.55f)), (400, new Box(0.6f, 0.4f, 0.7f, 0.6f))];

        Box? reach = CutOut.Reach(path, Start, Start.AddMilliseconds(120), TimeSpan.FromMilliseconds(150));

        Assert.Equal(new Box(0.1f, 0.35f, 0.3f, 0.6f), reach);
    }

    [Fact]
    public void Reach_of_a_moment_between_far_records_holds_the_nearest()
    {
        (int, Box)[] path = [(0, new Box(0.1f, 0.4f, 0.2f, 0.6f)), (1000, new Box(0.6f, 0.4f, 0.7f, 0.6f))];

        Box? reach = CutOut.Reach(path, Start, Start.AddMilliseconds(600), TimeSpan.FromMilliseconds(150));

        Assert.Equal(CutOut.At(path, Start, Start.AddMilliseconds(600)), reach);
        Assert.Equal(path[1].Item2, reach);
    }

    [Fact]
    public void Reach_of_an_empty_path_is_null()
    {
        Assert.Null(CutOut.Reach([], Start, Start, TimeSpan.FromMilliseconds(150)));
    }
}
