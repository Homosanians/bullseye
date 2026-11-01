using Bullseye.Ai.Host;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

public class GpuFiguresTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static string RenderNode(long clientId, long renderNs, long videoNs, string memory = "drm-memory-system0:\t2048 KiB") => $"""
        pos:	0
        flags:	02100002
        mnt_id:	26
        ino:	1035
        drm-driver:	i915
        drm-client-id:	{clientId}
        drm-pdev:	0000:00:02.0
        drm-engine-render:	{renderNs} ns
        drm-engine-copy:	0 ns
        drm-engine-video:	{videoNs} ns
        drm-engine-capacity-video:	2
        {memory}
        """;

    private const string NotDrm = """
        pos:	0
        flags:	02000002
        mnt_id:	15
        ino:	4242
        """;

    [Fact]
    public void Engine_busy_is_the_delta_of_drm_engine_over_wall_time()
    {
        var time = new ManualTimeProvider(Start);
        IReadOnlyList<string> sample = [RenderNode(7, 1_000_000_000, 0), RenderNode(7, 1_000_000_000, 0), NotDrm];
        var gpu = new GpuFigures(() => sample, time);

        // The first read has no earlier one to measure against; the memory is known already.
        GpuReading first = gpu.Read();
        Assert.Equal(GpuFigures.Unavailable, first.Busy);
        Assert.Equal(2048L * 1024, first.MemoryBytes);

        // 2 s later the render engine has run 1 s more (the same client on two descriptors counts once), and the video engine,
        // which has two units, 1 s more across them: half busy, a quarter busy. The busiest engine is the figure.
        time.Advance(TimeSpan.FromSeconds(2));
        sample = [RenderNode(7, 2_000_000_000, 1_000_000_000), RenderNode(7, 2_000_000_000, 1_000_000_000), NotDrm];
        GpuReading second = gpu.Read();

        Assert.Equal(0.5, second.Busy, 3);
        Assert.Equal(2048L * 1024, second.MemoryBytes);
    }

    [Fact]
    public void Missing_fdinfo_reports_unavailable()
    {
        var time = new ManualTimeProvider(Start);
        var none = new GpuFigures(() => null, time);
        var noDrm = new GpuFigures(() => [NotDrm], time);

        none.Read();
        noDrm.Read();
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new GpuReading(GpuFigures.Unavailable, -1), none.Read());
        Assert.Equal(new GpuReading(GpuFigures.Unavailable, -1), noDrm.Read());
    }

    [Fact]
    public void A_driver_that_reports_engines_but_no_memory_says_the_memory_is_unavailable()
    {
        var time = new ManualTimeProvider(Start);
        var gpu = new GpuFigures(() => [RenderNode(3, 5, 0, memory: string.Empty)], time);

        Assert.Equal(-1, gpu.Read().MemoryBytes);
    }

    [Fact]
    public void Memory_in_mebibytes_and_across_regions_is_summed_in_bytes()
    {
        var time = new ManualTimeProvider(Start);
        var gpu = new GpuFigures(() => [RenderNode(3, 5, 0, memory: "drm-memory-system0:\t3 MiB\ndrm-memory-local0:\t512")], time);

        Assert.Equal((3L * 1024 * 1024) + 512, gpu.Read().MemoryBytes);
    }

    [Fact]
    public void A_figure_that_is_not_a_finite_number_reports_unavailable()
    {
        var time = new ManualTimeProvider(Start);
        string broken = RenderNode(3, 0, 0, memory: "drm-memory-system0:\tNaN KiB").Replace("drm-engine-render:\t0 ns", "drm-engine-render:\tNaN ns", StringComparison.Ordinal)
            .Replace("drm-engine-video:\t0 ns", "drm-engine-video:\tInfinity ns", StringComparison.Ordinal).Replace("drm-engine-copy:\t0 ns", "drm-engine-copy:\tNaN ns", StringComparison.Ordinal);
        var gpu = new GpuFigures(() => [broken], time);

        gpu.Read();
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new GpuReading(GpuFigures.Unavailable, -1), gpu.Read());
    }

    [Fact]
    public void A_newer_kernel_s_resident_memory_is_read_where_the_older_key_is_not_printed()
    {
        var time = new ManualTimeProvider(Start);
        var gpu = new GpuFigures(() => [RenderNode(3, 5, 0, memory: "drm-total-system0:\t8 MiB\ndrm-shared-system0:\t0\ndrm-resident-system0:\t6 MiB")], time);

        Assert.Equal(6L * 1024 * 1024, gpu.Read().MemoryBytes);
    }
}
