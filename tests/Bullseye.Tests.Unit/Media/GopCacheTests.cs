using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class GopCacheTests
{
    private static AccessUnit Key(int ms, int bytes = 40) => Unit(ms, isKeyframe: true, bytes);

    private static AccessUnit Delta(int ms, int bytes = 20) => Unit(ms, isKeyframe: false, bytes);

    private static AccessUnit Unit(int ms, bool isKeyframe, int bytes) =>
        new(new MediaTime(ms * 90L), isKeyframe, new byte[bytes]);

    [Fact]
    public void Frames_before_the_first_keyframe_are_dropped()
    {
        var cache = new GopCache(maxBytes: 1_000);

        cache.Append(Delta(0));
        cache.Append(Delta(40));

        Assert.Empty(cache.Snapshot());
        Assert.Equal(0, cache.Bytes);
    }

    [Fact]
    public void The_snapshot_from_the_last_keyframe_starts_with_that_keyframe()
    {
        var cache = new GopCache(maxBytes: 1_000);
        AccessUnit key = Key(1_000);
        AccessUnit delta = Delta(1_040);
        cache.Append(Key(0));
        cache.Append(Delta(40));
        cache.Append(key);
        cache.Append(delta);

        Assert.Equal([key, delta], cache.SnapshotFromLastKeyframe());
    }

    [Fact]
    public void The_full_snapshot_is_the_last_complete_gop_then_the_current_one()
    {
        var cache = new GopCache(maxBytes: 1_000);
        AccessUnit[] units = [Key(0), Delta(40), Key(1_000), Delta(1_040)];
        foreach (AccessUnit unit in units)
        {
            cache.Append(unit);
        }

        Assert.Equal(units, cache.Snapshot());
        Assert.Equal(120, cache.Bytes);
    }

    [Fact]
    public void Only_one_complete_gop_is_kept()
    {
        var cache = new GopCache(maxBytes: 1_000);
        AccessUnit second = Key(1_000);
        AccessUnit third = Key(2_000);
        cache.Append(Key(0));
        cache.Append(second);
        cache.Append(third);

        Assert.Equal([second, third], cache.Snapshot());
    }

    [Fact]
    public void A_snapshot_does_not_change_when_more_frames_arrive()
    {
        var cache = new GopCache(maxBytes: 1_000);
        cache.Append(Key(0));
        IReadOnlyList<AccessUnit> snapshot = cache.SnapshotFromLastKeyframe();

        cache.Append(Delta(40));

        Assert.Single(snapshot);
    }

    [Fact]
    public void Over_the_cap_the_previous_gop_goes_first()
    {
        var cache = new GopCache(maxBytes: 100);
        AccessUnit key = Key(1_000);
        AccessUnit delta = Delta(1_040);
        cache.Append(Key(0));
        cache.Append(Delta(40));
        cache.Append(key);

        cache.Append(delta);

        Assert.Equal([key, delta], cache.Snapshot());
        Assert.Equal(0, cache.OverflowCount);
    }

    [Fact]
    public void A_gop_that_never_ends_is_dropped_at_the_cap()
    {
        var cache = new GopCache(maxBytes: 100);
        cache.Append(Key(0));
        cache.Append(Delta(40));
        cache.Append(Delta(80));
        cache.Append(Delta(120));
        Assert.Equal(100, cache.Bytes);

        cache.Append(Delta(160));

        Assert.Empty(cache.SnapshotFromLastKeyframe());
        Assert.Equal(0, cache.Bytes);
        Assert.Equal(1, cache.OverflowCount);
    }

    [Fact]
    public void After_an_overflow_the_cache_waits_for_the_next_keyframe()
    {
        var cache = new GopCache(maxBytes: 100);
        cache.Append(Key(0, bytes: 101));
        AccessUnit key = Key(1_000);

        cache.Append(Delta(40));
        Assert.Empty(cache.SnapshotFromLastKeyframe());
        cache.Append(key);

        Assert.Equal([key], cache.SnapshotFromLastKeyframe());
        Assert.Equal(1, cache.OverflowCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_cap_must_be_positive(long maxBytes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GopCache(maxBytes));
    }
}
