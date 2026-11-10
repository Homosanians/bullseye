using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Tests.Unit.Control;
using Google.Protobuf;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Module placement as the control host does it (1f D17): the AI host's worker info, or the box's own CPU without it.</summary>
public class ModuleWorkersTests
{
    private static readonly StoredSettingsView Defaults =
        new(new StoredSettings(SettingsLayer.Empty, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()));

    private static WorkerInfo IntelWorker(string id = "local") => new()
    {
        WorkerId = id,
        CpuCores = 4,
        RamBytes = 8L << 30,
        Accelerators = { new Accelerator { Vendor = "intel", Model = "0x46a8" } },
        Runtimes = { "cpu", "openvino-cpu", "openvino-gpu" },
    };

    private static readonly StoredSettingsView PlatesOn =
        new(new StoredSettings(new SettingsLayer { Plates = true }, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()));

    [Fact]
    public void A_module_on_without_its_models_needs_models_and_one_that_is_off_stays_off()
    {
        // 1f Q7: the box says it, from the model library; a module that is off is just off.
        ModuleModel lacking = Assert.Single(ModulesApi.Build(ModuleRegistry.Builtin(), PlatesOn, ["gate"], _ => true, modelsPresent: _ => false), m => m.Id == "plates");
        Assert.Equal(ModulesApi.StateNeedsModels, lacking.State);
        Assert.True(lacking.On);

        ModuleModel present = Assert.Single(ModulesApi.Build(ModuleRegistry.Builtin(), PlatesOn, ["gate"], _ => true, modelsPresent: _ => true), m => m.Id == "plates");
        Assert.Equal(ModulesApi.StateOn, present.State);

        ModuleModel off = Assert.Single(ModulesApi.Build(ModuleRegistry.Builtin(), Defaults, ["gate"], _ => true, modelsPresent: _ => false), m => m.Id == "plates");
        Assert.Equal(ModulesApi.StateOff, off.State);
    }

    private static void Seen(SystemFacts facts, AiStatusReply? ai) => facts.Set(new SystemFactsReading(null, null, ai, null, null, 1));

    [Fact]
    public void An_old_AI_host_without_worker_info_counts_as_one_cpu_worker()
    {
        // The bytes an AI host from before field 50 sends: they parse, with no worker.
        byte[] old = new AiStatusReply { Device = "openvino-cpu", Model = "yolox-s", StartId = "start" }.ToByteArray();
        AiStatusReply parsed = AiStatusReply.Parser.ParseFrom(old);
        Assert.Null(parsed.Worker);
        Assert.Equal("yolox-s", parsed.Model);

        var facts = new SystemFacts();
        Seen(facts, parsed);
        ModuleWorker worker = Assert.Single(new ModuleWorkers(facts).Current());

        Assert.Equal(ModuleWorker.LocalCpu, worker);
        ModuleModel plates = Assert.Single(ModulesApi.Build(ModuleRegistry.Builtin(), Defaults, [], _ => true, workers: [worker]), m => m.Id == "plates");
        Assert.Equal(ModulesApi.StateOff, plates.State);
        Assert.Null(plates.Worker);
        Assert.Empty(plates.Unmet);
    }

    [Fact]
    public void Without_a_running_AI_host_the_last_worker_seen_stays_and_before_any_the_local_cpu()
    {
        var facts = new SystemFacts();
        var workers = new ModuleWorkers(facts);
        Assert.Equal([ModuleWorker.LocalCpu], workers.Current());

        Seen(facts, new AiStatusReply { Worker = IntelWorker() });
        Assert.Equal(["openvino-gpu"], workers.Current()[0].Runtimes.Where(r => r == "openvino-gpu"));

        // Detection off and no module work: the AI host stops, and its worker is still the box's.
        Seen(facts, null);
        ModuleWorker kept = Assert.Single(workers.Current());
        Assert.Equal(4, kept.CpuCores);
        Assert.Equal("intel", Assert.Single(kept.Accelerators).Vendor);
    }

    [Fact]
    public void A_module_no_worker_can_run_is_no_worker_with_what_it_lacks()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["placement"] = new JsonObject { ["requires"] = new JsonArray("nvidia"), ["prefers"] = new JsonArray() };
        var registry = new ModuleRegistry([("plates.json", manifest.ToJsonString())], ManifestSchema.Builtin());
        ModuleWorker intel = ModuleWorkers.Of(new AiStatusReply { Worker = IntelWorker() })!;

        ModuleModel plates = Assert.Single(ModulesApi.Build(registry, Defaults, [], _ => true, workers: [intel]));

        Assert.Equal(ModulesApi.StateNoWorker, plates.State);
        Assert.Null(plates.Worker);
        Assert.Equal(["nvidia"], plates.Unmet);
    }

    [Fact]
    public void A_module_placed_on_another_worker_names_it()
    {
        ModuleWorker remote = ModuleWorkers.Of(new AiStatusReply { Worker = IntelWorker("analysis-1") })!;

        ModuleModel plates = Assert.Single(ModulesApi.Build(ModuleRegistry.Builtin(), Defaults, [], _ => true, workers: [remote]), m => m.Id == "plates");

        Assert.Equal("analysis-1", plates.Worker);
        Assert.Equal(ModulesApi.StateOff, plates.State);
    }
}
