using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// What this worker has, for module placement: its CPU cores and the memory the process may use (both honour a container's
/// limits), its accelerators from the DRM render nodes' PCI vendor and device ids, and the inference devices this build can use. Its
/// modules stay empty until the tier-2 executor names the families it holds; the core names no module. Read once at start and given in every status reply: files only, no device is opened and no plugin
/// is registered, so it costs nothing and never holds up the start.
/// </summary>
/// <remarks>
/// The runtimes are what the configuration makes usable, not a load: <c>cpu</c> always; <c>openvino-cpu</c> when the OpenVINO plugin
/// library is there; <c>openvino-gpu</c> when it is there and an Intel render node is too; <c>cuda</c> when the CUDA provider library
/// is there (the cuda image) and the NVIDIA driver lists a GPU. Whether a load on them succeeds is the detector's own report
/// (<see cref="AiStatusReply.Device"/>).
/// </remarks>
public static class WorkerInfoProbe
{
    /// <summary>The worker id of the AI host on the box's own socket.</summary>
    public const string LocalWorker = "local";

    /// <summary>The file under the data directory that keeps a remote worker's id across restarts and container rebuilds.</summary>
    public const string WorkerIdFile = "ai/worker-id";

    /// <summary>The files and figures the probe reads: the seam the tests fill.</summary>
    /// <param name="RenderNodes">Each DRM render node's PCI vendor and device ids as their sysfs files hold them (<c>0x8086</c>).</param>
    /// <param name="OpenVinoLibrary">Whether the OpenVINO plugin library named in the configuration is there.</param>
    /// <param name="NvidiaGpus">The GPUs the NVIDIA driver lists to this container, by model name (<see cref="NvidiaGpus(string)"/>).</param>
    /// <param name="CudaLibrary">Whether ONNX Runtime's CUDA provider library is there.</param>
    public sealed record Inputs(
        int CpuCores,
        long RamBytes,
        IReadOnlyList<(string Vendor, string Device)> RenderNodes,
        bool OpenVinoLibrary,
        IReadOnlyList<string>? NvidiaGpus = null,
        bool CudaLibrary = false);

    /// <summary>Probes this machine.</summary>
    /// <param name="workerId"><see cref="LocalWorker"/> on the box's socket; <see cref="RemoteWorkerId"/> for a remote AI host.</param>
    /// <param name="openVinoLibrary">The plugin library's path from the configuration, or null.</param>
    /// <param name="cudaLibrary">The CUDA provider library's path when the image has it, or null.</param>
    public static WorkerInfo ForThisMachine(string workerId, string? openVinoLibrary, string? cudaLibrary) => From(workerId, new Inputs(
        Environment.ProcessorCount,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        OperatingSystem.IsLinux() ? RenderNodes("/") : [],
        openVinoLibrary is { Length: > 0 } && File.Exists(openVinoLibrary),
        OperatingSystem.IsLinux() ? NvidiaGpus("/") : [],
        cudaLibrary is { Length: > 0 } && File.Exists(cudaLibrary)));

    /// <summary>The worker info of these inputs.</summary>
    public static WorkerInfo From(string workerId, Inputs inputs)
    {
        ArgumentException.ThrowIfNullOrEmpty(workerId);
        ArgumentNullException.ThrowIfNull(inputs);
        var info = new WorkerInfo { WorkerId = workerId, CpuCores = Math.Max(1, inputs.CpuCores), RamBytes = Math.Max(0, inputs.RamBytes) };
        bool intel = false;
        foreach ((string vendor, string device) in inputs.RenderNodes)
        {
            string name = VendorName(vendor);
            intel |= name == "intel";
            info.Accelerators.Add(new Accelerator { Vendor = name, Model = device.Trim(), MemoryBytes = 0 });
        }

        // An NVIDIA GPU passed in through the NVIDIA Container Toolkit often has no render node here: the driver's list counts it.
        IReadOnlyList<string> nvidia = inputs.NvidiaGpus ?? [];
        if (!info.Accelerators.Any(a => a.Vendor == "nvidia"))
        {
            foreach (string model in nvidia)
            {
                info.Accelerators.Add(new Accelerator { Vendor = "nvidia", Model = model, MemoryBytes = 0 });
            }
        }

        info.Runtimes.Add("cpu");
        if (inputs.OpenVinoLibrary)
        {
            info.Runtimes.Add("openvino-cpu");
            if (intel)
            {
                info.Runtimes.Add("openvino-gpu");
            }
        }

        if (inputs.CudaLibrary && nvidia.Count > 0)
        {
            info.Runtimes.Add("cuda");
        }

        return info;
    }

