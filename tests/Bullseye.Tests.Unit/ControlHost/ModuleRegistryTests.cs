using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Tests.Unit.Control;

namespace Bullseye.Tests.Unit.ControlHost;

public class ModuleRegistryTests
{
    private static ModuleRegistry Load(params JsonObject[] manifests) =>
        new([.. manifests.Select((manifest, i) => ($"m{i}.json", manifest.ToJsonString()))], ManifestSchema.Builtin());

    /// <summary>The problems of the modules the manifests turn off; at least one is.</summary>
    private static IReadOnlyList<string> Refused(params JsonObject[] manifests)
    {
        ModuleRegistry registry = Load(manifests);
        Assert.NotEmpty(registry.Failed);
        return [.. registry.Failed.SelectMany(module => module.Problems)];
    }

    [Fact]
    public void A_manifest_missing_its_switch_is_refused_at_start()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest.Remove("switch");

        IReadOnlyList<string> refused = Refused(manifest);

        Assert.Contains(refused, problem => problem.Contains("m0.json", StringComparison.Ordinal) && problem.Contains("$.switch is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_switch_that_is_not_an_owned_on_off_setting_is_refused_at_start()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["switch"]!["setting"] = SettingPaths.PlateMinHeight;
        JsonObject unowned = ModuleManifestTests.Plates();
        unowned["switch"]!["setting"] = SettingPaths.FaceRecognition;

        IReadOnlyList<string> notOnOff = Refused(manifest);
        IReadOnlyList<string> notOwned = Refused(unowned);

        Assert.Contains(notOnOff, problem => problem.Contains("not an on/off setting", StringComparison.Ordinal));
        Assert.Contains(notOwned, problem => problem.Contains("not among the settings it owns", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_setting_a_manifest_names_is_in_the_catalogue()
    {
        ModuleRegistry builtin = ModuleRegistry.Builtin();

        Assert.NotEmpty(builtin.All);
        Assert.All(builtin.All.SelectMany(module => module.Settings), path => Assert.Contains(SettingCatalog.All, info => info.Path == path));

        JsonObject unknown = ModuleManifestTests.Plates();
        unknown["settings"]!.AsArray().Add("plates.made_up");
        IReadOnlyList<string> refused = Refused(unknown);
        Assert.Contains(refused, problem => problem.Contains("plates.made_up", StringComparison.Ordinal) && problem.Contains("not in the settings catalogue", StringComparison.Ordinal));
    }

    [Fact]
    public void A_modules_feature_for_users_is_read_and_may_be_neither_the_cores_nor_another_modules()
    {
        // Permissions layer 1: plates declares its feature, with its defaults by preset, and the registry lists it after the core's.
        ModuleRegistry builtin = ModuleRegistry.Builtin();
        Assert.Equal(["cases", "faces", "plates", "smart_search"], builtin.Features.Select(feature => feature.Id));
        Assert.Equal(new FeatureDefaults(FeatureLevel.View, FeatureLevel.None), builtin.Feature("plates")!.Defaults);
        Assert.Equal("Licence plates", builtin.Find("plates")!.UserAccess!.Name);

        JsonObject cases = ModuleManifestTests.Plates();
        cases["userAccess"]!["feature"] = "cases";
        Assert.Contains(Refused(cases), problem => problem.Contains("its feature cases is the core's", StringComparison.Ordinal));

        JsonObject twin = Owning(SettingPaths.FaceRecognition, "faces", "/api/v1/faces");
        twin["userAccess"] = ModuleManifestTests.Plates()["userAccess"]!.DeepClone();
        Assert.Contains(Refused(ModuleManifestTests.Plates(), twin), problem => problem.Contains("The feature plates is declared by more than one module", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_manifests_may_not_claim_one_setting_or_route_prefix()
    {
        JsonObject first = ModuleManifestTests.Plates();
        JsonObject sameSetting = ModuleManifestTests.Plates();
        sameSetting["id"] = "plates_two";
        sameSetting["api"]!["prefix"] = "/api/v1/plates-two";
        JsonObject samePrefix = Owning(SettingPaths.FaceRecognition, "faces", "/api/v1/plates");

        IReadOnlyList<string> settings = Refused(first, sameSetting);
        IReadOnlyList<string> prefix = Refused(first, samePrefix);

        Assert.Contains(settings, problem => problem.Contains($"The setting {SettingPaths.Plates} is claimed by more than one module", StringComparison.Ordinal));
        Assert.Contains(prefix, problem => problem.Contains("claim the same API section", StringComparison.Ordinal));

        // A prefix that only begins with the same letters is another section.
        ModuleRegistry apart = Load(first, Owning(SettingPaths.FaceRecognition, "faces", "/api/v1/platesx"));
        Assert.Equal(2, apart.All.Count);
        Assert.Equal("plates", apart.OwnerOf("/api/v1/plates/lists")?.Id);
        Assert.Equal("faces", apart.OwnerOf("/api/v1/platesx")?.Id);
        Assert.Null(apart.OwnerOf("/api/v1/modules"));
    }

    private static JsonObject Owning(string setting, string id, string prefix)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["id"] = id;
        manifest["switch"]!["setting"] = setting;
        manifest["settings"] = new JsonArray(setting);
        manifest["api"]!["prefix"] = prefix;
        manifest.Remove("contributes");
        manifest.Remove("tier2");
        manifest.Remove("userAccess");
        return manifest;
    }
}
