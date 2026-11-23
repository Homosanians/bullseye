using System.Text.RegularExpressions;
using Bullseye.Control.Host.Modules;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Architecture;

/// <summary>
/// Open/closed for modules (the amendment): core code never names a module. Adding one is its manifest
/// and its own folder (<c>web/src/modules/&lt;id&gt;/</c>), with no core edit. The scan reads the control host outside its
/// manifests (<c>Modules/manifests/</c>, the only place a module is named on the server), the whole control domain, and the web app outside
/// each module's folder, for a module's id in
/// quotes, its setting paths, its API section and its type names.
/// <para>
/// The places that named a module before this rule are listed below by file, each with why, as a ratchet: a file not listed fails,
/// and a listed file that no longer names one fails too, so the list only shrinks.
/// </para>
/// </summary>
public partial class ModuleIsolationTests
{
    /// <summary>
    /// The modules whose code is the core's, by id, and why: their manifest fits them to the shape (a switch, UI only when on,
    /// their data deleted as one action), while their code stays where it was. The spec keeps detection in the open core.
    /// </summary>
    private static readonly Dictionary<string, string> CoreModules = new(StringComparer.Ordinal)
    {
        ["detection"] = "2026-11-09: 1d's detector, built into the core before modules (1f Task 4 fits it to a manifest)",
    };

    /// <summary>The modules the scan looks for: every built-in manifest's but the core's own, and faces, which is coming (1h) and named in places already.</summary>
    private static readonly string[] ModuleIds =
        [.. ModuleRegistry.Builtin().All.Select(module => module.Id).Where(id => !CoreModules.ContainsKey(id)).Append("faces").Distinct()];

    /// <summary>The files that named a module before the rule, by repository path, and why each still does.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.Ordinal)
    {
        // The typed settings catalogue is the contract manifests point at: a module's settings are catalogue entries until
        // plugins (Phase 3) bring their own.
        ["src/Bullseye.Control.Domain/Settings/SettingCatalog.cs"] = "2026-11-08: the settings catalogue",
        ["src/Bullseye.Control.Domain/Settings/SettingsLayer.cs"] = "2026-11-08: the settings catalogue",
        ["src/Bullseye.Control.Domain/Settings/SettingsCodec.cs"] = "2026-11-08: the settings catalogue",
        ["src/Bullseye.Control.Domain/Settings/SettingsComparison.cs"] = "2026-11-08: the settings catalogue",
        ["src/Bullseye.Control.Domain/Settings/SettingsResolver.cs"] = "2026-11-08: the settings catalogue",
        ["src/Bullseye.Control.Domain/Settings/SettingsValidator.cs"] = "2026-11-08: the settings catalogue",

        // The web app's API layer mirrors the server's contract, the plates routes among them (1f): it moves into the module's
        // folder when a module can bring its own routes.
        ["web/src/api/client.ts"] = "2026-11-08: the API contract",
        ["web/src/api/types.ts"] = "2026-11-08: the API contract",
        ["web/src/api/shapes.ts"] = "2026-11-08: the API contract",
        ["web/src/api/mockPhase1f.ts"] = "2026-11-08: the mock box",
        ["web/src/api/mockSettings.ts"] = "2026-11-08: the mock box",
        ["web/src/api/settingDefaults.ts"] = "2026-11-08: the settings catalogue's defaults",
    };

    [Fact]
    public void Core_code_names_no_module_outside_the_files_that_did_before_the_rule()
    {
        Dictionary<string, string> hits = Scan();

        Assert.Empty(hits.Where(hit => !Known.ContainsKey(hit.Key)).Select(hit => $"{hit.Key}: {hit.Value}"));
        Assert.Empty(Known.Keys.Where(path => !hits.ContainsKey(path)).Select(path => $"{path} no longer names a module: take it off the list."));
    }

    [Fact]
    public void The_known_list_only_shrinks()
    {
        // Lower this when an entry goes; raising it is a decision for the owner (the amendment), with a dated reason.
        const int KnownAtMost = 12;
        Assert.True(Known.Count <= KnownAtMost, $"{Known.Count} files name a module outside its folder; at most {KnownAtMost} may.");
        Assert.All(Known.Values, why => Assert.Matches(@"^\d{4}-\d{2}-\d{2}: ", why));
    }

    [Fact]
    public void Only_detection_is_a_core_module()
    {
        // Raising this is a decision for the owner (the amendment): every other module is its manifest and its folder.
        Assert.Equal(["detection"], CoreModules.Keys);
        Assert.All(CoreModules.Values, why => Assert.Matches(@"^\d{4}-\d{2}-\d{2}: ", why));
        Assert.All(CoreModules.Keys, id => Assert.NotNull(ModuleRegistry.Builtin().Find(id)));
    }

