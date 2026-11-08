using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Storage;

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

    [Fact]
    public void A_render_node_counts_only_when_its_dev_node_is_there_as_sysfs_shows_host_nodes_in_a_container()
    {
        using var root = new TempDirectory();
        void SysNode(string name, string vendor, string device)
        {
            string folder = Path.Combine(root.Path, "sys", "class", "drm", name, "device");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "vendor"), vendor + "\n");
            File.WriteAllText(Path.Combine(folder, "device"), device + "\n");
        }

        SysNode("renderD128", "0x8086", "0x46A8");
        SysNode("renderD129", "0x10de", "0x2684");
        Directory.CreateDirectory(Path.Combine(root.Path, "dev", "dri"));
        File.WriteAllText(Path.Combine(root.Path, "dev", "dri", "renderD128"), string.Empty);

        Assert.Equal([("0x8086", "0x46a8")], WorkerInfoProbe.RenderNodes(root.Path));

        // With no dev node at all (a container given no GPU), no accelerator and no openvino-gpu.
        File.Delete(Path.Combine(root.Path, "dev", "dri", "renderD128"));
        WorkerInfo info = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(2, 1L << 30, WorkerInfoProbe.RenderNodes(root.Path), OpenVinoLibrary: true));
        Assert.Empty(info.Accelerators);
        Assert.Equal(["cpu", "openvino-cpu"], info.Runtimes);
    }

    [Fact]
    public void A_remote_worker_keeps_one_id_across_restarts_or_takes_its_configured_name()
    {
        using var data = new TempDirectory();

        string first = WorkerInfoProbe.RemoteWorkerId(data.Path, null);
        string again = WorkerInfoProbe.RemoteWorkerId(data.Path, " ");

        Assert.StartsWith("worker-", first, StringComparison.Ordinal);
        Assert.Equal(first, again);
        Assert.Equal("analysis-1", WorkerInfoProbe.RemoteWorkerId(data.Path, "analysis-1"));
    }
}
