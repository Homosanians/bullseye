using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public sealed class LaneMergeTests
{
    [Fact]
    public void Lanes_merge_newest_first_and_more_is_set_when_any_lane_had_one_over()
    {
        IReadOnlyList<string>[] lanes = [["09", "05", "01"], ["08", "07"], []];
        (IReadOnlyList<string> page, bool more) = LaneMerge.Take(lanes, 3, id => id);
        Assert.Equal(["09", "08", "07"], page);
        Assert.True(more);
    }

    [Fact]
    public void An_exact_fit_has_no_more()
    {
        IReadOnlyList<string>[] lanes = [["09", "05"], ["08"], []];
        (IReadOnlyList<string> page, bool more) = LaneMerge.Take(lanes, 3, id => id);
        Assert.Equal(["09", "08", "05"], page);
        Assert.False(more);
    }

    [Fact]
    public void Equal_ids_in_two_lanes_appear_once()
    {
        IReadOnlyList<string>[] lanes = [["09", "05"], ["09", "04"]];
        (IReadOnlyList<string> page, bool more) = LaneMerge.Take(lanes, 5, id => id);
        Assert.Equal(["09", "05", "04"], page);
        Assert.False(more);
    }

    [Fact]
    public void A_limit_of_zero_takes_nothing_and_says_whether_anything_is_left()
    {
        Assert.Equal((0, true), (LaneMerge.Take<string>([["01"]], 0, id => id).Page.Count, LaneMerge.Take<string>([["01"]], 0, id => id).More));
        Assert.False(LaneMerge.Take<string>([[]], 0, id => id).More);
    }

    [Fact]
    public void Ids_compare_ordinally()
    {
        IReadOnlyList<string>[] lanes = [["b", "A"], ["a"]];
        (IReadOnlyList<string> page, _) = LaneMerge.Take(lanes, 5, id => id);
        Assert.Equal(["b", "a", "A"], page);
    }
}
