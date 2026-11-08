using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;

namespace Bullseye.Tests.Unit.Control;

public class ModulePlacementTests
{
    private static readonly ModuleWorker IntelBox = new(
        ModuleWorker.LocalId, 4, 8L << 30, [new WorkerAccelerator("intel", "0x46a8")], ["cpu", "openvino-cpu", "openvino-gpu"]);

    private static ModulePlacementNeeds Needs(string[] requires, params string[] prefers) => new(requires, prefers);

    [Fact]
    public void A_module_that_requires_nvidia_has_no_worker_on_an_intel_box()
    {
        ModulePlace place = ModulePlacement.Place(Needs(["nvidia"]), [IntelBox]);

        Assert.Null(place.Worker);
        Assert.Equal(["nvidia"], place.Unmet);
    }

    [Fact]
    public void The_local_worker_runs_plates_when_it_has_a_cpu()
    {
        ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;
        ModuleWorker cpuOnly = new(ModuleWorker.LocalId, 2, 4L << 30, [], ["cpu"]);

        ModulePlace place = ModulePlacement.Place(plates.Placement, [cpuOnly]);

        Assert.Equal(ModuleWorker.LocalId, place.Worker);
        Assert.Empty(place.Unmet);
    }

    [Fact]
    public void An_intel_gpu_counts_only_with_the_runtime_that_uses_it()
    {
        ModuleWorker noPlugin = IntelBox with { Runtimes = ["cpu"] };

        Assert.True(ModulePlacement.Has(IntelBox, ModulePlacement.IntelGpu));
        Assert.False(ModulePlacement.Has(noPlugin, ModulePlacement.IntelGpu));
        Assert.Equal(["intel_gpu"], ModulePlacement.Place(Needs(["cpu", "intel_gpu"]), [noPlugin]).Unmet);

        // An NVIDIA card with no CUDA or TensorRT runtime in the build runs nothing that needs it.
        ModuleWorker nvidiaCard = new("gpu-server", 16, 64L << 30, [new WorkerAccelerator("nvidia", "0x2684")], ["cpu"]);
        Assert.False(ModulePlacement.Has(nvidiaCard, ModulePlacement.Nvidia));
        Assert.True(ModulePlacement.Has(nvidiaCard with { Runtimes = ["cpu", "tensorrt"] }, ModulePlacement.Nvidia));
    }

    [Fact]
    public void The_worker_that_meets_most_preferences_is_chosen_then_the_local_one()
    {
        ModuleWorker cpuOnly = new(ModuleWorker.LocalId, 2, 4L << 30, [], ["cpu"]);
        ModuleWorker server = IntelBox with { Id = "analysis-1" };

        Assert.Equal("analysis-1", ModulePlacement.Place(Needs(["cpu"], "intel_gpu"), [cpuOnly, server]).Worker);
        Assert.Equal(ModuleWorker.LocalId, ModulePlacement.Place(Needs(["cpu"]), [server, cpuOnly]).Worker);
    }

    [Fact]
    public void A_requirement_this_build_does_not_know_is_met_by_no_worker()
    {
        ModulePlace place = ModulePlacement.Place(Needs(["tpu"]), [IntelBox]);

        Assert.Null(place.Worker);
        Assert.Equal(["tpu"], place.Unmet);
    }
}
