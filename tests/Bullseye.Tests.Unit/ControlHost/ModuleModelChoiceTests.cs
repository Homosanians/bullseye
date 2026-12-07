using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Which model each module uses (with several models installed, it must be plain
/// which one works): every card of the library says how its model is used, a module whose manifest names a model choice lets the admin pick among
/// the complete sets installed, and the AI host is sent only what the modules use.
/// </summary>
public sealed class ModuleModelChoiceTests : IDisposable
{
    private const string Choice = "smart_search.model";

    private static readonly byte[] FinderBytes = [1, 1, 1];
    private static readonly byte[] SlotsBytes = [2, 2, 2];
    private static readonly byte[] CyrillicBytes = [3, 3, 3];
    private static readonly byte[] BigImageBytes = [4, 4, 4];
    private static readonly byte[] BigTextBytes = [5, 5, 5];
    private static readonly byte[] SmallImageBytes = [6, 6, 6];
    private static readonly byte[] SmallTextBytes = [7, 7, 7];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-choice-" + Guid.NewGuid().ToString("N"));

    public ModuleModelChoiceTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>
    /// The real catalogue's shape: the image's detector and one more, the plates' finder, fixed-slot reader and optional Cyrillic reader,
    /// and two embedding models of two towers each, the bigger first.
    /// </summary>
    private static string Catalogue(string smallTextVersion = "2") => $$"""
        { "default": "base", "models": [
          { "name": "base", "version": "1", "task": "detect", "family": "yolo-e2e", "file": "base.onnx", "sha256": "{{new string('a', 64)}}", "size": 10, "builtIn": true },
          { "name": "alpha", "version": "1", "task": "detect", "family": "yolo", "file": "alpha.onnx", "sha256": "{{new string('b', 64)}}", "size": 10 },
          { "name": "finder", "version": "1", "task": "plate_detect", "family": "plate-yolo-e2e", "file": "finder.onnx", "sha256": "{{Sha(FinderBytes)}}", "size": 3 },
          { "name": "slots", "version": "1", "task": "plate_ocr", "family": "plate-ocr-slots", "file": "slots.onnx", "sha256": "{{Sha(SlotsBytes)}}", "size": 3 },
          { "name": "cyrillic", "version": "1", "task": "plate_ocr", "family": "plate-ocr-ctc", "file": "cyrillic.onnx", "sha256": "{{Sha(CyrillicBytes)}}", "size": 3, "optional": true },
          { "name": "big-image", "version": "1", "task": "image_embed", "family": "embed-image", "embedModel": "big", "file": "big-image.onnx", "sha256": "{{Sha(BigImageBytes)}}", "size": 3 },
          { "name": "big-text", "version": "1", "task": "text_embed", "family": "embed-text", "embedModel": "big", "file": "big-text.onnx", "sha256": "{{Sha(BigTextBytes)}}", "size": 3 },
          { "name": "small-image", "version": "2", "task": "image_embed", "family": "embed-image", "embedModel": "small", "title": "Small", "file": "small-image.onnx", "sha256": "{{Sha(SmallImageBytes)}}", "size": 3 },
          { "name": "small-text", "version": "{{smallTextVersion}}", "task": "text_embed", "family": "embed-text", "embedModel": "small", "file": "small-text.onnx", "sha256": "{{Sha(SmallTextBytes)}}", "size": 3 }
        ] }
        """;

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private void Install(params string[] names)
    {
        var bytes = new Dictionary<string, byte[]>
        {
            ["finder"] = FinderBytes,
            ["slots"] = SlotsBytes,
            ["cyrillic"] = CyrillicBytes,
            ["big-image"] = BigImageBytes,
            ["big-text"] = BigTextBytes,
            ["small-image"] = SmallImageBytes,
            ["small-text"] = SmallTextBytes,
        };
        foreach (string name in names)
        {
            File.WriteAllBytes(Path.Combine(_directory, name + ".onnx"), bytes[name]);
        }
    }

    private ModelLibrary Library(string smallTextVersion = "2") => new(_directory, new ModelCatalogue(Catalogue(smallTextVersion)));

    private static IReadOnlyDictionary<string, ModelRole> Usage(ModelLibrary library, string? chosen = null) =>
        ModelUsage.Of(library.List(), ModuleRegistry.Builtin().All, "base", path => path == Choice ? chosen : null);

    // ---- The manifests ----

    [Fact]
    public void Smart_search_names_its_model_choice_and_the_plates_have_none()
    {
        ModuleManifest smart = ModuleRegistry.Builtin().Find("smart_search")!;
        Assert.Equal(new ModuleModelChoice(Choice, "embedModel"), smart.ModelChoice);
        Assert.Contains(Choice, smart.Settings);
        Assert.Null(ModuleRegistry.Builtin().Find("plates")!.ModelChoice);
        Assert.Empty(ModuleRegistry.Builtin().Failed);
    }

    [Fact]
    public void A_model_choice_whose_setting_the_module_does_not_own_is_refused()
    {
        ModuleManifest smart = ModuleRegistry.Builtin().Find("smart_search")!;
        ModuleManifest wrong = smart with { ModelChoice = new ModuleModelChoice("detection.model", "embedModel") };

        Assert.Contains(ModuleModelChoiceRules.Problems(wrong), problem => problem.Contains("detection.model", StringComparison.Ordinal));
        Assert.Empty(ModuleModelChoiceRules.Problems(smart));
    }

    [Fact]
    public void The_choice_is_a_global_setting_only_and_takes_a_name_or_nothing()
    {
        Assert.True(SettingCatalog.SmartSearchModel.AllowedAt(SettingLayer.Global));
        Assert.False(SettingCatalog.SmartSearchModel.AllowedAt(SettingLayer.Camera));
        Assert.Equal(string.Empty, BuiltInDefaults.Settings.SmartSearchModel);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { SmartSearchModel = string.Empty }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { SmartSearchModel = "siglip2-b16-224" }, SettingLayer.Global));
        Assert.NotEmpty(SettingsValidator.Validate(new SettingsLayer { SmartSearchModel = "../x" }, SettingLayer.Global));
        Assert.NotEmpty(SettingsValidator.Validate(new SettingsLayer { SmartSearchModel = "big" }, SettingLayer.Camera));
    }

    // ---- How each model is used ----

    [Fact]
    public void Nothing_installed_uses_the_detector_in_force_and_no_module_model()
    {
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(ModelUsage.InUse, usage["base"].Usage);
        Assert.Equal(ModelUsage.NotUsed, usage["alpha"].Usage);
        Assert.All(["finder", "slots", "cyrillic", "big-image", "big-text", "small-image", "small-text"], name => Assert.Equal(ModelUsage.NotUsed, usage[name].Usage));
        Assert.All(usage.Values, role => Assert.Null(role.Choice));
    }

    [Fact]
    public void The_plates_use_their_finder_and_reader_and_the_cyrillic_reader_when_needed()
    {
        Install("finder", "slots", "cyrillic");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(ModelUsage.InUse, usage["finder"].Usage);
        Assert.Equal(ModelUsage.InUse, usage["slots"].Usage);
        Assert.Equal(ModelUsage.WhenNeeded, usage["cyrillic"].Usage);
        Assert.Null(usage["cyrillic"].Choice);
    }

    [Fact]
    public void With_both_pairs_installed_and_none_chosen_the_first_in_the_catalogue_is_used_and_the_other_can_be_chosen()
    {
        Install("big-image", "big-text", "small-image", "small-text");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(ModelUsage.InUse, usage["big-image"].Usage);
        Assert.Equal(ModelUsage.InUse, usage["big-text"].Usage);
        Assert.Null(usage["big-image"].Choice);
        Assert.Equal(ModelUsage.Fallback, usage["small-image"].Usage);
        Assert.Equal(ModelUsage.Fallback, usage["small-text"].Usage);
        Assert.Equal(new ModelChoice(Choice, "small", "Small"), usage["small-image"].Choice);
        Assert.Equal(new ModelChoice(Choice, "small", "Small"), usage["small-text"].Choice);
    }

    [Fact]
    public void The_chosen_pair_is_used_and_the_other_becomes_the_fallback()
    {
        Install("big-image", "big-text", "small-image", "small-text");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library, chosen: "small");

        Assert.Equal(ModelUsage.InUse, usage["small-image"].Usage);
        Assert.Equal(ModelUsage.InUse, usage["small-text"].Usage);
        Assert.Equal(ModelUsage.Fallback, usage["big-image"].Usage);
        Assert.Equal(new ModelChoice(Choice, "big", "big"), usage["big-text"].Choice);
    }

    [Fact]
    public void A_chosen_pair_missing_a_tower_is_not_used_and_cannot_be_chosen()
    {
        Install("big-image", "big-text", "small-image");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library, chosen: "small");

        Assert.Equal(ModelUsage.InUse, usage["big-image"].Usage);
        Assert.Equal(ModelUsage.InUse, usage["big-text"].Usage);
        Assert.Equal(ModelUsage.NotUsed, usage["small-image"].Usage);
        Assert.Null(usage["small-image"].Choice);
    }

    [Fact]
    public void Every_model_of_a_set_carries_its_set_installed_or_not_so_the_page_shows_one_block()
    {
        Install("big-image", "big-text", "small-image");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(new ModelSet(Choice, "big", "big", Complete: true), usage["big-image"].Set);
        Assert.Equal(new ModelSet(Choice, "big", "big", Complete: true), usage["big-text"].Set);
        Assert.Equal(new ModelSet(Choice, "small", "Small", Complete: false), usage["small-image"].Set);
        Assert.Equal(new ModelSet(Choice, "small", "Small", Complete: false), usage["small-text"].Set);
        Assert.Equal(ModelUsage.NotUsed, usage["small-text"].Usage);
        Assert.Null(usage["small-text"].Choice);
    }

    [Fact]
    public void Towers_of_one_model_at_different_versions_are_not_a_pair()
    {
        Install("small-image", "small-text");
        using ModelLibrary library = Library(smallTextVersion: "3");
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(ModelUsage.NotUsed, usage["small-image"].Usage);
        Assert.Equal(ModelUsage.NotUsed, usage["small-text"].Usage);
    }

    [Fact]
    public void Only_the_second_pair_installed_is_used()
    {
        Install("small-image", "small-text");
        using ModelLibrary library = Library();
        IReadOnlyDictionary<string, ModelRole> usage = Usage(library);

        Assert.Equal(ModelUsage.InUse, usage["small-image"].Usage);
        Assert.Equal(ModelUsage.InUse, usage["small-text"].Usage);
        Assert.Equal(ModelUsage.NotUsed, usage["big-image"].Usage);
    }

    [Fact]
    public void A_module_is_ready_only_when_each_of_its_tasks_has_a_model_it_uses()
    {
        // One tower of each model: every task has a present model, but no pair, so smart search still needs models.
        Install("big-image", "small-text");
        ModuleManifest smart = ModuleRegistry.Builtin().Find("smart_search")!;
        using (ModelLibrary library = Library())
        {
            Assert.False(ControlApp.ModelsPresentFor(library, smart));
        }

        Install("big-text");
        using (ModelLibrary library = Library())
        {
            Assert.True(ControlApp.ModelsPresentFor(library, smart));
        }
    }

    [Fact]
    public void The_cards_say_how_each_model_is_used_and_what_choosing_it_writes()
    {
        Install("big-image", "big-text", "small-image", "small-text", "finder", "slots", "cyrillic");
        using ModelLibrary library = Library();

        ModelLibraryModel built = ModelsApi.Build(library, new Dictionary<string, DownloadProgress>(), "base", null, ModuleRegistry.Builtin(), setting: path => path == Choice ? "small" : null);
        Dictionary<string, ModelCardModel> cards = built.Models.ToDictionary(card => card.Name);

        Assert.Equal(ModelUsage.InUse, cards["base"].Usage);
        Assert.True(cards["base"].InUse);
        Assert.Equal(ModelUsage.InUse, cards["small-image"].Usage);
        Assert.False(cards["small-image"].InUse);
        Assert.Equal(ModelUsage.Fallback, cards["big-image"].Usage);
        Assert.Equal(new ModelChoice(Choice, "big", "big"), cards["big-image"].Choice);
        Assert.Equal(ModelUsage.WhenNeeded, cards["cyrillic"].Usage);
    }

    // ---- What may be removed ----

    private static string? UsedBy(ModelLibrary library, string name, string? chosen = null) =>
        ModelsApi.UsedBy(library.List(), ModuleRegistry.Builtin().All, "base", path => path == Choice ? chosen : null, name)?.Module;

    [Fact]
    public void The_detector_in_force_is_used_by_object_detection_or_by_the_detector_alone_with_no_manifest()
    {
        using ModelLibrary library = Library();

        Assert.Equal("detection", UsedBy(library, "base"));
        Assert.Null(UsedBy(library, "alpha"));
        ModelUser? alone = ModelsApi.UsedBy(library.List(), [], "base", _ => null, "base");
        Assert.NotNull(alone);
        Assert.Null(alone.Module);
    }

    [Fact]
    public void Each_tower_of_the_smart_search_pair_in_use_is_used_by_smart_search_and_the_other_pair_is_free()
    {
        Install("big-image", "big-text", "small-image", "small-text");
        using ModelLibrary library = Library();

        Assert.Equal("smart_search", UsedBy(library, "big-image"));
        Assert.Equal("smart_search", UsedBy(library, "big-text"));
        Assert.Null(UsedBy(library, "small-image"));
        Assert.Null(UsedBy(library, "small-text"));
        Assert.Equal("smart_search", UsedBy(library, "small-text", chosen: "small"));
        Assert.Null(UsedBy(library, "big-text", chosen: "small"));
    }

    [Fact]
    public void The_plate_finder_and_reader_in_use_and_the_reader_used_when_needed_are_used_by_licence_plates()
    {
        Install("finder", "slots", "cyrillic");
        using ModelLibrary library = Library();

        Assert.Equal("plates", UsedBy(library, "finder"));
        Assert.Equal("plates", UsedBy(library, "slots"));
        Assert.Equal("plates", UsedBy(library, "cyrillic"));
    }

    [Fact]
    public void A_model_not_installed_or_not_used_is_used_by_nothing()
    {
        Install("small-image");
        using ModelLibrary library = Library();

        Assert.Null(UsedBy(library, "small-image"));
        Assert.Null(UsedBy(library, "finder"));
        Assert.Null(UsedBy(library, "no-such-model"));
    }

    [Fact]
    public async Task Removing_a_model_a_module_uses_is_refused_in_plain_words_and_its_fallback_goes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<ModelLibrary>();
            services.AddSingleton(provider => new ModelLibrary(
                Path.Combine(provider.GetRequiredService<ControlOptions>().DataDirectory, "models"), new ModelCatalogue(Catalogue())));
        });
        await host.SignInAsync();
        string models = Path.Combine(host.DataDirectory, "models");
        Directory.CreateDirectory(models);
        foreach ((string name, byte[] bytes) in new[] { ("big-image", BigImageBytes), ("big-text", BigTextBytes), ("small-image", SmallImageBytes), ("small-text", SmallTextBytes), ("finder", FinderBytes), ("slots", SlotsBytes), ("cyrillic", CyrillicBytes) })
        {
            File.WriteAllBytes(Path.Combine(models, name + ".onnx"), bytes);
        }

        foreach ((string name, string module) in new[] { ("big-text", "smart_search"), ("big-image", "smart_search"), ("finder", "plates"), ("slots", "plates"), ("cyrillic", "plates") })
        {
            using HttpResponseMessage refused = await host.Client.DeleteAsync($"api/v1/intelligence/models/{name}");
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            JsonElement problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("InUse", problem.GetProperty("reason").GetString());
            Assert.Equal(module, problem.GetProperty("usedBy").GetString());
            Assert.False(problem.TryGetProperty("detail", out _));
            Assert.True(File.Exists(Path.Combine(models, name + ".onnx")));
        }

        using HttpResponseMessage removed = await host.Client.DeleteAsync("api/v1/intelligence/models/small-text");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.False(File.Exists(Path.Combine(models, "small-text.onnx")));
    }

    // ---- Which text model reads a sentence ----

    [Fact]
    public void A_sentence_is_read_only_by_the_text_model_in_use_so_the_other_set_s_hours_read_not_indexed()
    {
        Install("big-image", "big-text", "small-image", "small-text");
        using ModelLibrary library = Library();

        Assert.Equal([("big", "1")], ControlApp.TextModelsInUse(library, ModuleRegistry.Builtin().All, _ => null));
        Assert.Equal([("small", "2")], ControlApp.TextModelsInUse(library, ModuleRegistry.Builtin().All, path => path == Choice ? "small" : null));
    }

    [Fact]
    public void With_no_text_model_of_the_catalogue_in_use_every_one_is_asked_as_before()
    {
        using ModelLibrary library = Library();

        Assert.Equal([("big", "1"), ("small", "2")], ControlApp.TextModelsInUse(library, ModuleRegistry.Builtin().All, _ => null));
    }

    // ---- What the AI host is sent ----

    [Fact]
    public async Task The_ai_host_gets_only_the_pair_in_use_and_loses_the_other()
    {
        Install("big-image", "big-text", "small-image", "small-text");
        using ModelLibrary library = Library();
        var ai = new FakeAiHost { Status = new AiStatusReply() };
        ai.Status.SentModels.Add(new SentModel { Name = "small-image", Sha256 = Sha(SmallImageBytes) });
        string? chosen = null;
        var sender = new ModelSender(library, ai, () => "base", TimeProvider.System, new LoggerFactory().CreateLogger("test"))
        {
            NotUsed = () => ModelUsage.NotUsedByModules(Usage(library, chosen), library.List(), ["image_embed", "text_embed", "plate_detect", "plate_ocr"]),
        };

        Assert.True(await sender.SyncAsync(null, CancellationToken.None));
        Assert.Equal(["big-image", "big-text"], ai.Models.Keys.Order());
        Assert.DoesNotContain(ai.Status.SentModels, model => model.Name == "small-image");

        // The admin chooses the other pair: it goes, and the first is taken out, so the AI host can only load the one chosen.
        chosen = "small";
        Assert.True(await sender.SyncAsync(null, CancellationToken.None));
        Assert.Contains("small-image", ai.Models.Keys);
        Assert.Contains("small-text", ai.Models.Keys);
        Assert.DoesNotContain(ai.Status.SentModels, model => model.Name.StartsWith("big", StringComparison.Ordinal));
    }
}