    /// <summary>A PCI vendor id's name: <c>intel</c>, <c>nvidia</c>, <c>amd</c>, or the id itself in lower case.</summary>
    public static string VendorName(string vendorId) => vendorId.Trim().ToLowerInvariant() switch
    {
        "0x8086" => "intel",
        "0x10de" => "nvidia",
        "0x1002" => "amd",
        var other => other,
    };

    /// <summary>
    /// A remote worker's id, stable across restarts: the configured name (<c>BULLSEYE_AI_WORKER_NAME</c>) when there is one, else an
    /// id made once and kept in <see cref="WorkerIdFile"/> under the data directory. Never the machine's name, which in a container
    /// is a random hostname that changes with every rebuild.
    /// </summary>
    public static string RemoteWorkerId(string dataDirectory, string? configured)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        if (configured?.Trim() is { Length: > 0 } name)
        {
            return name;
        }

        string path = Path.Combine(dataDirectory, WorkerIdFile);
        if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } kept)
        {
            return kept;
        }

        string made = "worker-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, made + "\n");
        return made;
    }

    /// <summary>The model of an NVIDIA GPU seen through WSL 2, where the driver does not say which it is.</summary>
    public const string WslGpu = "NVIDIA GPU (through WSL 2)";

    /// <summary>
    /// The GPUs the NVIDIA driver lists under <paramref name="root"/> (<c>/</c> on the machine; a fake tree in tests): one
    /// <c>proc/driver/nvidia/gpus/&lt;bus id&gt;/information</c> per GPU, by its <c>Model:</c> line. A container sees the host's
    /// <c>/proc/driver/nvidia</c> whether or not a GPU is passed in, so they count only with a <c>dev/nvidia&lt;n&gt;</c> node, which
    /// the NVIDIA Container Toolkit adds for each GPU it passes in.
    /// <para>Docker Desktop on Windows (WSL 2) has neither: a GPU passed in there comes through <c>dev/dxg</c>, which every GPU
    /// vendor uses, with the Windows NVIDIA driver's <c>usr/lib/wsl/lib/libcuda.so.1</c> mounted beside it only when an NVIDIA GPU
    /// is requested. Both together count as one NVIDIA GPU, <see cref="WslGpu"/>; the model is not readable there.</para>
    /// Empty without the driver or without a GPU passed in.
    /// </summary>
    public static IReadOnlyList<string> NvidiaGpus(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var gpus = new List<string>();
        if (!HasNvidiaDeviceNode(root))
        {
            if (File.Exists(Path.Combine(root, "dev", "dxg")) && File.Exists(Path.Combine(root, "usr", "lib", "wsl", "lib", "libcuda.so.1")))
            {
                gpus.Add(WslGpu);
            }

            return gpus;
        }

        try
        {
            foreach (string gpu in Directory.EnumerateDirectories(Path.Combine(root, "proc", "driver", "nvidia", "gpus")).Order(StringComparer.Ordinal))
            {
                try
                {
                    string? model = File.ReadLines(Path.Combine(gpu, "information"))
                        .FirstOrDefault(line => line.StartsWith("Model:", StringComparison.Ordinal))?["Model:".Length..].Trim();
                    gpus.Add(model is { Length: > 0 } ? model : Path.GetFileName(gpu));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Listed but not readable here: not counted.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // No NVIDIA driver: no NVIDIA GPU.
        }

        return gpus;
    }

    private static bool HasNvidiaDeviceNode(string root)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(Path.Combine(root, "dev"), "nvidia*")
                .Any(path => Path.GetFileName(path)["nvidia".Length..] is { Length: > 0 } number && number.All(char.IsAsciiDigit));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The render nodes under <paramref name="root"/> (<c>/</c> on the machine; a fake tree in tests): each
    /// <c>sys/class/drm/renderD*</c> whose <c>dev/dri</c> node exists and opens for reading, with its PCI vendor and device ids. sysfs
    /// shows the host's nodes inside a container too, so a node not passed in, or not ours to open, is not counted.
    /// </summary>
    public static IReadOnlyList<(string Vendor, string Device)> RenderNodes(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var nodes = new List<(string, string)>();
        try
        {
            foreach (string node in Directory.EnumerateDirectories(Path.Combine(root, "sys", "class", "drm"), "renderD*").Order(StringComparer.Ordinal))
            {
                try
                {
                    using (File.Open(Path.Combine(root, "dev", "dri", Path.GetFileName(node)), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        // Only that it opens: no ioctl, nothing read.
                    }

                    string vendor = File.ReadAllText(Path.Combine(node, "device", "vendor"));
                    string device = File.ReadAllText(Path.Combine(node, "device", "device"));
                    nodes.Add((vendor.Trim(), device.Trim().ToLower(CultureInfo.InvariantCulture)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Not in this container, not a PCI device, or not ours to open: not counted.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // No DRM class at all: no accelerators.
        }

        return nodes;
    }
}
