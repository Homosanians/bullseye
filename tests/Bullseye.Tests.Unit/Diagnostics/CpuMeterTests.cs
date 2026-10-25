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
}
