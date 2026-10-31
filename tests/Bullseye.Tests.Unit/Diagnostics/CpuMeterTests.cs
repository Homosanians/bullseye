using Bullseye.Diagnostics;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>CPU figures from counters over a clock the test moves (task 88).</summary>
public class CpuMeterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_first_reading_has_nothing_to_compare_with()
    {
        var meter = new CpuMeter(new ManualTimeProvider(T0), () => TimeSpan.Zero, () => (0, 0), 4);

        Assert.Equal((null, null), meter.Read());
    }

    [Fact]
    public void The_process_share_is_its_cpu_time_over_the_wall_time_and_the_processors()
    {
        var clock = new ManualTimeProvider(T0);
        TimeSpan used = TimeSpan.Zero;
        var meter = new CpuMeter(clock, () => used, () => null, 4);
        meter.Read();

        // Two cores busy for the whole 2 s of four.
        clock.Advance(TimeSpan.FromSeconds(2));
        used += TimeSpan.FromSeconds(4);

        Assert.Equal((50.0, (double?)null), meter.Read());
    }

    [Fact]
    public void The_machine_share_is_the_busy_part_of_the_time_that_passed_and_a_second_reading_inside_a_second_repeats_the_last()
    {
        var clock = new ManualTimeProvider(T0);
        (long Idle, long Total) times = (1_000, 2_000);
        var meter = new CpuMeter(clock, () => TimeSpan.Zero, () => times, 4);
        meter.Read();

        clock.Advance(TimeSpan.FromSeconds(2));
        times = (1_300, 2_400);
        (double? _, double? system) = meter.Read();
        Assert.Equal(25.0, system);

        clock.Advance(TimeSpan.FromMilliseconds(300));
        times = (1_300, 9_999);
        Assert.Equal(25.0, meter.Read().System);
    }

    [Fact]
    public void A_cpu_line_of_proc_stat_gives_idle_and_total()
    {
        (long Idle, long Total)? read = CpuMeter.ParseProcStat("cpu  100 20 30 400 50 6 7 8 9 10");

        Assert.Equal((450, 621), read);
        Assert.Null(CpuMeter.ParseProcStat("cpu0 1 2 3 4 5"));
        Assert.Null(CpuMeter.ParseProcStat("cpu  a b c d e"));
        Assert.Null(CpuMeter.ParseProcStat(null));
    }

    [Fact]
    public void In_a_container_the_box_share_is_its_cgroup_usage_over_the_wall_time_and_its_allowed_cpus()
    {
        var clock = new ManualTimeProvider(T0);
        long usage = 5_000_000;
        // The host's /proc/stat says 90 % busy; the container's own counter must win.
        (long Idle, long Total) host = (1_000, 2_000);
        var meter = new CpuMeter(clock, () => TimeSpan.Zero, () => host, () => new ContainerCpu(usage, 2), 4);
        meter.Read();

        // One core's worth for the 2 s, of the two the container may use.
        clock.Advance(TimeSpan.FromSeconds(2));
        usage += 1_000_000;
        host = (1_100, 3_000);

        Assert.Equal(25.0, meter.Read().System);
    }

    [Fact]
    public void Without_a_cgroup_the_box_share_comes_from_proc_stat()
    {
        var clock = new ManualTimeProvider(T0);
        (long Idle, long Total) host = (1_000, 2_000);
        var meter = new CpuMeter(clock, () => TimeSpan.Zero, () => host, () => null, 4);
        meter.Read();

        clock.Advance(TimeSpan.FromSeconds(2));
        host = (1_300, 2_400);

        Assert.Equal(25.0, meter.Read().System);
    }

    [Fact]
    public void A_cgroup_counter_that_goes_back_gives_no_figure_for_that_reading()
    {
        var clock = new ManualTimeProvider(T0);
        long usage = 5_000_000;
        var meter = new CpuMeter(clock, () => TimeSpan.Zero, () => (1_000, 2_000), () => new ContainerCpu(usage, 2), 4);
        meter.Read();

        clock.Advance(TimeSpan.FromSeconds(2));
        usage = 1_000;

        Assert.Null(meter.Read().System);
    }

    [Fact]
    public void The_usage_of_cpu_stat_is_its_usage_usec_line()
    {
        Assert.Equal(123_456L, CpuMeter.ParseCgroupUsage("usage_usec 123456\nuser_usec 100000\nsystem_usec 23456\n"));
        Assert.Null(CpuMeter.ParseCgroupUsage("user_usec 100000\n"));
        Assert.Null(CpuMeter.ParseCgroupUsage("usage_usec many\n"));
        Assert.Null(CpuMeter.ParseCgroupUsage(null));
    }

    [Fact]
    public void A_cpu_quota_gives_the_allowed_cpus_and_max_gives_none()
    {
        Assert.Equal(2.5, CpuMeter.ParseCpuMax("250000 100000\n"));
        Assert.Null(CpuMeter.ParseCpuMax("max 100000\n"));
        Assert.Null(CpuMeter.ParseCpuMax("250000\n"));
        Assert.Null(CpuMeter.ParseCpuMax("250000 0\n"));
        Assert.Null(CpuMeter.ParseCpuMax(null));
    }

    [Fact]
    public void A_cpuset_counts_its_cpus()
    {
        Assert.Equal(5, CpuMeter.CountCpuset("0-3,5\n"));
        Assert.Equal(1, CpuMeter.CountCpuset("7"));
        Assert.Null(CpuMeter.CountCpuset(""));
        Assert.Null(CpuMeter.CountCpuset("3-1"));
        Assert.Null(CpuMeter.CountCpuset(null));
    }

    [Fact]
    public void The_allowed_cpus_are_the_quota_then_the_cpuset_then_the_processors()
    {
        Assert.Equal(1.5, CpuMeter.AllowedCpus("150000 100000", "0-3", 8));
        Assert.Equal(4, CpuMeter.AllowedCpus("max 100000", "0-3", 8));
        Assert.Equal(8, CpuMeter.AllowedCpus(null, null, 8));
        // A quota larger than the cpuset cannot be used past the cpuset.
        Assert.Equal(2, CpuMeter.AllowedCpus("400000 100000", "0-1", 8));
    }
}
