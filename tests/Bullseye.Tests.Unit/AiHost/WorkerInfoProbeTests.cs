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
    public void An_nvidia_gpu_the_driver_lists_with_the_cuda_provider_gives_the_cuda_runtime_without_a_render_node()
    {
        WorkerInfo info = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(8, 16L << 30, [], OpenVinoLibrary: false, NvidiaGpus: ["NVIDIA GeForce RTX 3060"], CudaLibrary: true));

        Accelerator gpu = Assert.Single(info.Accelerators);
        Assert.Equal("nvidia", gpu.Vendor);
        Assert.Equal("NVIDIA GeForce RTX 3060", gpu.Model);
        Assert.Equal(["cpu", "cuda"], info.Runtimes);
    }

    [Fact]
    public void The_cuda_runtime_needs_both_the_provider_and_a_gpu_and_a_gpu_is_counted_once()
    {
        // The cuda image on a machine with no NVIDIA GPU passed in, and a GPU with the default image.
        Assert.Equal(["cpu"], WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(2, 1L << 30, [], false, [], CudaLibrary: true)).Runtimes);
        Assert.Equal(["cpu"], WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(2, 1L << 30, [], false, ["NVIDIA T400"], CudaLibrary: false)).Runtimes);

        // A GPU seen both as a render node and in the driver's list is one accelerator.
        WorkerInfo both = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(2, 1L << 30, [("0x10de", "0x2504")], false, ["NVIDIA GeForce RTX 3060"], CudaLibrary: true));
        Assert.Single(both.Accelerators);
        Assert.Equal(["cpu", "cuda"], both.Runtimes);
    }

    [Fact]
    public void The_nvidia_driver_lists_each_gpu_by_its_model_line_once_a_gpu_device_node_is_passed_in()
    {
        using var root = new TempDirectory();
        void Gpu(string bus, string information)
        {
            string folder = Path.Combine(root.Path, "proc", "driver", "nvidia", "gpus", bus);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "information"), information);
        }

        Assert.Empty(WorkerInfoProbe.NvidiaGpus(root.Path));
        // Named by PCI bus id on the machine (0000:01:00.0); without the colons here, which Windows refuses in a folder name.
        Gpu("0000-01-00.0", "Model: \t\t NVIDIA GeForce GTX 1650\nIRQ:   \t\t 140\nBus Type:\t PCIe\n");
        Gpu("0000-02-00.0", "IRQ:   \t\t 141\n");
        // The host's driver shows through /proc in any container; with no device node passed in, no GPU counts.
        Directory.CreateDirectory(Path.Combine(root.Path, "dev"));
        File.WriteAllText(Path.Combine(root.Path, "dev", "nvidiactl"), "");
        Assert.Empty(WorkerInfoProbe.NvidiaGpus(root.Path));

        File.WriteAllText(Path.Combine(root.Path, "dev", "nvidia0"), "");
        Assert.Equal(["NVIDIA GeForce GTX 1650", "0000-02-00.0"], WorkerInfoProbe.NvidiaGpus(root.Path));
    }

    [Fact]
    public void Under_wsl_2_the_dxg_device_with_the_nvidia_driver_library_counts_as_one_nvidia_gpu()
    {
        using var root = new TempDirectory();
        string dev = Path.Combine(root.Path, "dev");
        string wslLib = Path.Combine(root.Path, "usr", "lib", "wsl", "lib");
        Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "dxg"), "");

        // dxg alone is any GPU vendor's (or none passed in for NVIDIA): not counted.
        Assert.Empty(WorkerInfoProbe.NvidiaGpus(root.Path));

        Directory.CreateDirectory(wslLib);
        File.WriteAllText(Path.Combine(wslLib, "libcuda.so.1"), "");
        Assert.Equal([WorkerInfoProbe.WslGpu], WorkerInfoProbe.NvidiaGpus(root.Path));

        // The driver library without dxg is not a GPU passed in.
        File.Delete(Path.Combine(dev, "dxg"));
        Assert.Empty(WorkerInfoProbe.NvidiaGpus(root.Path));
    }

    [Fact]
    public void Under_wsl_2_with_the_cuda_library_the_worker_offers_cuda()
    {
        WorkerInfo info = WorkerInfoProbe.From("local", new WorkerInfoProbe.Inputs(8, 16L << 30, [], OpenVinoLibrary: false, NvidiaGpus: [WorkerInfoProbe.WslGpu], CudaLibrary: true));

        Assert.Contains("cuda", info.Runtimes);
        Assert.Equal([WorkerInfoProbe.WslGpu], info.Accelerators.Where(a => a.Vendor == "nvidia").Select(a => a.Model));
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
