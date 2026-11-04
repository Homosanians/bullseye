using System.Text.Json.Nodes;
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

    [Fact]
    public void A_manifest_missing_its_switch_is_refused_at_start()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest.Remove("switch");

        ControlStartException refused = Assert.Throws<ControlStartException>(() => Load(manifest));

        Assert.Contains(refused.Problems, problem => problem.Contains("m0.json", StringComparison.Ordinal) && problem.Contains("$.switch is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_switch_that_is_not_an_owned_on_off_setting_is_refused_at_start()
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["switch"]!["setting"] = SettingPaths.PlateMinHeight;
        JsonObject unowned = ModuleManifestTests.Plates();
        unowned["switch"]!["setting"] = SettingPaths.FaceRecognition;

        ControlStartException notOnOff = Assert.Throws<ControlStartException>(() => Load(manifest));
        ControlStartException notOwned = Assert.Throws<ControlStartException>(() => Load(unowned));

        Assert.Contains(notOnOff.Problems, problem => problem.Contains("not an on/off setting", StringComparison.Ordinal));
        Assert.Contains(notOwned.Problems, problem => problem.Contains("not among the settings it owns", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_setting_a_manifest_names_is_in_the_catalogue()
    {
        ModuleRegistry builtin = ModuleRegistry.Builtin();

        Assert.NotEmpty(builtin.All);
        Assert.All(builtin.All.SelectMany(module => module.Settings), path => Assert.Contains(SettingCatalog.All, info => info.Path == path));

        JsonObject unknown = ModuleManifestTests.Plates();
        unknown["settings"]!.AsArray().Add("plates.made_up");
        ControlStartException refused = Assert.Throws<ControlStartException>(() => Load(unknown));
        Assert.Contains(refused.Problems, problem => problem.Contains("plates.made_up", StringComparison.Ordinal) && problem.Contains("not in the settings catalogue", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_manifests_may_not_claim_one_setting_or_route_prefix()
    {
        JsonObject first = ModuleManifestTests.Plates();
        JsonObject sameSetting = ModuleManifestTests.Plates();
        sameSetting["id"] = "plates_two";
        sameSetting["api"]!["prefix"] = "/api/v1/plates-two";
        JsonObject samePrefix = Owning(SettingPaths.FaceRecognition, "faces", "/api/v1/plates");

        ControlStartException settings = Assert.Throws<ControlStartException>(() => Load(first, sameSetting));
        ControlStartException prefix = Assert.Throws<ControlStartException>(() => Load(first, samePrefix));

        Assert.Contains(settings.Problems, problem => problem.Contains($"The setting {SettingPaths.Plates} is claimed by more than one module", StringComparison.Ordinal));
        Assert.Contains(prefix.Problems, problem => problem.Contains("claim the same API section", StringComparison.Ordinal));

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
        return manifest;
    }
}
