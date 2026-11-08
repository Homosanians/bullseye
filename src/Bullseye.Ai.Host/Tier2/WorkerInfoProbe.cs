using System.Globalization;
using Bullseye.Contracts.Ai;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// What this worker has, for module placement (1f D17): its CPU cores and the memory the process may use (both honour a container's
/// limits), its accelerators from the DRM render nodes' PCI vendor and device ids, and the inference devices this build can use. Its
/// modules stay empty until the tier-2 executor names the families it holds (1f Task 7); the core names no module. Read once at start and given in every status reply: files only, no device is opened and no plugin
/// is registered, so it costs nothing and never holds up the start.
/// </summary>
/// <remarks>
/// The runtimes are what the configuration makes usable, not a load: <c>cpu</c> always; <c>openvino-cpu</c> when the OpenVINO plugin
/// library is there; <c>openvino-gpu</c> when it is there and an Intel render node is too. Whether a load on them succeeds is the
/// detector's own report (<see cref="AiStatusReply.Device"/>). NVIDIA runtimes (CUDA, TensorRT) are not in this build.
/// </remarks>
public static class WorkerInfoProbe
{
    /// <summary>The worker id of the AI host on the box's own socket.</summary>
    public const string LocalWorker = "local";

    private const string DrmClass = "/sys/class/drm";

    /// <summary>The files and figures the probe reads: the seam the tests fill.</summary>
    /// <param name="RenderNodes">Each DRM render node's PCI vendor and device ids as their sysfs files hold them (<c>0x8086</c>).</param>
    /// <param name="OpenVinoLibrary">Whether the OpenVINO plugin library named in the configuration is there.</param>
    public sealed record Inputs(int CpuCores, long RamBytes, IReadOnlyList<(string Vendor, string Device)> RenderNodes, bool OpenVinoLibrary);

    /// <summary>Probes this machine.</summary>
    /// <param name="workerId"><see cref="LocalWorker"/> on the box's socket; the machine's name for a remote AI host.</param>
    /// <param name="openVinoLibrary">The plugin library's path from the configuration, or null.</param>
    public static WorkerInfo ForThisMachine(string workerId, string? openVinoLibrary) => From(workerId, new Inputs(
        Environment.ProcessorCount,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        OperatingSystem.IsLinux() ? ReadRenderNodes() : [],
        openVinoLibrary is { Length: > 0 } && File.Exists(openVinoLibrary)));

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

        info.Runtimes.Add("cpu");
        if (inputs.OpenVinoLibrary)
        {
            info.Runtimes.Add("openvino-cpu");
            if (intel)
            {
                info.Runtimes.Add("openvino-gpu");
            }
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

    /// <summary>The render nodes' vendor and device ids; a node whose files cannot be read is left out.</summary>
    private static List<(string Vendor, string Device)> ReadRenderNodes()
    {
        var nodes = new List<(string, string)>();
        try
        {
            foreach (string node in Directory.EnumerateDirectories(DrmClass, "renderD*").Order(StringComparer.Ordinal))
            {
                try
                {
                    string vendor = File.ReadAllText(Path.Combine(node, "device", "vendor"));
                    string device = File.ReadAllText(Path.Combine(node, "device", "device"));
                    nodes.Add((vendor.Trim(), device.Trim().ToLower(CultureInfo.InvariantCulture)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Not a PCI device, or not ours to read: not counted.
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
