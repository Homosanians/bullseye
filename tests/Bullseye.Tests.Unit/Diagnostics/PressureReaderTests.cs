using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Pressure stall figures from PSI text.</summary>
public class PressureReaderTests
{
    [Fact]
    public void The_figure_is_the_some_line_avg10()
    {
        Assert.Equal(34.12, PressureReader.ParseSomeAvg10("some avg10=34.12 avg60=20.00 avg300=5.00 total=1\nfull avg10=1.00 avg60=1.00 avg300=1.00 total=2\n"));
    }

    [Fact]
    public void The_some_line_need_not_come_first()
    {
        Assert.Equal(2.5, PressureReader.ParseSomeAvg10("full avg10=9.00 avg60=1.00\nsome avg10=2.50 avg60=1.00\n"));
    }

    [Fact]
    public void A_kernel_without_pressure_gives_none()
    {
        Assert.Null(PressureReader.ParseSomeAvg10(null));
        Assert.Null(PressureReader.ParseSomeAvg10(""));
    }

    [Fact]
    public void A_line_without_avg10_gives_none()
    {
        Assert.Null(PressureReader.ParseSomeAvg10("some avg60=20.00 avg300=5.00 total=1\n"));
        Assert.Null(PressureReader.ParseSomeAvg10("full avg10=1.00\n"));
        Assert.Null(PressureReader.ParseSomeAvg10("some avg10=lots\n"));
    }
}
