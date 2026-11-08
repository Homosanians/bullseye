namespace Bullseye.Control.Domain.Modules;

/// <summary>An accelerator of a worker: its vendor (<c>intel</c>, <c>nvidia</c>, <c>amd</c> or a PCI id) and model.</summary>
public sealed record WorkerAccelerator(string Vendor, string Model);

/// <summary>
/// A worker modules can be placed on (1f D17): the AI host's machine, the box itself today, an added analysis server with deployment
/// shape b. <paramref name="Runtimes"/> are the inference devices it can use (<c>cpu</c>, <c>openvino-gpu</c>, ...).
/// </summary>
public sealed record ModuleWorker(string Id, int CpuCores, long RamBytes, IReadOnlyList<WorkerAccelerator> Accelerators, IReadOnlyList<string> Runtimes)
{
    /// <summary>The id of the AI host on the box's own socket.</summary>
    public const string LocalId = "local";

    /// <summary>
    /// The box's own worker as far as is known without its word: one CPU and nothing else. It stands for an AI host that is not
    /// running (it runs only while a module has work, 1f D18) and for an older one whose status has no worker info.
    /// </summary>
    public static ModuleWorker LocalCpu { get; } = new(LocalId, 1, 0, [], ["cpu"]);
}

/// <summary>Where a module runs: its worker's id, or null with <paramref name="Unmet"/>, the requirements no worker meets.</summary>
public sealed record ModulePlace(string? Worker, IReadOnlyList<string> Unmet);

/// <summary>
/// Places a module on a worker that meets its manifest's <c>requires</c> (1f D17), preferring the one that meets most of its
/// <c>prefers</c>, then the local worker, then by id. Requirements name hardware a module can use, not hardware merely present:
/// <c>cpu</c> is any core; <c>intel_gpu</c> an Intel accelerator with the <c>openvino-gpu</c> runtime; <c>nvidia</c> an NVIDIA
/// accelerator with a CUDA or TensorRT runtime (none in this build). A requirement this code does not know is met by no worker.
/// </summary>
public static class ModulePlacement
{
    public const string Cpu = "cpu";
    public const string IntelGpu = "intel_gpu";
    public const string Nvidia = "nvidia";

    private static readonly string[] NvidiaRuntimes = ["cuda", "tensorrt"];

    public static ModulePlace Place(ModulePlacementNeeds needs, IReadOnlyList<ModuleWorker> workers)
    {
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(workers);
        ModuleWorker? best = workers
            .Where(worker => needs.Requires.All(need => Has(worker, need)))
            .OrderByDescending(worker => needs.Prefers.Count(prefer => Has(worker, prefer)))
            .ThenByDescending(worker => worker.Id == ModuleWorker.LocalId)
            .ThenBy(worker => worker.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (best is not null)
        {
            return new ModulePlace(best.Id, []);
        }

        // What no worker has; when each is somewhere but no worker has them all, all of them.
        string[] missing = [.. needs.Requires.Where(need => !workers.Any(worker => Has(worker, need))).Distinct()];
        return new ModulePlace(null, missing.Length > 0 ? missing : [.. needs.Requires.Distinct()]);
    }

    /// <summary>Whether the worker can use the hardware a requirement names.</summary>
    public static bool Has(ModuleWorker worker, string requirement)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return requirement switch
        {
            Cpu => worker.CpuCores > 0,
            IntelGpu => worker.Accelerators.Any(a => a.Vendor == "intel") && worker.Runtimes.Contains("openvino-gpu"),
            Nvidia => worker.Accelerators.Any(a => a.Vendor == "nvidia") && worker.Runtimes.Any(NvidiaRuntimes.Contains),
            _ => false,
        };
    }
}
