using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Control;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Modules extend Bullseye through the settings contribution point without breaking it or each other: a fake second module, demo,
/// lives in these tests only, beside plates.
/// </summary>
public class ModuleContributionTests
{
    private const string DemoSwitch = "analysis.demo";
    private const string DemoLevel = "demo.level";
    private const string DemoWorker = "demo.worker";

    /// <summary>The catalogue with demo's three settings added; nothing of demo is in the real one.</summary>
    private static readonly IReadOnlyList<SettingInfo> Catalogue =
    [
        .. SettingCatalog.All,
        new SettingInfo(DemoSwitch, SettingLevels.Global | SettingLevels.Camera, "on/off", "Demo's switch."),
        new SettingInfo(DemoLevel, SettingLevels.Global | SettingLevels.Camera, "percent", "Demo's level."),
        new SettingInfo(DemoWorker, SettingLevels.Global, "text", "Demo's worker, global only."),
    ];

    private static JsonObject Demo(int order = 100)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["id"] = "demo";
        manifest["name"] = "Demo";
        manifest["switch"]!["setting"] = DemoSwitch;
        manifest["settings"] = new JsonArray(DemoSwitch, DemoLevel, DemoWorker);
        manifest["api"]!["prefix"] = "/api/v1/demo";
        manifest["tables"] = new JsonArray();
        manifest.Remove("tier2");
        manifest.Remove("identities");
        manifest.Remove("userAccess");
        manifest["contributes"] = new JsonObject
        {
            ["settings"] = new JsonArray(Contribution("module", "Demo", order, DemoLevel, DemoWorker)),
        };
        return manifest;
    }

    private static JsonObject Contribution(string target, string title, int order, params string[] rows) => new()
    {
        ["target"] = target,
        ["title"] = title,
        ["order"] = order,
        ["rows"] = new JsonArray([.. rows.Select(row => (JsonNode)row)]),
    };

    private static ModuleRegistry Load(params (string Name, JsonObject Manifest)[] manifests) =>
        new([.. manifests.Select(entry => (entry.Name, entry.Manifest.ToJsonString()))], ManifestSchema.Builtin(), Catalogue,
            SettingsTargets.Builtin, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

    private static IReadOnlyList<string> ProblemsOf(JsonObject manifest)
    {
        ModuleRegistry registry = Load(("m.json", manifest));
        FailedModule failed = Assert.Single(registry.Failed);
        return failed.Problems;
    }

    [Fact]
    public void A_modules_identities_need_their_shared_tables_and_a_route_of_their_own()
    {
        // The lists API serves lists and reads itself, and deleting a module's data must reach its identities.
        Assert.Equal(new ModuleIdentities("plate", "plate_text", "vehicles"), ModuleRegistry.Builtin().Find("plates")!.Identities);
        JsonObject clash = Demo();
        clash["identities"] = new JsonObject { ["kind"] = "plate", ["member"] = "plate_text", ["route"] = "lists" };
        clash["tables"] = new JsonArray(Table("control", "identities", true), Table("control", "lists", true));

        IReadOnlyList<string> problems = ProblemsOf(clash);

        Assert.Contains(problems, problem => problem.Contains("cannot be served at lists", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("not the shared control table identity_members", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("not the shared control table list_cooldowns", StringComparison.Ordinal));
    }

    [Fact]
    public void Plates_contributes_its_tuning_to_its_tab_and_a_cameras_own_values_to_the_detection_group()
    {
        ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;

        Assert.Equal(2, plates.Schema);
        Assert.Equal(["module", "camera.detection"], plates.Contributes.Settings.Select(contribution => contribution.Target));
        Assert.Equal([SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight, SettingPaths.PlateFormats, SettingPaths.PlateOwnFormats], plates.Contributes.Settings[0].Rows);
        Assert.Equal([SettingPaths.Plates, SettingPaths.PlateMinConfidence, SettingPaths.PlateMinHeight, SettingPaths.PlateFormats], plates.Contributes.Settings[1].Rows);
        Assert.Empty(ModuleRegistry.Builtin().Failed);
    }

    [Fact]
    public void Faces_and_plates_declare_the_group_their_lists_filters_sit_in()
    {
        Dictionary<string, string?> groups = ModuleRegistry.BuiltinTexts().ToDictionary(text => text.Name,
            text => JsonNode.Parse(text.Json)!["contributes"]?["filterGroup"]?.ToJsonString(), StringComparer.Ordinal);

        Assert.Equal("""{"label":"Face lists","order":210,"route":"/faces/lists"}""", groups["faces.json"]);
        Assert.Equal("""{"label":"Plate lists","order":220,"route":"/plates/lists"}""", groups["plates.json"]);
        Assert.Empty(ModuleRegistry.Builtin().Failed);
    }

    [Fact]
    public void A_module_with_lists_and_no_filter_group_is_turned_off()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["contributes"]!.AsObject().Remove("filterGroup");

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains("contributes the filter condition list_match but declares no filterGroup", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("system")]
    [InlineData("mine")]
    [InlineData("shared")]
    [InlineData("other")]
    public void A_module_cannot_take_a_group_of_the_cores_by_its_id(string id)
    {
        JsonObject manifest = Demo();
        manifest["id"] = id;
        manifest["contributes"]!["filterGroup"] = new JsonObject { ["label"] = "Demo lists", ["order"] = 230, ["route"] = "/demo/lists" };

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains($"declares a filterGroup, but {id} is one of Bullseye's own groups", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Demo lists", 201, true)]
    [InlineData("Demo lists", 299, true)]
    [InlineData("Demo lists", 200, false)]
    [InlineData("Demo lists", 300, false)]
    [InlineData("", 230, false)]
    [InlineData("A label that is longer than the sixty-four characters that it may have", 230, false)]
    public void A_filter_group_has_a_label_and_a_place_between_Shared_and_Other_peoples(string label, int order, bool passes)
    {
        JsonObject manifest = Demo();
        manifest["contributes"]!["filterGroup"] = new JsonObject { ["label"] = label, ["order"] = order, ["route"] = "/demo/lists" };

        Assert.Equal(passes, Load(("m.json", manifest)).Failed.Count == 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("demo/lists")]
    [InlineData("https://example.com/")]
    public void A_filter_group_says_which_page_its_lists_are_on(string? route)
    {
        JsonObject manifest = Demo();
        var group = new JsonObject { ["label"] = "Demo lists", ["order"] = 230 };
        if (route is not null)
        {
            group["route"] = route;
        }

        manifest["contributes"]!["filterGroup"] = group;

        Assert.Single(Load(("m.json", manifest)).Failed);
    }

    [Fact]
    public void A_filter_group_names_no_module_but_its_own()
    {
        JsonObject manifest = Demo();
        manifest["contributes"]!["filterGroup"] = new JsonObject { ["id"] = "plates", ["label"] = "Demo lists", ["order"] = 230, ["route"] = "/demo/lists" };

        Assert.Single(Load(("m.json", manifest)).Failed);
    }

    [Fact]
    public void Faces_and_plates_declare_what_they_know_by_name()
    {
        Dictionary<string, string?> known = ModuleRegistry.BuiltinTexts().ToDictionary(text => text.Name,
            text => JsonNode.Parse(text.Json)!["contributes"]?["byName"]?.ToJsonString(), StringComparer.Ordinal);

        Assert.Equal("""{"label":"People","read":"identities","route":"/faces"}""", known["faces.json"]);
        Assert.Equal("""{"label":"Vehicles","read":"vehicles","route":"/plates/vehicles"}""", known["plates.json"]);
        Assert.Empty(ModuleRegistry.Builtin().Failed);
    }

    [Fact]
    public void A_module_that_names_known_things_says_what_they_are_called_and_where_they_are_read()
    {
        JsonObject silent = ModuleManifestTests.Plates();
        silent["contributes"]!.AsObject().Remove("byName");
        Assert.Contains(ProblemsOf(silent), problem => problem.Contains("contributes the filter condition identity_match but declares no byName", StringComparison.Ordinal));

        // One that says it without the condition would have a row that is never drawn.
        JsonObject idle = ModuleManifestTests.Plates();
        idle["contributes"]!["filterConditions"] = new JsonArray("list_match", "text_match");
        Assert.Contains(ProblemsOf(idle), problem => problem.Contains("declares byName but does not contribute the filter condition identity_match", StringComparison.Ordinal));

        // Its known things are the ones the core serves for it, when the core does.
        JsonObject elsewhere = ModuleManifestTests.Plates();
        elsewhere["contributes"]!["byName"]!["read"] = "cars";
        Assert.Contains(ProblemsOf(elsewhere), problem => problem.Contains("reads its known things at cars, but its identities are served at vehicles", StringComparison.Ordinal));
    }

    /// <summary>A module that names known things, as one that Bullseye's shared ingest reads for is; <paramref name="change"/> takes a part from it.</summary>
    private static JsonObject Naming(Action<JsonObject> change)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        change(manifest);
        return manifest;
    }

    [Fact]
    public void A_module_that_names_known_things_can_tell_of_one_or_does_not_pass()
    {
        // The shared ingest names a read by the text of the module's identities, on an event of our detector's: without any of the three no
        // filter by name could ever tell of it. The shared table alone is rows that nothing matches a read with.
        Assert.Contains(ProblemsOf(Naming(manifest => manifest.Remove("identities"))),
            problem => problem.Contains("contributes the filter condition identity_match but declares no identities", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(Naming(manifest => manifest["tier2"]!["text"] = false)),
            problem => problem.Contains("contributes the filter condition identity_match but reads no text", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(Naming(manifest =>
        {
            manifest["eventKinds"] = new JsonArray("system.plate");
            manifest["tier2"]!["event"] = "system.plate";
        })), problem => problem.Contains("contributes the filter condition identity_match but its reads make no server_analytics event", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(Naming(manifest =>
        {
            manifest["tier2"]!.AsObject().Remove("event");
            manifest["tier2"]!["enrichesObjectEvent"] = true;
        })), problem => problem.Contains("contributes the filter condition identity_match but its reads make no server_analytics event", StringComparison.Ordinal));
    }

    [Fact]
    public void A_module_with_an_ingest_of_its_own_needs_no_text_but_a_table_of_whom_it_knows_and_an_event()
    {
        JsonObject Own(Action<JsonObject> change) => Naming(manifest =>
        {
            manifest.Remove("identities");
            manifest["contributes"]!["filterConditions"] = new JsonArray("list_match", "identity_match");
            manifest["tier2"]!["text"] = false;
            manifest["tier2"]!["ownIngest"] = true;
            change(manifest);
        });

        Assert.Empty(Load(("m.json", Own(_ => { }))).Failed);
        Assert.Contains(ProblemsOf(Own(manifest => manifest["tables"] = new JsonArray([.. manifest["tables"]!.AsArray().Where(table => (string?)table!["table"] != "identities").Select(table => table!.DeepClone())]))),
            problem => problem.Contains("contributes the filter condition identity_match but declares no identities and no identities table", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(Own(manifest =>
        {
            manifest["eventKinds"] = new JsonArray("system.plate");
            manifest["tier2"]!["event"] = "system.plate";
        })), problem => problem.Contains("its reads make no server_analytics event", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_module_says_it_has_an_ingest_of_its_own_where_the_host_has_one()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        IReadOnlyList<Bullseye.Control.Host.Tier2.ITier2Results> results = host.Services.GetRequiredService<IReadOnlyList<Bullseye.Control.Host.Tier2.ITier2Results>>();

        Assert.Equal(results.Where(each => each is not Bullseye.Control.Host.Tier2.EnrichmentIngest).Select(each => each.ModuleId).Order(StringComparer.Ordinal),
            host.Services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2 is { OwnIngest: true }).Select(module => module.Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("label", "")]
    [InlineData("read", "/api/v1/plates/vehicles")]
    [InlineData("read", "lists/../reads")]
    [InlineData("route", "https://example.com/")]
    [InlineData("module", "plates")]
    public void What_a_module_knows_by_name_is_a_label_a_route_of_its_api_and_a_page(string field, string value)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["contributes"]!["byName"]![field] = value;

        Assert.Single(Load(("m.json", manifest)).Failed);
    }

    [Fact]
    public void A_filter_group_alone_comes_with_schema_2()
    {
        JsonObject manifest = Demo();
        manifest["schema"] = 1;
        manifest["contributes"] = new JsonObject { ["settings"] = new JsonArray(), ["filterGroup"] = new JsonObject { ["label"] = "Demo lists", ["order"] = 230, ["route"] = "/demo/lists" } };

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains("which come with manifest schema 2", StringComparison.Ordinal));
    }

    [Fact]
    public void A_contribution_to_a_target_that_is_not_in_the_shared_list_turns_the_module_off()
    {
        JsonObject manifest = Demo();
        manifest["contributes"]!["settings"]!.AsArray().Add(Contribution("intelligence.nowhere", "Demo", 1, DemoLevel));

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains("intelligence.nowhere, which is not a settings target", StringComparison.Ordinal));
    }

    [Fact]
    public void A_module_tab_is_a_target_and_the_retired_intelligence_page_is_not()
    {
        // Module settings tabs: a module's tuning is on its own tab of Intelligence; the page target it had is gone.
        JsonObject tab = Demo();
        JsonObject page = Demo();
        page["contributes"]!["settings"] = new JsonArray(Contribution("intelligence", "Demo", 1, DemoLevel));

        Assert.Empty(Load(("m.json", tab)).Failed);
        Assert.Contains(ProblemsOf(page), problem => problem.Contains("intelligence, which is not a settings target", StringComparison.Ordinal));
    }

    [Fact]
    public void A_module_cannot_contribute_another_modules_rows_or_a_core_setting()
    {
        JsonObject others = Demo();
        others["contributes"]!["settings"] = new JsonArray(Contribution("module", "Demo", 1, SettingPaths.PlateMinHeight));
        JsonObject core = Demo();
        core["contributes"]!["settings"] = new JsonArray(Contribution("general", "Demo", 1, SettingPaths.DetectionModel));

        Assert.Contains(ProblemsOf(others), problem => problem.Contains($"{SettingPaths.PlateMinHeight} to module, which is not one of its own settings", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(core), problem => problem.Contains($"{SettingPaths.DetectionModel} to general, which is not one of its own settings", StringComparison.Ordinal));
    }

    [Fact]
    public void A_modules_settings_are_its_own_namespace_so_it_cannot_own_a_core_setting()
    {
        JsonObject manifest = Demo();
        manifest["settings"]!.AsArray().Add(SettingPaths.DetectionModel);

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains($"{SettingPaths.DetectionModel}, which is outside its namespace demo.*", StringComparison.Ordinal));
    }

    [Fact]
    public void A_setting_the_catalogue_grants_one_module_outside_its_namespace_is_still_outside_anothers()
    {
        JsonObject manifest = Demo();
        manifest["settings"]!.AsArray().Add(SettingPaths.FaceEmbeddingDays);

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains($"{SettingPaths.FaceEmbeddingDays}, which is outside its namespace demo.*", StringComparison.Ordinal));
    }

    [Fact]
    public void The_global_switch_is_never_a_contributed_row_but_a_cameras_own_value_may_be()
    {
        JsonObject page = Demo();
        page["contributes"]!["settings"] = new JsonArray(Contribution("module", "Demo", 1, DemoSwitch));
        JsonObject camera = Demo();
        camera["contributes"]!["settings"] = new JsonArray(Contribution("camera.detection", "Demo", 1, DemoSwitch, DemoLevel));

        Assert.Contains(ProblemsOf(page), problem => problem.Contains($"its switch {DemoSwitch} to module", StringComparison.Ordinal));
        Assert.Empty(Load(("m.json", camera)).Failed);
    }

    [Fact]
    public void A_row_goes_only_where_the_catalogue_allows_its_layer()
    {
        JsonObject manifest = Demo();
        manifest["contributes"]!["settings"] = new JsonArray(Contribution("camera.detection", "Demo", 1, DemoWorker));

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains($"{DemoWorker} to camera.detection, but it may not be set at the camera layer", StringComparison.Ordinal));
    }

    [Fact]
    public void Contributions_come_with_schema_2()
    {
        JsonObject manifest = Demo();
        manifest["schema"] = 1;

        Assert.Contains(ProblemsOf(manifest), problem => problem.Contains("contributes settings, which come with manifest schema 2", StringComparison.Ordinal));
    }

    [Fact]
    public void A_broken_manifest_turns_off_only_its_own_module_and_is_listed_as_failed()
    {
        JsonObject broken = Demo();
        broken["contributes"]!["settings"] = new JsonArray(Contribution("nowhere", "Demo", 1, DemoLevel));

        ModuleRegistry registry = Load(("a-demo.json", broken), ("b-garbled.json", new JsonObject { ["id"] = "garbled" }), ("plates.json", ModuleManifestTests.Plates()));

        Assert.Equal(["plates"], registry.All.Select(module => module.Id));
        Assert.Equal(["demo", "garbled"], registry.Failed.Select(module => module.Id));
        Assert.True(registry.IsFailed(registry.OwnerOf("/api/v1/demo/anything")!));
        Assert.Null(registry.OwnerOf("/api/v1/garbled"));

        IReadOnlyList<ModuleModel> listed = ModulesApi.Build(registry, DefaultSettingsView(), ["gate"], _ => true);
        Assert.Equal(["plates", "demo", "garbled"], listed.Select(module => module.Id));
        Assert.Equal(["off", "failed", "failed"], listed.Select(module => module.State));
        Assert.All(listed.Skip(1), module => Assert.False(module.On));
        Assert.All(listed.Skip(1), module => Assert.NotEmpty(module.Problems));
        Assert.Empty(listed[0].Problems);
    }

    [Fact]
    public void A_manifest_that_is_not_even_json_is_listed_by_its_file_name()
    {
        ModuleRegistry registry = new([("broken.json", "{ not json"), ("plates.json", ModuleManifestTests.Plates().ToJsonString())], ManifestSchema.Builtin());

        Assert.Equal(["plates"], registry.All.Select(module => module.Id));
        FailedModule failed = Assert.Single(registry.Failed);
        Assert.Equal("broken", failed.Id);
        Assert.Null(failed.Manifest);
    }

    [Fact]
    public void Of_two_modules_claiming_one_thing_the_later_one_is_turned_off_and_the_first_keeps_running()
    {
        JsonObject copy = Demo();
        copy["id"] = "copy";
        copy["api"]!["prefix"] = "/api/v1/copy";

        ModuleRegistry registry = Load(("a.json", Demo()), ("b.json", copy));

        Assert.Equal(["demo"], registry.All.Select(module => module.Id));
        FailedModule failed = Assert.Single(registry.Failed);
        Assert.Contains(failed.Problems, problem => problem.Contains($"The setting {DemoSwitch} is claimed by more than one module: demo, copy", StringComparison.Ordinal));
        Assert.True(failed.Clashed);
    }

    private static JsonObject Table(string database, string table, bool shared) =>
        new() { ["database"] = database, ["table"] = table, ["shared"] = shared };

    [Fact]
    public void A_module_cannot_own_a_core_table_or_another_modules_or_share_one_without_a_module_column()
    {
        JsonObject core = Demo();
        core["tables"] = new JsonArray(Table("control", "cameras", false));
        JsonObject foreign = Demo();
        foreign["tables"] = new JsonArray(Table("logs", "plates_reads", false));
        JsonObject sharedCore = Demo();
        sharedCore["tables"] = new JsonArray(Table("control", "cameras", true));

        Assert.Contains(ProblemsOf(core), problem => problem.Contains("owns the table control.cameras; a module's own table is named demo_", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(foreign), problem => problem.Contains("owns the table logs.plates_reads", StringComparison.Ordinal));
        Assert.Contains(ProblemsOf(sharedCore), problem => problem.Contains("shares the table control.cameras, which is not a core table with a module column", StringComparison.Ordinal));

        // The module fails alone: plates beside it starts.
        Assert.Equal(["plates"], Load(("a.json", core), ("plates.json", ModuleManifestTests.Plates())).All.Select(module => module.Id));
    }

    [Fact]
    public void An_own_table_has_one_owner_and_the_later_claim_fails()
    {
        JsonObject first = Demo();
        first["tables"] = new JsonArray(Table("logs", "demo_reads", false));
        JsonObject second = Demo();
        second["id"] = "demo_two";
        second["api"]!["prefix"] = "/api/v1/demo-two";
        second["switch"]!["setting"] = SettingPaths.FaceRecognition;
        second["settings"] = new JsonArray(SettingPaths.FaceRecognition);
        second.Remove("contributes");
        second["tables"] = new JsonArray(Table("logs", "demo_reads", false));

        ModuleRegistry registry = Load(("a.json", first), ("b.json", second));

        Assert.Equal(["demo"], registry.All.Select(module => module.Id));
        Assert.Contains(Assert.Single(registry.Failed).Problems, problem => problem.Contains("The table logs.demo_reads is owned by more than one module: demo, demo_two", StringComparison.Ordinal));
    }

    [Fact]
    public void The_modules_list_never_has_one_id_twice_whichever_file_is_read_first()
    {
        JsonObject early = ModuleManifestTests.Plates();
        early["contributes"]!["settings"]![0]!["target"] = "nowhere";

        ModuleRegistry registry = Load(("a.json", early), ("plates.json", ModuleManifestTests.Plates()), ("plates2.json", ModuleManifestTests.Plates()));
        IReadOnlyList<ModuleModel> listed = ModulesApi.Build(registry, DefaultSettingsView(), ["gate"], _ => true);

        Assert.Equal(["plates"], registry.All.Select(module => module.Id));
        Assert.Equal(listed.Count, listed.Select(module => module.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["a", "plates2"], registry.Failed.Select(module => module.Id));
        Assert.All(registry.Failed, failed => Assert.True(failed.Clashed));
    }

    [Fact]
    public void Demo_coexists_with_plates_and_two_contributions_to_one_target_sit_side_by_side_by_order_then_id()
    {
        ModuleRegistry registry = Load(("demo.json", Demo(order: 100)), ("plates.json", ModuleManifestTests.Plates()));

        Assert.Empty(registry.Failed);
        Assert.Equal(["demo", "plates"], AdditivePoint.SettingsAt(registry.All, "module").Select(entry => entry.ModuleId));
        Assert.Equal(["plates"], AdditivePoint.SettingsAt(registry.All, "camera.detection").Select(entry => entry.ModuleId));

        // A lower order goes first whatever the id; neither overwrites the other.
        ModuleRegistry later = Load(("demo.json", Demo(order: 200)), ("plates.json", ModuleManifestTests.Plates()));
        Assert.Equal(["plates", "demo"], AdditivePoint.SettingsAt(later.All, "module").Select(entry => entry.ModuleId));
        Assert.Equal(2, AdditivePoint.SettingsAt(later.All, "module").Select(entry => entry.Item.Title).Distinct().Count());
    }

    [Fact]
    public void A_bad_delivery_step_turns_off_only_its_own_module()
    {
        JsonObject manifest = Demo();
        manifest["deliverySteps"] = JsonNode.Parse("""[{ "id": "quiet", "order": 100, "permission": "notifications.delivery" }]""");

        ModuleRegistry registry = Load(("demo.json", manifest), ("plates.json", ModuleManifestTests.Plates()));

        Assert.Equal(["plates"], registry.All.Select(module => module.Id));
        Assert.Contains(Assert.Single(registry.Failed).Problems, problem => problem.Contains("its delivery step quiet takes slot 100", StringComparison.Ordinal));
    }

    [Fact]
    public void Removing_demo_leaves_no_trace()
    {
        ModuleRegistry with = Load(("demo.json", Demo()), ("plates.json", ModuleManifestTests.Plates()));
        ModuleRegistry without = Load(("plates.json", ModuleManifestTests.Plates()));

        IReadOnlyList<ModuleModel> listed = ModulesApi.Build(without, DefaultSettingsView(), ["gate"], _ => true);
        Assert.Equal(2, with.All.Count);
        Assert.Equal(["plates"], listed.Select(module => module.Id));
        Assert.DoesNotContain(listed.SelectMany(module => module.Contributes.Settings).SelectMany(contribution => contribution.Rows), row => row.StartsWith("demo.", StringComparison.Ordinal));
        foreach (SettingsTarget target in SettingsTargets.Builtin)
        {
            Assert.DoesNotContain(AdditivePoint.SettingsAt(without.All, target.Id), entry => entry.ModuleId == "demo");
        }
    }

    [Fact]
    public void The_web_apps_copy_of_the_settings_targets_is_the_contracts_own()
    {
        string root = RepositoryRoot();
        // The same list, as JSON: the web app's formatter lays its copy out its own way.
        JsonNode? contract = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "src", "Bullseye.Contracts", "settings-targets.json")));
        JsonNode? web = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "web", "src", "modules", "settings-targets.json")));

        Assert.True(JsonNode.DeepEquals(contract, web), "web/src/modules/settings-targets.json differs from src/Bullseye.Contracts/settings-targets.json: copy it over.");
        Assert.Contains(SettingsTargets.Builtin, target => target is { Id: "module", Kind: SettingsTargetKind.ModuleTab });
        Assert.DoesNotContain(SettingsTargets.Builtin, target => target.Id == "intelligence");
        Assert.All(SettingsTargets.Builtin.Where(target => target.Kind == SettingsTargetKind.CameraGroup), target => Assert.Equal(SettingLayer.Camera, target.Layer));
    }

    [Fact]
    public void The_web_apps_copy_of_each_manifest_is_the_hosts_own()
    {
        foreach ((string name, string json) in ModuleRegistry.BuiltinTexts())
        {
            string id = Path.GetFileNameWithoutExtension(name);
            string copy = Path.Combine(RepositoryRoot(), "web", "src", "modules", id, "manifest.json");

            Assert.True(File.Exists(copy), $"web/src/modules/{id}/manifest.json is missing: copy {name} there.");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(File.ReadAllText(copy))), $"web/src/modules/{id}/manifest.json differs from {name}: copy it over.");
        }
    }

    [Fact]
    public void Every_web_manifest_is_a_copy_of_a_hosts_manifest()
    {
        string[] hosts = [.. ModuleRegistry.BuiltinTexts().Select(text => Path.GetFileNameWithoutExtension(text.Name))];
        string[] copies =
        [
            .. Directory.EnumerateDirectories(Path.Combine(RepositoryRoot(), "web", "src", "modules"))
                .Where(folder => File.Exists(Path.Combine(folder, "manifest.json")))
                .Select(Path.GetFileName)
                .OfType<string>(),
        ];

        Assert.Contains("plates", copies);
        Assert.Contains("faces", copies);
        Assert.Empty(copies.Except(hosts, StringComparer.Ordinal));
    }

    private static string RepositoryRoot() => Contracts.SolutionFiles.Root;

    /// <summary>Every setting at its default: every module off.</summary>
    private static StoredSettingsView DefaultSettingsView() =>
        new(new StoredSettings(SettingsLayer.Empty, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()));
}
