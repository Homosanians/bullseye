using Bullseye.Control.Host.Analysis;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class BoxMemoryTests
{
    private const long GiB = 1024L * 1024 * 1024;

    [Fact]
    public void The_smaller_of_the_containers_limit_and_the_machines_memory_is_the_boxs()
    {
        string machine = $"MemTotal:        {8 * 1024 * 1024} kB\nMemFree:  1024 kB\n";

        Assert.Equal(8 * GiB, BoxMemory.FromTexts((32 * GiB).ToString(System.Globalization.CultureInfo.InvariantCulture), machine));
        Assert.Equal(4 * GiB, BoxMemory.FromTexts((4 * GiB).ToString(System.Globalization.CultureInfo.InvariantCulture), machine));
        Assert.Equal(8 * GiB, BoxMemory.FromTexts("max\n", machine));
        Assert.Equal(4 * GiB, BoxMemory.FromTexts((4 * GiB).ToString(System.Globalization.CultureInfo.InvariantCulture), null));
        Assert.Null(BoxMemory.FromTexts(null, null));
    }
}
