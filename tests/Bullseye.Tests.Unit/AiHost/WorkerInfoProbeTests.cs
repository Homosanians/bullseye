using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.AiHost;

public class WorkerInfoProbeTests
{
    [Fact]
    public void An_intel_render_node_with_the_openvino_plugin_gives_the_gpu_runtime()
    {
        WorkerInfo info = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(4, 8L << 30, [("0x8086", "0x46a8")], OpenVinoLibrary: true));

        Assert.Equal("local", info.WorkerId);
        Assert.Equal(4, info.CpuCores);
        Assert.Equal(8L << 30, info.RamBytes);
        Accelerator gpu = Assert.Single(info.Accelerators);
        Assert.Equal("intel", gpu.Vendor);
        Assert.Equal("0x46a8", gpu.Model);
        Assert.Equal(["cpu", "openvino-cpu", "openvino-gpu"], info.Runtimes);
        Assert.Empty(info.Modules);
    }

    [Fact]
    public void Without_the_plugin_only_the_cpu_runtime_and_vendors_by_their_names()
    {
        WorkerInfo info = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(2, 1L << 30, [("0x10de", "0x2684"), ("0x1002", "0x73bf"), ("0x1af4", "0x1050")], OpenVinoLibrary: false));

        Assert.Equal(["nvidia", "amd", "0x1af4"], info.Accelerators.Select(a => a.Vendor));
        Assert.Equal(["cpu"], info.Runtimes);
    }
}
