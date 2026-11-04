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
        manifest["schema"] = 2;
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
        Assert.Equal([SettingPaths.Plates, SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight], plates.Settings);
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
        Assert.Equal(0.9, BuiltInDefaults.Settings.PlateMinConfidence);
        Assert.Equal(24, BuiltInDefaults.Settings.PlateMinHeight);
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
