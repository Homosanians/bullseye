using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class MediaTimeTests
{
    private static readonly DateTimeOffset T = new(2026, 10, 12, 13, 45, 30, 123, TimeSpan.Zero);

    [Fact]
    public void One_second_is_90000_ticks()
    {
        long ticks = MediaTime.FromUtc(T.AddSeconds(1)).Ticks - MediaTime.FromUtc(T).Ticks;

        Assert.Equal(90_000, ticks);
    }

    [Fact]
    public void Round_trips_through_utc_to_the_millisecond()
    {
        Assert.Equal(T, MediaTime.FromUtc(T).ToUtc());
    }

    [Fact]
    public void Only_the_instant_counts_not_the_offset()
    {
        DateTimeOffset sameInstantInMoscow = T.ToOffset(TimeSpan.FromHours(3));

        Assert.Equal(MediaTime.FromUtc(T), MediaTime.FromUtc(sameInstantInMoscow));
    }

    [Fact]
    public void Add_and_since_are_inverse()
    {
        MediaTime start = MediaTime.FromUtc(T);
        TimeSpan frame = TimeSpan.FromMilliseconds(40);

        MediaTime next = start.Add(frame);

        Assert.Equal(3_600, next.Ticks - start.Ticks);
        Assert.Equal(frame, next.Since(start));
    }

    [Fact]
    public void Compares_by_position_on_the_timeline()
    {
        MediaTime earlier = MediaTime.FromUtc(T);
        MediaTime later = earlier.Add(TimeSpan.FromSeconds(1));

        Assert.True(earlier < later);
        Assert.True(later > earlier);
        Assert.True(earlier <= later);
        Assert.True(later >= earlier);
        Assert.True(earlier.CompareTo(later) < 0);
    }
}
