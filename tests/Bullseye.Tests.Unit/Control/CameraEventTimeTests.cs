using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public class CameraEventTimeTests
{
    private static readonly DateTimeOffset Arrival = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_camera_twelve_seconds_fast_gives_a_time_twelve_seconds_earlier_than_its_stamp()
    {
        DateTimeOffset stamp = Arrival + TimeSpan.FromSeconds(12) - TimeSpan.FromMilliseconds(300);

        CameraEventTime time = CameraEventTime.Resolve(stamp, TimeSpan.FromSeconds(12), Arrival);

        Assert.Equal(Arrival - TimeSpan.FromMilliseconds(300), time.At);
        Assert.True(time.FromCamera);
        Assert.Equal("camera", time.Source);
    }

    [Fact]
    public void An_unknown_offset_gives_the_arrival()
    {
        CameraEventTime time = CameraEventTime.Resolve(Arrival + TimeSpan.FromSeconds(12), null, Arrival);

        Assert.Equal((Arrival, false, "arrival"), (time.At, time.FromCamera, time.Source));
    }

    [Fact]
    public void A_missing_stamp_gives_the_arrival()
    {
        Assert.Equal(Arrival, CameraEventTime.Resolve(null, TimeSpan.Zero, Arrival).At);
    }

    [Fact]
    public void A_corrected_time_more_than_a_day_from_the_arrival_is_not_believed()
    {
        CameraEventTime time = CameraEventTime.Resolve(Arrival - TimeSpan.FromDays(2), TimeSpan.Zero, Arrival);

        Assert.Equal((Arrival, false), (time.At, time.FromCamera));
    }
}
