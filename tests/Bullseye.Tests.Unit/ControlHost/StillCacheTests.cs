using Bullseye.Control.Host.Stills;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class StillCacheTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Dispose();

    private StillCache Cache(long cap = StillCache.MaxBytes) => new(_directory.Path, _time, NullLogger.Instance, cap);

    private string FolderOf(string camera = "gate", string stream = "sub") => Path.Combine(_directory.Path, "stills", camera, stream);

    private static byte[] Jpeg(int length) => [0xFF, 0xD8, .. new byte[length - 2]];

    [Fact]
    public void The_cap_is_two_hundred_and_fifty_six_mebibytes_and_the_sweep_runs_every_ten_minutes()
    {
        Assert.Equal(256L * 1024 * 1024, StillCache.MaxBytes);
        Assert.Equal(TimeSpan.FromMinutes(10), StillCache.SweepEvery);
    }

    [Fact]
    public void A_picture_is_kept_as_a_file_named_for_its_keyframe_and_read_back()
    {
        StillCache cache = Cache();

        Assert.True(cache.Put("gate", "sub", 1_791_878_402_000, Jpeg(100)));

        Assert.True(File.Exists(Path.Combine(FolderOf(), "1791878402000.jpg")));
        Assert.Equal(Jpeg(100), cache.TryGet("gate", "sub", 1_791_878_402_000));
        Assert.Null(cache.TryGet("gate", "sub", 1_791_878_403_000));
        Assert.Null(cache.TryGet("gate", "main", 1_791_878_402_000));
        Assert.Equal(100, cache.Bytes);
    }

    [Fact]
    public void Each_width_of_a_keyframe_is_a_picture_of_its_own_kept_across_a_restart_and_deleted_together()
    {
        StillCache cache = Cache();

        Assert.True(cache.Put("gate", "sub", 7_000, Jpeg(100)));
        Assert.True(cache.Put("gate", "sub", 7_000, Jpeg(300), StillWidths.Large));
        Assert.False(cache.Put("gate", "sub", 7_000, Jpeg(300), 1920));

        Assert.Equal(["7000-640.jpg", "7000.jpg"], Directory.GetFiles(FolderOf()).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(Jpeg(100), cache.TryGet("gate", "sub", 7_000));
        Assert.Equal(Jpeg(300), cache.TryGet("gate", "sub", 7_000, StillWidths.Large));

        // A restart reads both names back, within the cap.
        StillCache again = Cache();
        Assert.Equal((2, 400L), (again.Count, again.Bytes));
        Assert.Equal(Jpeg(300), again.TryGet("gate", "sub", 7_000, StillWidths.Large));

        // A moment with no footage takes every width of its keyframe with it.
        again.DeleteAtOrBefore("gate", "sub", 7_500);
        Assert.Equal(0, again.Count);
        Assert.Empty(Directory.GetFiles(FolderOf()));
    }

    [Fact]
    public void A_picture_is_written_under_a_temporary_name_and_no_half_file_is_left()
    {
        StillCache cache = Cache();

        cache.Put("gate", "sub", 5, Jpeg(100));

        Assert.Equal(["5.jpg"], Directory.GetFiles(FolderOf()).Select(Path.GetFileName));
    }

    [Fact]
    public void The_cache_evicts_the_least_recently_used_past_its_cap()
    {
        StillCache cache = Cache(cap: 1_000);
        for (long ms = 1; ms <= 10; ms++)
        {
            cache.Put("gate", "sub", ms, Jpeg(100));
        }

        // The oldest-touched is 1: touching it makes 2 the oldest.
        Assert.NotNull(cache.TryGet("gate", "sub", 1));
        cache.Put("gate", "sub", 11, Jpeg(100));
        cache.Put("gate", "sub", 12, Jpeg(100));

        Assert.NotNull(cache.TryGet("gate", "sub", 1));
        Assert.Null(cache.TryGet("gate", "sub", 2));
        Assert.Null(cache.TryGet("gate", "sub", 3));
        Assert.NotNull(cache.TryGet("gate", "sub", 12));
        Assert.Equal(1_000, cache.Bytes);
        Assert.Equal(1_000, Directory.GetFiles(FolderOf()).Sum(file => new FileInfo(file).Length));
        Assert.Equal(10, Directory.GetFiles(FolderOf()).Length);
    }

    [Fact]
    public void A_picture_larger_than_the_whole_cache_is_not_kept()
    {
        StillCache cache = Cache(cap: 500);

        Assert.False(cache.Put("gate", "sub", 1, Jpeg(501)));
        Assert.Equal(0, cache.Bytes);
    }

    [Fact]
    public void The_cache_index_is_rebuilt_from_the_folder_at_start()
    {
        StillCache first = Cache();
        first.Put("gate", "sub", 10, Jpeg(100));
        first.Put("gate", "main", 20, Jpeg(200));
        first.Put("yard", "sub", 30, Jpeg(300));
        File.WriteAllBytes(Path.Combine(FolderOf(), "40.jpg.0123.tmp"), [1, 2, 3]);

        StillCache second = Cache();

        Assert.Equal((3, 600), (second.Count, second.Bytes));
        Assert.Equal(Jpeg(200), second.TryGet("gate", "main", 20));
        Assert.False(File.Exists(Path.Combine(FolderOf(), "40.jpg.0123.tmp")));
    }

    [Fact]
    public void A_rebuilt_cache_over_its_cap_drops_the_least_recently_used_files()
    {
        StillCache first = Cache();
        for (long ms = 1; ms <= 5; ms++)
        {
            first.Put("gate", "sub", ms, Jpeg(100));
            File.SetLastWriteTimeUtc(Path.Combine(FolderOf(), $"{ms}.jpg"), new DateTime(2026, 10, 25, 8, (int)ms, 0, DateTimeKind.Utc));
        }

        StillCache smaller = Cache(cap: 300);

        Assert.Equal(300, smaller.Bytes);
        Assert.Null(smaller.TryGet("gate", "sub", 1));
        Assert.Null(smaller.TryGet("gate", "sub", 2));
        Assert.NotNull(smaller.TryGet("gate", "sub", 5));
    }

    [Fact]
    public void A_hit_touches_the_files_time()
    {
        StillCache cache = Cache();
        cache.Put("gate", "sub", 7, Jpeg(100));
        string path = Path.Combine(FolderOf(), "7.jpg");
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        cache.TryGet("gate", "sub", 7);

        Assert.Equal(_time.GetUtcNow().UtcDateTime, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void The_picture_at_or_before_a_moment_is_deleted_and_no_other()
    {
        StillCache cache = Cache();
        foreach (long ms in (long[])[10, 20, 30])
        {
            cache.Put("gate", "sub", ms, Jpeg(100));
        }

        cache.Put("gate", "main", 25, Jpeg(100));

        cache.DeleteAtOrBefore("gate", "sub", 25);

        Assert.Null(cache.TryGet("gate", "sub", 20));
        Assert.NotNull(cache.TryGet("gate", "sub", 10));
        Assert.NotNull(cache.TryGet("gate", "sub", 30));
        Assert.NotNull(cache.TryGet("gate", "main", 25));
    }

    [Fact]
    public void A_file_deleted_behind_the_cache_is_forgotten_when_asked_for()
    {
        StillCache cache = Cache();
        cache.Put("gate", "sub", 7, Jpeg(100));
        File.Delete(Path.Combine(FolderOf(), "7.jpg"));

        Assert.Null(cache.TryGet("gate", "sub", 7));
        Assert.Equal((0, 0), (cache.Count, cache.Bytes));
    }

    [Theory]
    [InlineData("..", "sub")]
    [InlineData("gate", "third")]
    [InlineData("ga/te", "sub")]
    public void A_camera_or_stream_that_could_name_another_folder_is_refused(string camera, string stream)
    {
        StillCache cache = Cache();

        Assert.False(cache.Put(camera, stream, 1, Jpeg(100)));
        Assert.Null(cache.TryGet(camera, stream, 1));
        Assert.False(Directory.Exists(Path.Combine(_directory.Path, "stills")));
    }
}
