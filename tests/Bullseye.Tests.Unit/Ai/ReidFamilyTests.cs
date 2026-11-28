using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Faces;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Domain.Modules;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 5: the <c>osnet</c> family's input, and the faces module's <c>reid</c> requirement.</summary>
public sealed class ReidFamilyTests
{
    /// <summary>The entry the owner's export will carry (the file, hash and size are his export's).</summary>
    public static readonly ModelEntry Osnet = new(
        BodyReid.OsnetX025, "test", ReidFamily.Name, "osnet_x0_25.onnx", new string('0', 64),
        BodyReid.InputWidth, BodyReid.InputHeight, "stretch", ModelEntry.Rgb, 1 / 255f,
        [0.485f, 0.456f, 0.406f], [0.229f, 0.224f, 0.225f], [], [], "MIT", null, "Market-1501, MSMT17", ["onnx"],
        Task: BodyReid.Task);

    [Fact]
    public void The_input_is_the_crop_stretched_to_256_by_128_in_rgb_planes_with_imagenet_statistics()
    {
        // A 40 x 100 crop of pure red (packed BGR).
        byte[] crop = [.. Enumerable.Range(0, 40 * 100).SelectMany(_ => new byte[] { 0, 0, 255 })];
        var input = new float[3 * BodyReid.InputWidth * BodyReid.InputHeight];

        ReidFamily.Fill(crop, 40, 100, input, Osnet);

        int plane = BodyReid.InputWidth * BodyReid.InputHeight;
        Assert.All(input[..plane], value => Assert.Equal((1 - 0.485f) / 0.229f, value, 4));
        Assert.All(input[plane..(2 * plane)], value => Assert.Equal(-0.456f / 0.224f, value, 4));
        Assert.All(input[(2 * plane)..], value => Assert.Equal(-0.406f / 0.225f, value, 4));
    }

