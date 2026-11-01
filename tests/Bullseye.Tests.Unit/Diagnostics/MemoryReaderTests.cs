using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Memory and swap from cgroup and meminfo text.</summary>
public class MemoryReaderTests
{
    private const string Meminfo = "MemTotal:        8000000 kB\nMemFree:          100000 kB\nMemAvailable:    5000000 kB\nCached:          1000000 kB\nSwapTotal:       2000000 kB\nSwapFree:        1500000 kB\n";

    [Fact]
    public void Used_memory_is_the_cgroup_figure_less_its_file_cache()
    {
        MemoryReading m = MemoryReader.Parse("3000000000\n", "4294967296\n", "anon 1\nfile 600000000\n", "180000000\n", "2147483648\n", null);

        Assert.Equal(2_400_000_000, m.UsedBytes);
        Assert.Equal(600_000_000, m.CacheBytes);
        Assert.Equal(4_294_967_296, m.TotalBytes);
        Assert.Equal(180_000_000, m.SwapUsedBytes);
        Assert.Equal(2_147_483_648, m.SwapTotalBytes);
    }

    [Fact]
    public void Without_a_cgroup_memory_comes_from_meminfo()
    {
        MemoryReading m = MemoryReader.Parse(null, null, null, null, null, Meminfo);

        Assert.Equal(3_072_000_000, m.UsedBytes);
        Assert.Equal(1_024_000_000, m.CacheBytes);
        Assert.Equal(8_192_000_000, m.TotalBytes);
        Assert.Equal(512_000_000, m.SwapUsedBytes);
        Assert.Equal(2_048_000_000, m.SwapTotalBytes);
    }

    [Fact]
    public void A_max_limit_means_the_machine_total()
    {
        MemoryReading m = MemoryReader.Parse("3000000000\n", "max\n", "file 0\n", null, null, Meminfo);

        Assert.Equal(8_192_000_000, m.TotalBytes);
    }

    [Fact]
    public void A_limit_above_the_machine_total_gives_the_machine_total()
    {
        MemoryReading m = MemoryReader.Parse(null, "99999999999\n", null, null, null, Meminfo);

        Assert.Equal(8_192_000_000, m.TotalBytes);
    }

    [Fact]
    public void A_limit_with_no_meminfo_is_the_total()
    {
        Assert.Equal(4_294_967_296, MemoryReader.Parse(null, "4294967296\n", null, null, null, null).TotalBytes);
    }

    [Fact]
    public void Missing_files_give_no_reading()
    {
        Assert.Equal(new MemoryReading(null, null, null, null, null), MemoryReader.Parse(null, null, null, null, null, null));
    }

    [Fact]
    public void Malformed_files_give_no_reading()
    {
        Assert.Equal(new MemoryReading(null, null, null, null, null), MemoryReader.Parse("x", "", "file", "-", "?", "MemTotal: lots\nSwapFree\n"));
    }

    [Fact]
    public void A_swap_limit_above_the_machine_swap_gives_the_machine_swap()
    {
        MemoryReading m = MemoryReader.Parse(null, null, null, "0\n", "99999999999\n", Meminfo);

        Assert.Equal(2_048_000_000, m.SwapTotalBytes);
    }
}