    [Fact]
    public void The_control_host_names_no_module_outside_its_manifests()
    {
        Assert.DoesNotContain(Scan().Keys, path => path.StartsWith("src/Bullseye.Control.Host/", StringComparison.Ordinal));
    }

    [Fact]
    public void The_settings_contribution_point_and_the_modules_page_name_no_module()
    {
        string[] core =
        [
            "web/src/modules/ModuleSettings.tsx", "web/src/modules/contributions.ts", "web/src/modules/fieldSpecs.ts",
            "web/src/modules/search.ts", "web/src/modules/targets.ts", "web/src/screens/settings/ModulesSection.tsx",
            "web/src/screens/settings/sectionPaths.ts", "web/src/screens/settings/Intelligence.tsx",
            "web/src/screens/settings/CameraPanel.tsx", "web/src/screens/Settings.tsx",
        ];

        Assert.All(core, path => Assert.True(File.Exists(SolutionFiles.File(path)), path));
        Assert.Empty(Scan().Keys.Intersect(core));
    }

    /// <summary>Every core file that names a module, with its first hit.</summary>
    private static Dictionary<string, string> Scan()
    {
        Regex[] patterns = [.. ModuleIds.Select(Pattern)];
        var hits = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in CoreFiles())
        {
            string text = File.ReadAllText(SolutionFiles.File(path));
            foreach (Regex pattern in patterns)
            {
                if (pattern.Match(text) is { Success: true } match)
                {
                    hits[path] = match.Value;
                    break;
                }
            }
        }

        return hits;
    }

    /// <summary>
    /// A module's id in quotes, its setting paths (<c>plates.min_height</c>, <c>analysis.plates</c>, and every path its manifest owns, such
    /// as faces' switch <c>analysis.face_recognition</c>: a core screen that draws a module's setting names it), its API section and its type names.
    /// </summary>
    private static Regex Pattern(string id)
    {
        string pascal = char.ToUpperInvariant(id[0]) + id[1..];
        string singular = id.EndsWith('s') ? pascal[..^1] : pascal;
        string upper = id.ToUpperInvariant();
        string types = id == "faces" ? string.Empty : $@"|\b(?:{pascal}|{singular})[A-Z]\w*|\b{upper}_|\b{singular.ToUpperInvariant()}_";
        string owned = string.Concat(OwnedSettings(id).Select(path => $@"|\b{Regex.Escape(path)}\b"));
        return new Regex(
            $@"['""`]{id}['""`]|\b{id}\.[a-z_]+|\banalysis\.{id}\b|/api/v1/{id}\b|\b{id}/{types}{owned}",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }

    /// <summary>The setting paths a built-in module's manifest owns, its switch among them; none for a module the box does not have.</summary>
    private static IEnumerable<string> OwnedSettings(string id) =>
        ModuleRegistry.Builtin().Find(id) is { } module ? module.Settings.Append(module.Switch.Setting).Distinct(StringComparer.Ordinal) : [];

    [Fact]
    public void A_modules_own_settings_are_named_by_the_scan()
    {
        // Faces' switch is not under its id (analysis.face_recognition): the core drew it as a row of its own until 2026-11-10.
        Regex faces = Pattern("faces");
        Assert.Matches(faces, "path={'analysis.face_recognition'}");
        Assert.Matches(faces, "const FACE_PATH = 'analysis.face_recognition';");
        Assert.DoesNotMatch(faces, "'analysis.unknown_face_days'");
        // Face vector retention is the module's own, outside its namespace by the catalogue's leave.
        Assert.Matches(faces, "'analysis.face_embedding_days'");
    }

    /// <summary>The control host (its manifests are JSON, not read here), the control domain, and the web app outside each module's folder; no tests.</summary>
    private static IEnumerable<string> CoreFiles()
    {
        IEnumerable<string> Under(string folder, string pattern) =>
            Directory.EnumerateFiles(SolutionFiles.File(folder), pattern, SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(SolutionFiles.Root, file).Replace('\\', '/'))
                .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal));

        string[] moduleFolders = [.. ModuleIds.Select(id => $"web/src/modules/{id}/")];
        return
        [
            .. Under("src/Bullseye.Control.Host", "*.cs"),
            .. Under("src/Bullseye.Control.Domain", "*.cs"),
            .. Under("web/src", "*.ts*")
                .Where(path => (path.EndsWith(".ts", StringComparison.Ordinal) || path.EndsWith(".tsx", StringComparison.Ordinal))
                    && !TestFile().IsMatch(path)
                    && !moduleFolders.Any(folder => path.StartsWith(folder, StringComparison.Ordinal))),
        ];
    }

    [GeneratedRegex(@"\.test\.tsx?$|/test/")]
    private static partial Regex TestFile();
}
