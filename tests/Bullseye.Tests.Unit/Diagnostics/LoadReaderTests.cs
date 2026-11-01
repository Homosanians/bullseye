using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Load average, processor name and I/O wait from proc text.</summary>
public class LoadReaderTests
{
    [Fact]
    public void The_load_is_the_first_figure_of_loadavg() => Assert.Equal(3.8, LoadReader.ParseLoad1("3.80 2.10 1.00 2/300 1234\n"));

    [Fact]
    public void A_missing_or_bad_loadavg_gives_no_load()
    {
        Assert.Null(LoadReader.ParseLoad1(null));
        Assert.Null(LoadReader.ParseLoad1(""));
        Assert.Null(LoadReader.ParseLoad1("busy 1 2"));
    }

    [Fact]
    public void The_processor_is_the_first_model_name() => Assert.Equal("Intel(R) N100", LoadReader.ParseProcessor("processor\t: 0\nmodel name\t: Intel(R) N100\nmodel name\t: Other\n"));

    [Fact]
    public void A_cpuinfo_without_a_model_name_gives_no_processor()
    {
        Assert.Null(LoadReader.ParseProcessor(null));
        Assert.Null(LoadReader.ParseProcessor("processor\t: 0\nBogoMIPS\t: 50.00\n"));
    }

    [Fact]
    public void Io_wait_is_its_share_of_the_time_between_two_readings()
    {
        long[] before = LoadReader.ParseCpuLine("cpu 100 0 100 700 0 0 0 0\ncpu0 1 1 1 1 1 1 1 1\n")!;
        long[] after = LoadReader.ParseCpuLine("cpu 150 0 150 1580 20 0 0 0\n")!;

        Assert.Equal(2.0, LoadReader.ParseIoWaitShare((before, after))!.Value, 6);
    }

    [Fact]
    public void Io_wait_needs_two_good_readings_that_moved_forward()
    {
        long[] line = LoadReader.ParseCpuLine("cpu 100 0 100 700 0 0 0 0")!;

        Assert.Null(LoadReader.ParseIoWaitShare(null));
        Assert.Null(LoadReader.ParseIoWaitShare((line, line)));
        Assert.Null(LoadReader.ParseCpuLine(null));
        Assert.Null(LoadReader.ParseCpuLine("cpu 1 2 x 4 5"));
        Assert.Null(LoadReader.ParseCpuLine("intr 1 2 3"));
    }
}
