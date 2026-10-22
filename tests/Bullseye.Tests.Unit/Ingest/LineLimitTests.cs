using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Ingest;

public class LineLimitTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    [Fact]
    public void The_first_line_passes_and_the_ones_within_the_interval_are_counted_for_the_next()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var limit = new LineLimit();

        Assert.True(limit.WouldPass(time, Interval));
        Assert.True(limit.Passes(time, Interval, out long first));
        Assert.Equal(0, first);

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(limit.WouldPass(time, Interval));
        Assert.False(limit.Passes(time, Interval, out _));
        time.Advance(TimeSpan.FromSeconds(49));
        Assert.False(limit.Passes(time, Interval, out _));

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limit.Passes(time, Interval, out long second));
        Assert.Equal(2, second);

        time.Advance(Interval);
        Assert.True(limit.Passes(time, Interval, out long third));
        Assert.Equal(0, third);
    }
}
