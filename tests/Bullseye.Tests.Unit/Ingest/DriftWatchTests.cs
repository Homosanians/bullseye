using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class DriftWatchTests
{
    private static TimeSpan Ms(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    [Fact]
    public void A_drift_hovering_at_one_second_is_told_of_once()
    {
        var watch = new DriftWatch();

        Assert.Equal(DriftChange.None, watch.Update(Ms(-997), true));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-1_005), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-960), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-1_400), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-997), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-600), true));
    }

    [Fact]
    public void A_drift_that_doubles_is_told_of_again_and_one_that_ends_is_over()
    {
        var watch = new DriftWatch();

        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-1_050), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-2_000), true));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-2_100), true));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-5_000), true));
        Assert.Equal(DriftChange.Over, watch.Update(Ms(-400), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-900), true));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(1_100), true));
    }

    [Fact]
    public void A_doubling_that_was_held_back_is_not_counted_as_told()
    {
        var watch = new DriftWatch();

        Assert.Equal(DriftChange.Moved, watch.Update(Ms(1_100), true));
        Assert.Equal(DriftChange.None, watch.Update(Ms(2_200), false));
        Assert.Equal(DriftChange.None, watch.Update(Ms(4_400), false));

        // After the interval the drift of 4.5 s is told of, though it is not double the last one told of, 4.4 s.
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(4_500), true));
    }
}
