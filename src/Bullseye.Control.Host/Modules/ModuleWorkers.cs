using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.SystemHealth;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The workers modules are placed on (1f D17), from the AI host's last status as the system sampler read it; never a call of its own,
/// since every page asks for the modules. Today that is the box's own worker: its last worker info, kept while the AI host is not
/// running (it runs only while a module has work, D18), or <see cref="ModuleWorker.LocalCpu"/> before any and for an older AI host
/// whose status has none. Remote workers join with deployment shape b. Thread-safe.
/// </summary>
public sealed class ModuleWorkers(SystemFacts facts)
{
    private ModuleWorker? _last;

    public IReadOnlyList<ModuleWorker> Current()
    {
        if (Of(facts.Ai) is { } seen)
        {
            Volatile.Write(ref _last, seen);
            return [seen];
        }

        return [Volatile.Read(ref _last) ?? ModuleWorker.LocalCpu];
    }

    /// <summary>The worker a status names; null for no status, or one without worker info (an older AI host).</summary>
    public static ModuleWorker? Of(AiStatusReply? status) => status?.Worker is { } info
        ? new ModuleWorker(
            info.WorkerId.Length > 0 ? info.WorkerId : ModuleWorker.LocalId,
            Math.Max(1, info.CpuCores),
            info.RamBytes,
            [.. info.Accelerators.Select(accelerator => new WorkerAccelerator(accelerator.Vendor, accelerator.Model))],
            [.. info.Runtimes])
        : null;
}