    [Theory]
    [InlineData(128, 128, "rgb")]
    [InlineData(256, 128, "rgb")]
    [InlineData(128, 256, "bgr")]
    public void An_entry_that_does_not_fit_the_family_is_refused_before_loading(int width, int height, string order)
    {
        ModelEntry entry = Osnet with { InputWidth = width, InputHeight = height, ChannelOrder = order };

        DetectorLoadException error = Assert.Throws<DetectorLoadException>(() =>
            ReidFamily.Create(entry, "missing.onnx", new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default));

        Assert.Contains("256 x 128", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1f, 0.485f, 0.229f)]
    [InlineData(1 / 255f, 0.5f, 0.229f)]
    [InlineData(1 / 255f, 0.485f, 0.5f)]
    public void An_entry_without_torchreid_s_normalisation_is_refused_before_loading(float scale, float firstMean, float firstStd)
    {
        ModelEntry entry = Osnet with { Scale = scale, Mean = [firstMean, 0.456f, 0.406f], Std = [firstStd, 0.224f, 0.225f] };

        DetectorLoadException error = Assert.Throws<DetectorLoadException>(() =>
            ReidFamily.Create(entry, "missing.onnx", new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default));

        Assert.Contains("ImageNet", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_catalogue_s_reid_entry_is_the_owner_s_upload_only_export_and_fits_the_family()
    {
        CatalogueModel model = Assert.Single(ModelCatalogue.Builtin().Models, model => model.Task == BodyReid.Task);
        Assert.Equal(BodyReid.OsnetX025, model.Name);
        Assert.Equal(ReidFamily.Name, model.Family);
        Assert.Equal("osnet_x0_25.onnx", model.File);
        Assert.Equal("6394d550425d29660214ddb443a559db190c2b9234214e9bae93aa267f0a7641", model.Sha256);
        Assert.Equal(891050, model.Size);
        Assert.Null(model.Source);
        Assert.False(model.BuiltIn);

        // As the AI host reads it from its cache of sent models: torchreid's input, which the family checks before loading.
        string cache = Path.Combine(Path.GetTempPath(), "bullseye-reid-models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cache);
        try
        {
            File.Copy(SolutionFiles.File("src", "Bullseye.Ai.Inference", "models.json"), Path.Combine(cache, "models.json"));
            ModelEntry entry = Assert.Single(PlateModelFiles.Entries(cache), entry => entry.Task == BodyReid.Task);
            Assert.Equal((BodyReid.InputWidth, BodyReid.InputHeight), (entry.InputWidth, entry.InputHeight));
            Assert.Equal(ModelEntry.Rgb, entry.ChannelOrder);
            Assert.Equal(BodyReid.Scale, entry.Scale, 6);
            Assert.Equal(BodyReid.Mean.ToArray(), entry.Mean);
            Assert.Equal(BodyReid.Std.ToArray(), entry.Std);
        }
        finally
        {
            Directory.Delete(cache, recursive: true);
        }
    }

    [Fact]
    public void The_shipped_faces_module_with_its_models_catalogued_is_available_and_its_switch_is_accepted()
    {
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;
        Assert.False(faces.ComingLater);
        Assert.True(ModulesApi.Available(ModelCatalogue.Builtin(), faces));
        string directory = Path.Combine(Path.GetTempPath(), "bullseye-reid-library-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var library = new ModelLibrary(directory, ModelCatalogue.Builtin());
            Assert.Null(ModulesApi.UnavailableSwitch(SwitchOn(faces), ModuleRegistry.Builtin(), library));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void A_module_marked_coming_later_is_catalogued_but_unavailable_with_no_files()
    {
        ModuleRegistry registry = FacesComingLater();
        ModuleManifest faces = registry.Find("faces")!;
        Assert.Contains(BodyReid.Task, faces.Models);
        Assert.True(ModulesApi.ModelsCatalogued(ModelCatalogue.Builtin(), faces));

        // A fixture manifest marked coming later: unavailable, not needs_models, though the catalogue has every task.
        Assert.True(faces.ComingLater);
        Assert.False(ModulesApi.Available(ModelCatalogue.Builtin(), faces));
        string directory = Path.Combine(Path.GetTempPath(), "bullseye-reid-library-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var library = new ModelLibrary(directory, ModelCatalogue.Builtin());
            Assert.False(ControlApp.ModelsPresentFor(library, faces));
            Assert.Equal(ModulesApi.StateUnavailable, FacesState(library, registry));
            Assert.NotNull(ModulesApi.UnavailableSwitch(SwitchOn(faces), registry, library));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void A_module_marked_coming_later_stays_unavailable_with_every_file_present_until_its_manifest_drops_the_flag()
    {
        byte[] detector = [1, 2, 3], embedder = [4, 5, 6], reid = [7, 8, 9];
        string json = $$"""
            { "models": [
              { "name": "scrfd", "version": "1", "task": "face_detect", "family": "scrfd", "file": "det.onnx", "sha256": "{{Sha(detector)}}", "size": 3 },
              { "name": "arcface", "version": "1", "task": "face_embed", "family": "arcface", "file": "embed.onnx", "sha256": "{{Sha(embedder)}}", "size": 3 },
              { "name": "osnet-x0-25", "version": "1", "task": "reid", "family": "osnet", "file": "reid.onnx", "sha256": "{{Sha(reid)}}", "size": 3 }
            ] }
            """;
        ModuleRegistry registry = FacesComingLater();
        ModuleManifest faces = registry.Find("faces")!;
        string directory = Path.Combine(Path.GetTempPath(), "bullseye-reid-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "det.onnx"), detector);
            File.WriteAllBytes(Path.Combine(directory, "embed.onnx"), embedder);
            using (var library = new ModelLibrary(directory, new ModelCatalogue(json)))
            {
                // Re-ID is optional for faces (its manifest's optionalModels): without it face jobs still run, with single faces only.
                Assert.Contains(BodyReid.Task, faces.OptionalModels);
                Assert.True(ControlApp.ModelsPresentFor(library, faces));
            }

            // Its detector or embedder missing is not optional.
            File.Delete(Path.Combine(directory, "embed.onnx"));
            using (var library = new ModelLibrary(directory, new ModelCatalogue(json)))
            {
                Assert.False(ControlApp.ModelsPresentFor(library, faces));
            }

            File.WriteAllBytes(Path.Combine(directory, "embed.onnx"), embedder);

            File.WriteAllBytes(Path.Combine(directory, "reid.onnx"), reid);
            using (var library = new ModelLibrary(directory, new ModelCatalogue(json)))
            {
                // Every model present: ready as far as files go, yet still Coming later, its switch refused and nothing started.
                Assert.True(ControlApp.ModelsPresentFor(library, faces));
                Assert.False(ModulesApi.Available(library, faces));
                Assert.Equal(ModulesApi.StateUnavailable, FacesState(library, registry));
                Assert.NotNull(ModulesApi.UnavailableSwitch(SwitchOn(faces), registry, library));
                Assert.DoesNotContain(
                    Bullseye.Control.Host.Analysis.AnalysisConfigurationPusher.Working(registry, library.Catalogue),
                    module => module.Id == "faces");

                // Dropping the flag: then the same library makes it available.
                Assert.True(ModulesApi.Available(library, faces with { ComingLater = false }));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The built-in modules with faces marked coming later: the shipped faces manifest no longer is, so this fixture keeps proving the refusal.</summary>
    private static ModuleRegistry FacesComingLater() => new(
        [.. ModuleRegistry.BuiltinTexts().Select(each =>
        {
            if (each.Name != "faces.json")
            {
                return each;
            }

            System.Text.Json.Nodes.JsonObject manifest = System.Text.Json.Nodes.JsonNode.Parse(each.Json)!.AsObject();
            manifest["comingLater"] = true;
            return (each.Name, manifest.ToJsonString());
        })],
        ManifestSchema.Builtin());

    private static string FacesState(ModelLibrary library, ModuleRegistry registry)
    {
        var on = new StoredSettingsView(new StoredSettings(
            new SettingsLayer { FaceRecognition = true }, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()));
        return Assert.Single(
            ModulesApi.Build(registry, on, ["gate"], _ => true,
                modelsPresent: module => ControlApp.ModelsPresentFor(library, module),
                modelsCatalogued: module => ModulesApi.Available(library, module)),
            module => module.Id == "faces").State;
    }

    private static Dictionary<string, System.Text.Json.JsonElement> SwitchOn(ModuleManifest module) =>
        new() { [module.Switch.Setting] = System.Text.Json.JsonSerializer.SerializeToElement(true) };

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
}
