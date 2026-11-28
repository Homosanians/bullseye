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
        Assert.Equal([SettingPaths.Plates, SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight, SettingPaths.PlateFormats, SettingPaths.PlateOwnFormats], plates.Settings);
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
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { PlateFormats = [.. Enumerable.Range(0, SettingLimits.MaxPlateFormats + 1).Select(i => $"zz-car{i}")] }, SettingLayer.Global));
    }

    [Fact]
    public void The_plate_formats_an_admin_sets_reach_the_decoder_as_set()
    {
        // Not the default on purpose: a value the AI side could not read would fall back to the default and pass unseen.
        IReadOnlyList<Bullseye.Ai.Domain.Plates.PlateFormat> catalogue = Bullseye.Ai.Domain.Plates.PlateFormats.Parse("""
            {"version": 2, "formats": [
              {"id": "zz-car", "country": "ZZ", "kind": "car", "script": "latin", "source": "invented", "enabledByDefault": true, "layout": {"lines": 1, "aspect": 4, "regionBox": "none"},
               "sets": [{"name": "N", "characters": "123"}], "fold": [], "fields": [{"name": "main", "pattern": ["N"]}]},
              {"id": "zy-car", "country": "ZY", "kind": "car", "script": "latin", "source": "invented", "enabledByDefault": false, "layout": {"lines": 1, "aspect": 4, "regionBox": "none"},
               "sets": [{"name": "N", "characters": "123"}], "fold": [], "fields": [{"name": "main", "pattern": ["N"]}]}
            ]}
            """);
        string Sent(IReadOnlyList<string> formats) =>
            ModuleSettingValues.For(PlatesManifest(), BuiltInDefaults.Settings with { PlateFormats = formats })[SettingPaths.PlateFormats];

        Assert.Empty(Bullseye.Ai.Domain.Plates.PlateFormats.Enabled(catalogue, Sent([])));
        Assert.Equal(["zy-car", "zz-car"], Bullseye.Ai.Domain.Plates.PlateFormats.Enabled(catalogue, Sent(["zy-car", "zz-car"])).Select(format => format.Id));
    }

    [Fact]
    public void The_own_formats_an_admin_defines_reach_the_decoder_as_defined()
    {
        // Through the codec as the API takes them, the effective settings, and the job's settings, to the AI side's compiler.
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Parse("""
            {"plates.own_formats": [{"id": "own-depot", "name": "Depot", "script": "cyrillic", "mask": "W 99", "region": "99?",
                                     "sets": [{"name": "W", "characters": "ав"}]}],
             "plates.formats": ["own-depot"]}
            """, problems);
        Assert.Empty(problems);
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        EffectiveSettings settings = BuiltInDefaults.Settings with { PlateOwnFormats = layer.PlateOwnFormats!, PlateFormats = layer.PlateFormats! };
        IReadOnlyDictionary<string, string> sent = ModuleSettingValues.For(PlatesManifest(), settings);

        IReadOnlyList<Bullseye.Ai.Domain.Plates.PlateFormat> enabled = Bullseye.Ai.Domain.Plates.PlateTier2Family.Enabled(Bullseye.Ai.Domain.Plates.PlateFormats.Builtin, sent);

        Bullseye.Ai.Domain.Plates.PlateFormat own = Assert.Single(enabled);
        Assert.Equal(("own-depot", "Depot", "cyrillic"), (own.Id, own.Name, own.Script));
        Assert.Equal(["AB", "0123456789", "0123456789", "0123456789"], own.Templates[0]);
        Assert.True(own.Fits("A123"));
        Assert.True(own.Fits("B1234"));
        Assert.False(own.Fits("AB012"));
    }

    [Theory]
    [InlineData("""{"id": "zz-car"}""", "plates.own_formats[0].id")]
    [InlineData("""{"id": "own-b"}""", "plates.own_formats[1].id")]
    [InlineData("""{"name": " "}""", "plates.own_formats[0].name")]
    [InlineData("""{"name": "depot"}""", "plates.own_formats[1].name")]
    [InlineData("""{"country": "zz"}""", "plates.own_formats[0].country")]
    [InlineData("""{"script": "runic"}""", "plates.own_formats[0].script")]
    [InlineData("""{"sets": []}""", "plates.own_formats[0].sets")]
    [InlineData("""{"sets": [{"name": "w", "characters": "Q"}]}""", "plates.own_formats[0].sets[0].name")]
    [InlineData("""{"sets": [{"name": "W", "characters": "Q_"}]}""", "plates.own_formats[0].sets[0].characters")]
    [InlineData("""{"mask": "V9"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"mask": "?W9"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"mask": "W?"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"mask": "W_9"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"mask": "W999999999", "region": "9"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"mask": "W9?9?9?", "region": "99?9?"}""", "plates.own_formats[0].mask")]
    [InlineData("""{"region": "X"}""", "plates.own_formats[0].region")]
    public void An_own_format_that_cannot_be_decoded_is_refused_where_it_is_wrong(string change, string path)
    {
        // Two invented formats; the change is made to the first, whose name the second takes for a "taken" case.
        JsonObject first = JsonNode.Parse("""{"id": "own-a", "name": "Depot", "script": "latin", "mask": "W 99", "sets": [{"name": "W", "characters": "QWZ"}]}""")!.AsObject();
        JsonObject second = JsonNode.Parse("""{"id": "own-b", "name": "Yard", "script": "cyrillic", "mask": "9 W", "sets": [{"name": "W", "characters": "ж"}]}""")!.AsObject();
        JsonObject target = path.Contains("[1]", StringComparison.Ordinal) ? second : first;
        foreach ((string key, JsonNode? value) in JsonNode.Parse(change)!.AsObject())
        {
            target[key] = key == "id" && path.Contains("[1]", StringComparison.Ordinal) ? "own-a" : key == "name" && path.Contains("[1]", StringComparison.Ordinal) ? "depot" : value?.DeepClone();
        }

        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Parse($$"""{"plates.own_formats": [{{first.ToJsonString()}}, {{second.ToJsonString()}}]}""", problems);
        Assert.Empty(problems);

        // The first problem is where it is wrong; a mask naming a set the change took away is refused too.
        Assert.Equal(path, SettingsValidator.Validate(layer, SettingLayer.Global)[0].Path);
    }

    [Fact]
    public void Own_formats_are_global_and_a_letter_the_reader_cannot_give_is_kept()
    {
        var own = new OwnPlateFormat("own-a", "Yard", null, "cyrillic", "W9", null, [new OwnPlateSet("W", "ж")]);

        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PlateOwnFormats = [own] }, SettingLayer.Global));
        Assert.NotEmpty(SettingsValidator.Validate(new SettingsLayer { PlateOwnFormats = [own] }, SettingLayer.Camera));
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { PlateOwnFormats = [.. Enumerable.Range(0, 17).Select(i => own with { Id = $"own-{i}", Name = $"N{i}" })] }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PlateFormats = ["own-a", "zz-car"] }, SettingLayer.Camera));
    }

    [Fact]
    public void Plates_declares_static_places_and_its_tables()
    {
        ModuleManifest plates = PlatesManifest();

        Assert.True(plates.Tier2!.StaticPlaces);
        Assert.Contains(plates.Tables, table => table is { Database: "control", Table: "tier2_static_places", Shared: true });
        Assert.Contains(plates.Tables, table => table is { Database: "control", Table: "tier2_static_sightings", Shared: true });

        // A module that does not declare it learns no places.
        Assert.False(ModuleRegistry.Builtin().Find("faces")!.Tier2!.StaticPlaces);
    }

    [Fact]
    public void The_faces_manifest_is_the_plans_contract()
    {
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;

        Assert.Equal(SettingPaths.FaceRecognition, faces.Switch.Setting);
        Assert.True(faces.Switch.PerCamera);
        Assert.Equal([SettingPaths.FaceRecognition, SettingPaths.FaceMatchThreshold, SettingPaths.FaceMinSize, SettingPaths.FaceMiddleTier, SettingPaths.FaceEmbeddingDays,
            SettingPaths.FaceListCooldown, SettingPaths.FaceHighMargin], faces.Settings);
        Assert.Contains(faces.Tables, table => table is { Database: "control", Table: "faces_calibrations", Shared: false });
        Assert.Equal("/api/v1/faces", faces.ApiPrefix);
        Assert.Equal(["face_detect", "face_embed", "reid"], faces.Models);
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
    public void A_newly_adopted_camera_takes_face_recognition_from_the_global_setting_when_off()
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
    public void A_newly_adopted_camera_takes_face_recognition_from_the_global_setting_when_on()
    {
        // Faces on for all cameras: a camera adopted after it, with no layer of its own, inherits on.
        var globalLayer = new SettingsLayer { FaceRecognition = true };
        EffectiveSettings global = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, null, null).Settings;
        EffectiveSettings adopted = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, new SettingsLayer(), null).Settings;

        Assert.True(adopted.FaceRecognition);
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;
        var view = new View(global, new Dictionary<string, EffectiveSettings> { ["new"] = adopted });
        Assert.Equal(["new"], ModuleState.OnCameras(faces, view, ["new"]));
    }

    [Fact]
    public void The_face_settings_start_at_their_starting_values_and_take_a_camera_override()
    {
        Assert.Equal(0.28, BuiltInDefaults.Settings.FaceMatchThreshold);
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

    private static ModuleManifest SmartSearchManifest() => ModuleRegistry.Builtin().Find("smart_search")!;

    private static JsonObject SmartSearch() =>
        JsonNode.Parse(ModuleRegistry.BuiltinTexts().Single(text => text.Name == "smart_search.json").Json)!.AsObject();

    [Fact]
    public void The_smart_search_manifest_is_the_plans_contract()
    {
        ModuleRegistry registry = ModuleRegistry.Builtin();
        ModuleManifest smart = SmartSearchManifest();

        Assert.Empty(registry.Failed);
        Assert.Equal("Smart search", smart.Name);
        Assert.Equal(SettingPaths.SmartSearch, smart.Switch.Setting);
        Assert.True(smart.Switch.PerCamera);
        Assert.Equal(
            [SettingPaths.SmartSearch, SettingPaths.SmartSearchSceneInterval, SettingPaths.SmartSearchSceneEventGap, SettingPaths.SmartSearchSceneChange,
                SettingPaths.SmartSearchMinConfidence, SettingPaths.SmartSearchVectorDays, SettingPaths.SmartSearchModel],
            smart.Settings);
        Assert.Equal("/api/v1/smart-search", smart.ApiPrefix);
        Assert.Equal(["image_embed", "text_embed"], smart.Models);
        // Its results enrich the object's own event: it makes none, and the one it used to make is retired.
        Assert.Empty(smart.EventKinds);
        Assert.Equal(["server_analytics.appearance"], smart.RetiredEventKinds);
        Assert.True(smart.Tier2!.EnrichesObjectEvent);
        Assert.Equal(["attribute", "describes"], smart.SearchFilters);
        // The two condition kinds, contributed since the core has them (Task 9).
        Assert.Equal(["attribute", "describes"], smart.Contributes.FilterConditions);
        ModuleTier2 tier2 = smart.Tier2!;
        Assert.Equal(("appearance", (string?)null, SettingPaths.SmartSearchMinConfidence, false, 3, 0), (tier2.Kind, tier2.Event, tier2.MinConfidence, tier2.Text, tier2.Moments, tier2.CropCapMiB));
        Assert.Equal(["person", "vehicle"], tier2.Labels);
        Assert.Equal(new ModuleScenes(SettingPaths.SmartSearchSceneInterval, SettingPaths.SmartSearchSceneEventGap, SettingPaths.SmartSearchSceneChange), smart.Scenes);
        Assert.Contains(smart.Tables, table => table is { Database: "logs", Table: "smart_search_scenes", Shared: false });
        Assert.Contains(smart.Tables, table => table is { Database: "logs", Table: "smart_search_text_vectors", Shared: false });
        Assert.Equal(["object_jobs", "scene_jobs", "scenes_extended", "query_ms", "index_rows", "text_encodes"], smart.Metrics.Select(metric => metric.Id));
        Assert.Equal("smart_search", smart.UserAccess!.Feature);
        Assert.False(smart.Budget.Measured);
        Assert.Equal(new ModulePermission("footage.read", "sensitive"), Assert.Single(smart.Permissions));
    }

    [Fact]
    public void A_scenes_path_not_among_the_modules_settings_is_refused()
    {
        ModuleManifest smart = SmartSearchManifest();
        ModuleManifest wrong = smart with { Scenes = smart.Scenes! with { EventGap = "smart_search.elsewhere" } };
        ModuleManifest schemaOne = smart with { Schema = 1 };

        IReadOnlyList<string> problems = ModuleManifestRules.Own(wrong, SettingCatalog.All.ToDictionary(info => info.Path, StringComparer.Ordinal), Targets());

        Assert.Contains(problems, problem => problem.Contains("smart_search.elsewhere", StringComparison.Ordinal) && problem.Contains("scene", StringComparison.Ordinal));
        Assert.Contains(ModuleScenesRules.Problems(schemaOne), problem => problem.Contains("schema 2", StringComparison.Ordinal));
        Assert.Empty(ModuleScenesRules.Problems(smart));
    }

    [Fact]
    public void A_manifest_without_scenes_still_validates()
    {
        JsonObject manifest = SmartSearch();
        manifest.Remove("scenes");
        using JsonDocument without = JsonDocument.Parse(manifest.ToJsonString());

        Assert.Empty(Schema.Check(without.RootElement));
        Assert.Null(PlatesManifest().Scenes);
        Assert.Empty(ModuleScenesRules.Problems(PlatesManifest()));

        // The schema states the field's shape: the interval and the gap, the picture change optional, nothing else.
        manifest["scenes"] = new JsonObject { ["interval"] = "smart_search.scene_interval", ["extra"] = "smart_search.vector_days" };
        using JsonDocument wrong = JsonDocument.Parse(manifest.ToJsonString());
        IReadOnlyList<string> problems = Schema.Check(wrong.RootElement);
        Assert.Contains(problems, problem => problem.StartsWith("$.scenes.eventGap is missing", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.StartsWith("$.scenes.extra", StringComparison.Ordinal));
    }

    [Fact]
    public void The_smart_search_module_is_off_on_a_new_box()
    {
        ModuleManifest smart = SmartSearchManifest();
        var fresh = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings>());

        Assert.False(BuiltInDefaults.Settings.SmartSearch);
        Assert.False(ModuleState.IsOn(smart, fresh, ["gate", "drive"]));
        Assert.Empty(ModuleState.OnCameras(smart, fresh, ["gate", "drive"]));
    }

    [Fact]
    public void A_newly_adopted_camera_has_smart_search_off()
    {
        var globalLayer = new SettingsLayer();
        EffectiveSettings adopted = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, new SettingsLayer(), null).Settings;
        EffectiveSettings onCamera = SettingsResolver.Resolve(BuiltInDefaults.Settings, globalLayer, new SettingsLayer { SmartSearch = true }, null).Settings;

        Assert.False(adopted.SmartSearch);
        Assert.True(onCamera.SmartSearch);
        var view = new View(BuiltInDefaults.Settings, new Dictionary<string, EffectiveSettings> { ["drive"] = onCamera, ["new"] = adopted });
        Assert.Equal(["drive"], ModuleState.OnCameras(SmartSearchManifest(), view, ["drive", "new"]));
    }

    [Fact]
    public void The_smart_search_settings_start_at_the_plans_values_and_take_a_camera_override()
    {
        Assert.Equal(TimeSpan.FromSeconds(300), BuiltInDefaults.Settings.SmartSearchSceneInterval);
        Assert.Equal(TimeSpan.FromSeconds(30), BuiltInDefaults.Settings.SmartSearchSceneEventGap);
        Assert.Equal(8, BuiltInDefaults.Settings.SmartSearchSceneChange);
        Assert.Equal(0.5, BuiltInDefaults.Settings.SmartSearchMinConfidence);
        Assert.Equal(0, BuiltInDefaults.Settings.SmartSearchVectorDays);
        // The model choice is the one global-only setting (2026-11-16): one image model serves every camera.
        foreach (string path in SmartSearchManifest().Settings.Where(path => path != SettingPaths.SmartSearchModel))
        {
            SettingInfo info = SettingCatalog.All.Single(info => info.Path == path);
            Assert.True(info.AllowedAt(SettingLayer.Global) && info.AllowedAt(SettingLayer.Camera), path);
            Assert.False(info.AllowedAt(SettingLayer.Mode), path);
        }

        IReadOnlyList<SettingProblem> refused = SettingsValidator.Validate(
            new SettingsLayer { SmartSearchSceneEventGap = TimeSpan.FromSeconds(601), SmartSearchSceneChange = 256, SmartSearchMinConfidence = 0.1, SmartSearchVectorDays = 3651 },
            SettingLayer.Camera);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.SmartSearchSceneEventGap);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.SmartSearchSceneChange);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.SmartSearchMinConfidence);
        Assert.Contains(refused, problem => problem.Path == SettingPaths.SmartSearchVectorDays);
        Assert.Empty(SettingsValidator.Validate(
            new SettingsLayer { SmartSearchSceneEventGap = TimeSpan.Zero, SmartSearchSceneChange = 0, SmartSearchMinConfidence = 0.9, SmartSearchVectorDays = 0 },
            SettingLayer.Camera));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(30, false)]
    [InlineData(59, false)]
    [InlineData(60, true)]
    [InlineData(3600, true)]
    [InlineData(3601, false)]
    [InlineData(-1, false)]
    public void Scene_interval_out_of_range_is_refused(int seconds, bool taken)
    {
        // 0 is no interval scenes; otherwise 60 to 3600 seconds.
        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(
            new SettingsLayer { SmartSearchSceneInterval = TimeSpan.FromSeconds(seconds) }, SettingLayer.Camera);

        Assert.Equal(taken, !problems.Any(problem => problem.Path == SettingPaths.SmartSearchSceneInterval));
    }

    private static Dictionary<string, SettingsTarget> Targets() =>
        SettingsTargets.Builtin.ToDictionary(target => target.Id, StringComparer.Ordinal);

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
