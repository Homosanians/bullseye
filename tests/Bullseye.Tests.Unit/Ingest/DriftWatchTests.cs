using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class DriftWatchTests
{
    private static TimeSpan Ms(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    [Fact]
    public void A_drift_hovering_at_one_second_is_told_of_once()
    {
        var watch = new DriftWatch();

        Assert.Equal(DriftChange.None, watch.Update(Ms(-997)));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-1_005)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-960)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-1_400)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-997)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-600)));
    }

    [Fact]
    public void A_drift_that_doubles_is_told_of_again_and_one_that_ends_is_over()
    {
        var watch = new DriftWatch();

        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-1_050)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-2_000)));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-2_100)));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(-5_000)));
        Assert.Equal(DriftChange.Over, watch.Update(Ms(-400)));
        Assert.Equal(DriftChange.None, watch.Update(Ms(-900)));
        Assert.Equal(DriftChange.Moved, watch.Update(Ms(1_100)));
    }
}
