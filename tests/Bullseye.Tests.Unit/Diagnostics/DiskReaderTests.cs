using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>The recordings disk from mountinfo and diskstats text.</summary>
public class DiskReaderTests
{
    private const string Mountinfo =
        "22 1 8:2 / / rw,relatime - ext4 /dev/sda2 rw\n"
        + "30 22 8:17 / /recordings rw,relatime - ext4 /dev/sdb1 rw\n"
        + "31 22 0:40 / /sys rw - sysfs sysfs rw\n";

    private const string Diskstats =
        "   8       2 sda2 100 0 2000 50 200 0 4000 80 0 130 130\n"
        + "   8      17 sdb1 10 0 20 5 30 0 40 8 0 12 12\n";

    [Fact]
    public void The_recordings_path_maps_to_the_device_of_its_longest_mount()
    {
        Assert.Equal("8:17", DiskReader.DeviceFor("/recordings/cam", Mountinfo));
        Assert.Equal("8:17", DiskReader.DeviceFor("/recordings", Mountinfo));
        Assert.Equal("8:2", DiskReader.DeviceFor("/recordings-old/cam", Mountinfo));
    }

    [Fact]
    public void A_path_on_an_overlay_has_no_device()
    {
        const string overlay = "10 1 0:50 / / rw - overlay overlay rw,lowerdir=/a\n";

        Assert.Null(DiskReader.DeviceFor("/recordings", overlay));
    }

    [Fact]
    public void A_missing_or_malformed_mountinfo_has_no_device()
    {
        Assert.Null(DiskReader.DeviceFor("/recordings", null));
        Assert.Null(DiskReader.DeviceFor("/recordings", ""));
        Assert.Null(DiskReader.DeviceFor("/recordings", "garbage\n1 2\n"));
    }

    [Fact]
    public void The_counters_of_a_device_come_from_its_diskstats_line()
    {
        Assert.Equal(new DiskCounters(10, 20, 30, 40, 12), DiskReader.Parse(Diskstats, "8:17"));
    }

    [Fact]
    public void A_device_missing_from_diskstats_or_a_bad_line_gives_no_counters()
    {
        Assert.Null(DiskReader.Parse(Diskstats, "9:0"));
        Assert.Null(DiskReader.Parse(null, "8:17"));
        Assert.Null(DiskReader.Parse("   8      17 sdb1 1 2 x\n", "8:17"));
    }

    [Fact]
    public void Rates_come_from_two_readings()
    {
        var before = new DiskCounters(1000, 5000, 2000, 10000, 1000);
        var after = new DiskCounters(1100, 5000 + 40960, 2180, 10000 + 20480, 1360);

        DiskRates rates = DiskReader.Rate(before, after, TimeSpan.FromSeconds(2))!.Value;

        Assert.Equal(10_485_760, rates.ReadBytesPerSecond);
        Assert.Equal(5_242_880, rates.WriteBytesPerSecond);
        Assert.Equal(140, rates.OpsPerSecond);
        Assert.Equal(18.0, rates.BusyPercent!.Value, 6);
    }

    [Fact]
    public void Busy_time_is_capped_at_a_hundred_percent()
    {
        var before = new DiskCounters(0, 0, 0, 0, 0);

        Assert.Equal(100.0, DiskReader.Rate(before, new DiskCounters(0, 0, 0, 0, 5000), TimeSpan.FromSeconds(2))!.Value.BusyPercent);
    }

    [Fact]
    public void A_counter_that_went_back_gives_no_rate()
    {
        var before = new DiskCounters(1000, 5000, 2000, 10000, 1000);

        Assert.Null(DiskReader.Rate(before, before with { WriteOps = 1999 }, TimeSpan.FromSeconds(2)));
        Assert.Null(DiskReader.Rate(before, before with { IoMilliseconds = 10 }, TimeSpan.FromSeconds(2)));
        Assert.Null(DiskReader.Rate(before, before, TimeSpan.Zero));
    }

    [Fact]
    public void The_later_of_two_mounts_on_one_path_is_the_visible_one()
    {
        const string stacked = "22 1 8:2 / /data rw - ext4 /dev/sda2 rw\n23 22 8:17 / /data rw - ext4 /dev/sdb1 rw\n";

        Assert.Equal("8:17", DiskReader.DeviceFor("/data/x", stacked));
    }

    [Fact]
    public void A_path_that_is_not_absolute_has_no_device()
    {
        Assert.Null(DiskReader.DeviceFor("recordings", Mountinfo));
    }

    [Fact]
    public void The_containers_io_accounting_sums_every_device_into_sectors_and_operations()
    {
        const string ioStat =
            "8:16 rbytes=1024 wbytes=4096 rios=2 wios=3 dbytes=0 dios=0\n"
            + "230:0 rbytes=512 wbytes=1536 rios=1 wios=4 dbytes=0 dios=0 cost.vrate=100\n"
            + "garbage line\n";

        // The busy time is not in io.stat: unknown, not zero.
        Assert.Equal(new DiskCounters(ReadOps: 3, ReadSectors: 3, WriteOps: 7, WriteSectors: 11, IoMilliseconds: null), DiskReader.ParseIoStat(ioStat));
    }

    [Fact]
    public void A_missing_empty_or_unreadable_io_accounting_file_gives_no_counters()
    {
        // Unknown is null, never zero.
        Assert.Null(DiskReader.ParseIoStat(null));
        Assert.Null(DiskReader.ParseIoStat(""));
        Assert.Null(DiskReader.ParseIoStat("garbage line\n8:16 nothing=here\n"));
    }

    [Fact]
    public void A_device_line_missing_a_counter_is_skipped_not_half_summed()
    {
        const string ioStat =
            "8:16 rbytes=1024 wbytes=4096 rios=2 wios=3\n"
            + "230:0 rbytes=512 rios=1 wios=4\n"
            + "230:1 rbytes=512 wbytes=512 rios=1\n";

        Assert.Equal(new DiskCounters(ReadOps: 2, ReadSectors: 2, WriteOps: 3, WriteSectors: 8, IoMilliseconds: null), DiskReader.ParseIoStat(ioStat));
        Assert.Null(DiskReader.ParseIoStat("230:0 rbytes=512 rios=1 wios=4\n"));
    }

    [Fact]
    public void Rates_without_busy_time_have_no_busy_share()
    {
        var before = new DiskCounters(0, 0, 0, 0, null);
        var after = new DiskCounters(10, 20, 30, 40, null);

        DiskRates rates = DiskReader.Rate(before, after, TimeSpan.FromSeconds(2))!.Value;

        Assert.Equal(20 * 512 / 2.0, rates.ReadBytesPerSecond);
        Assert.Equal(20.0, rates.OpsPerSecond);
        Assert.Null(rates.BusyPercent);
    }
}
