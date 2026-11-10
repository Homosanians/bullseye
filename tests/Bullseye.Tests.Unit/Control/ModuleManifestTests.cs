using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Modules;

namespace Bullseye.Tests.Unit.Control;

public class ModuleManifestTests
{
    private static readonly ManifestSchema Schema = ManifestSchema.Builtin();

    internal static JsonObject Plates() =>
        JsonNode.Parse(ModuleRegistry.BuiltinTexts().Single(text => text.Name == "plates.json").Json)!.AsObject();

    private static ModuleManifest PlatesManifest() => ModuleRegistry.Builtin().Find("plates")!;

    [Fact]
    public void Every_embedded_manifest_passes_the_schema()
    {
        IReadOnlyList<(string Name, string Json)> manifests = ModuleRegistry.BuiltinTexts();

        Assert.Contains(manifests, manifest => manifest.Name == "plates.json");
        foreach ((string name, string json) in manifests)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            Assert.True(Schema.Check(document.RootElement).Count == 0, $"{name}: {string.Join(" ", Schema.Check(document.RootElement))}");
        }
    }

    [Fact]
    public void Detection_is_a_module_whose_switch_and_settings_are_1ds_unchanged()
    {
        // 1f Task 4: the manifest fits 1d's detection without moving a setting path; a manifest that failed would turn its UI off.
        ModuleRegistry registry = ModuleRegistry.Builtin();
        ModuleManifest detection = registry.Find("detection")!;

        Assert.Empty(registry.Failed);
        Assert.False(registry.IsFailed(detection));
        Assert.Equal(SettingPaths.DetectionEnabled, detection.Switch.Setting);
        Assert.True(detection.Switch.PerCamera);
        Assert.Equal(
            SettingCatalog.All.Select(info => info.Path).Where(path => path.StartsWith("detection.", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
            detection.Settings.Order(StringComparer.Ordinal));
        Assert.Equal(["detect"], detection.Models);
        Assert.DoesNotContain("server_analytics.plate", detection.EventKinds);
        Assert.Null(registry.OwnerOf(new Microsoft.AspNetCore.Http.PathString("/api/v1/cameras/gate/zones")));
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("api")]
    [InlineData("licence")]
    public void The_schema_refuses_a_manifest_without_a_field_it_requires(string field)
    {
        JsonObject manifest = Plates();
        manifest.Remove(field);

        using JsonDocument document = JsonDocument.Parse(manifest.ToJsonString());

        Assert.Contains(Schema.Check(document.RootElement), problem => problem.Contains($"$.{field} is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void The_schema_refuses_a_field_it_does_not_know_a_wrong_level_and_a_later_schema()
    {
        JsonObject manifest = Plates();
        manifest["schema"] = 3;
        manifest["extra"] = true;
        manifest["permissions"]![0]!["level"] = "root";

        using JsonDocument document = JsonDocument.Parse(manifest.ToJsonString());
        IReadOnlyList<string> problems = Schema.Check(document.RootElement);

        Assert.Contains(problems, problem => problem.StartsWith("$.schema", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.StartsWith("$.extra", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.StartsWith("$.permissions[0].level", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pattern_takes_no_line_feed_after_the_text()
    {
        JsonObject manifest = Plates();
        manifest["id"] = "plates\n";
        manifest["api"]!["prefix"] = "/api/v1/plates\n";

        using JsonDocument document = JsonDocument.Parse(manifest.ToJsonString());
        IReadOnlyList<string> problems = Schema.Check(document.RootElement);

        Assert.Contains(problems, problem => problem.StartsWith("$.id must match", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.StartsWith("$.api.prefix must match", StringComparison.Ordinal));
    }

    [Fact]
    public void A_schema_with_a_keyword_the_check_does_not_read_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => new ManifestSchema("""{ "type": "object", "oneOf": [] }"""));
    }

    [Fact]
    public void The_plates_manifest_is_the_plans_contract()
    {
        ModuleManifest plates = PlatesManifest();

        Assert.Equal("Licence plates", plates.Name);
        Assert.Equal(SettingPaths.Plates, plates.Switch.Setting);
        Assert.True(plates.Switch.PerCamera);
        Assert.Equal([SettingPaths.Plates, SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight, SettingPaths.PlateFormats], plates.Settings);
        Assert.Equal("/api/v1/plates", plates.ApiPrefix);
        Assert.Equal(["plate_detect", "plate_ocr"], plates.Models);
        Assert.All(plates.Tables, table => Assert.True(table.Shared));
        Assert.False(plates.Budget.Measured);
        Assert.Equal(new ModulePermission("footage.read", "sensitive"), Assert.Single(plates.Permissions));
    }

    [Fact]
    public void A_module_is_on_when_one_camera_switches_it_on()
    {
        ModuleManifest plates = PlatesManifest();
        var off = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings>());
        var oneCamera = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings>
        {
            ["drive"] = BuiltInDefaults.Settings with { Plates = true },
        });

        Assert.False(ModuleState.IsOn(plates, off, ["gate", "drive"]));
        Assert.True(ModuleState.IsOn(plates, oneCamera, ["gate", "drive"]));
        Assert.Equal(["drive"], ModuleState.OnCameras(plates, oneCamera, ["gate", "drive"]));

        // On globally is on, cameras or none.
        var global = new View(BuiltInDefaults.Settings with { Plates = true }, new Dictionary<string, EffectiveSettings>());
        Assert.True(ModuleState.IsOn(plates, global, []));
    }

    [Fact]
    public void The_plates_settings_start_off_with_the_spikes_values_and_take_a_camera_override()
    {
        Assert.False(BuiltInDefaults.Settings.Plates);
        Assert.Equal(0.6, BuiltInDefaults.Settings.PlateMinConfidence);
        Assert.Equal(38, BuiltInDefaults.Settings.PlateMinHeight);
        foreach (string path in new[] { SettingPaths.Plates, SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight })
        {
            SettingInfo info = SettingCatalog.All.Single(info => info.Path == path);
            Assert.True(info.AllowedAt(SettingLayer.Global) && info.AllowedAt(SettingLayer.Camera), path);
            Assert.False(info.AllowedAt(SettingLayer.Mode), path);
        }

        IReadOnlyList<SettingProblem> refused = SettingsValidator.Validate(new SettingsLayer { PlateMinConfidence = 0.2, PlateMinHeight = 2 }, SettingLayer.Camera);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.PlateMinConfidence);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.PlateMinHeight);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { Plates = true, PlateMinConfidence = 0.8, PlateMinHeight = 30 }, SettingLayer.Camera));
    }

    [Fact]
    public void The_plate_formats_setting_defaults_to_the_formats_file_s_and_takes_ids_each_once()
    {
        // The core never reads the plates module's data: its default is kept equal to the file's own "on by default" here.
        Assert.Equal(
            Bullseye.Ai.Domain.Plates.PlateFormats.Builtin.Where(format => format.EnabledByDefault).Select(format => format.Id),
            BuiltInDefaults.Settings.PlateFormats);
        SettingInfo info = SettingCatalog.All.Single(info => info.Path == SettingPaths.PlateFormats);
        Assert.True(info.AllowedAt(SettingLayer.Global) && info.AllowedAt(SettingLayer.Camera));

        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PlateFormats = ["zz-car", "zy-trailer-2"] }, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PlateFormats = [] }, SettingLayer.Global));
        IReadOnlyList<SettingProblem> refused = SettingsValidator.Validate(new SettingsLayer { PlateFormats = ["zz-car", "ZZ-car", "zz-car", "zz", "zz-"] }, SettingLayer.Global);
        Assert.Equal(["plates.formats[1]", "plates.formats[2]", "plates.formats[3]", "plates.formats[4]"], refused.Select(problem => problem.Path));
        Assert.Contains("once", refused[1].Message, StringComparison.Ordinal);
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { PlateFormats = [.. Enumerable.Range(0, 33).Select(i => $"zz-car{i}")] }, SettingLayer.Global));
    }

    [Fact]
    public void The_plate_formats_an_admin_sets_reach_the_decoder_as_set()
    {
        // Not the default on purpose: a value the AI side could not read would fall back to the default and pass unseen.
        IReadOnlyList<Bullseye.Ai.Domain.Plates.PlateFormat> catalogue = Bullseye.Ai.Domain.Plates.PlateFormats.Parse("""
            {"version": 1, "formats": [
              {"id": "zz-car", "country": "ZZ", "kind": "car", "enabledByDefault": true, "layout": {"lines": 1, "aspect": 4, "regionBox": "none"},
               "sets": [{"name": "N", "characters": "123"}], "fold": [], "fields": [{"name": "main", "pattern": ["N"]}]},
              {"id": "zy-car", "country": "ZY", "kind": "car", "enabledByDefault": false, "layout": {"lines": 1, "aspect": 4, "regionBox": "none"},
               "sets": [{"name": "N", "characters": "123"}], "fold": [], "fields": [{"name": "main", "pattern": ["N"]}]}
            ]}
            """);
        string Sent(IReadOnlyList<string> formats) =>
            ModuleSettingValues.For(PlatesManifest(), BuiltInDefaults.Settings with { PlateFormats = formats })[SettingPaths.PlateFormats];

        Assert.Empty(Bullseye.Ai.Domain.Plates.PlateFormats.Enabled(catalogue, Sent([])));
        Assert.Equal(["zy-car", "zz-car"], Bullseye.Ai.Domain.Plates.PlateFormats.Enabled(catalogue, Sent(["zy-car", "zz-car"])).Select(format => format.Id));
    }

    [Fact]
    public void The_faces_manifest_is_the_plans_contract()
    {
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;

        Assert.Equal(SettingPaths.FaceRecognition, faces.Switch.Setting);
        Assert.True(faces.Switch.PerCamera);
        Assert.Equal([SettingPaths.FaceRecognition, SettingPaths.FaceMatchThreshold, SettingPaths.FaceMinSize, SettingPaths.FaceMiddleTier], faces.Settings);
        Assert.Equal("/api/v1/faces", faces.ApiPrefix);
        Assert.Equal(["face_detect", "face_embed", "face_quality", "reid"], faces.Models);
        Assert.Equal(["server_analytics.face"], faces.EventKinds);
        Assert.Equal(["person", "unknown_faces"], faces.SearchFilters);
        Assert.Contains(faces.Tables, table => table is { Database: "control", Table: "faces_samples", Shared: false });
        Assert.False(faces.Budget.Measured);
        Assert.Equal(new ModulePermission("footage.read", "sensitive"), Assert.Single(faces.Permissions));
        Assert.Empty(ModuleRegistry.Builtin().Failed);
    }

    [Fact]
    public void The_faces_module_is_off_on_a_new_box()
    {
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;
        var fresh = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings>());

        Assert.False(BuiltInDefaults.Settings.FaceRecognition);
        Assert.False(ModuleState.IsOn(faces, fresh, ["gate", "drive"]));
        Assert.Empty(ModuleState.OnCameras(faces, fresh, ["gate", "drive"]));
    }

    [Fact]
    public void A_newly_adopted_camera_has_face_recognition_off()
    {
        // Faces on for one camera: a camera adopted after it, with no layer of its own, resolves off.
        var globalLayer = new SettingsLayer();
        var drive = new SettingsLayer { FaceRecognition = true };
        EffectiveSettings adopted = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, new SettingsLayer(), null).Settings;
        EffectiveSettings onCamera = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, drive, null).Settings;

        Assert.False(adopted.FaceRecognition);
        Assert.True(onCamera.FaceRecognition);
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;
        var view = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings> { ["drive"] = onCamera, ["new"] = adopted });
        Assert.Equal(["drive"], ModuleState.OnCameras(faces, view, ["drive", "new"]));
    }

    [Fact]
    public void The_face_settings_start_at_their_starting_values_and_take_a_camera_override()
    {
        Assert.Equal(0.5, BuiltInDefaults.Settings.FaceMatchThreshold);
        Assert.Equal(80, BuiltInDefaults.Settings.FaceMinSize);
        Assert.Equal(MiddleTierMode.Auto, BuiltInDefaults.Settings.FaceMiddleTier);
        Assert.Equal(14, BuiltInDefaults.Settings.FaceEmbeddingDays);
        foreach (string path in new[] { SettingPaths.FaceMatchThreshold, SettingPaths.FaceMinSize, SettingPaths.FaceMiddleTier, SettingPaths.FaceEmbeddingDays })
        {
            SettingInfo info = SettingCatalog.All.Single(info => info.Path == path);
            Assert.True(info.AllowedAt(SettingLayer.Global) && info.AllowedAt(SettingLayer.Camera), path);
            Assert.False(info.AllowedAt(SettingLayer.Mode), path);
        }

        IReadOnlyList<SettingProblem> refused = SettingsValidator.Validate(
            new SettingsLayer { FaceMatchThreshold = 0.1, FaceMinSize = 8, FaceMiddleTier = (MiddleTierMode)9, FaceEmbeddingDays = -1 }, SettingLayer.Camera);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.FaceMatchThreshold);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.FaceMinSize);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.FaceMiddleTier);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.FaceEmbeddingDays);
        Assert.Empty(SettingsValidator.Validate(
            new SettingsLayer { FaceMatchThreshold = 0.6, FaceMinSize = 60, FaceMiddleTier = MiddleTierMode.Off, FaceEmbeddingDays = 0 }, SettingLayer.Camera));
    }

    [Fact]
    public void Prefixes_overlap_by_whole_segments_only()
    {
        Assert.True(ModuleManifestRules.Overlap("/api/v1/plates", "/api/v1/plates"));
        Assert.True(ModuleManifestRules.Overlap("/api/v1/plates", "/api/v1/plates/lists"));
        Assert.False(ModuleManifestRules.Overlap("/api/v1/plates", "/api/v1/platesx"));
    }

    private sealed class View(EffectiveSettings global, IReadOnlyDictionary<string, EffectiveSettings> cameras) : ISettingsView
    {
        public EffectiveSettings GlobalSettings() => global;

        public EffectiveSettings CameraSettings(string cameraId) => cameras.GetValueOrDefault(cameraId, global);
    }
}
