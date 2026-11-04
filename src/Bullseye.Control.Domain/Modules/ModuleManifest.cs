using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// One module as its <c>module.json</c> declares it (D1): the contract first-party modules and Phase 3's plugins share.
/// Nothing about a module lives only in code. The schema is <c>src/Bullseye.Contracts/module.schema.json</c>; a later field comes with
/// schema 2, never by changing one here.
/// </summary>
/// <param name="ApiPrefix">The module's own section of the API, a path such as <c>/api/v1/plates</c>; every route under it is the module's.</param>
public sealed record ModuleManifest(int Schema, string Id, string Version, string Name, string Signing,
    ModuleLicenceInfo Licence, ModuleSwitch Switch, IReadOnlyList<string> Settings, IReadOnlyList<ModuleScreen> Screens,
    IReadOnlyList<string> SearchFilters, IReadOnlyList<string> EventKinds, string ApiPrefix,
    IReadOnlyList<ModuleTable> Tables, IReadOnlyList<string> Models, ModuleBudget Budget,
    ModulePlacementNeeds Placement, IReadOnlyList<ModulePermission> Permissions)
{
    /// <summary>The schema version this release reads.</summary>
    public const int CurrentSchema = 1;
}

/// <summary>The licence flag a module needs (D3) and what kind of licence it is: <c>free</c>, <c>paid</c> or <c>trial</c>.</summary>
public sealed record ModuleLicenceInfo(string Flag, string Kind);

/// <summary>The on/off setting that switches a module on, and the layers it may be set at: <c>global</c> and <c>camera</c>.</summary>
public sealed record ModuleSwitch(string Setting, IReadOnlyList<string> Scopes)
{
    public const string Global = "global";
    public const string Camera = "camera";

    public bool PerCamera => Scopes.Contains(Camera, StringComparer.Ordinal);
}

/// <summary>A screen the module adds: its id, its route in the web app and where its menu entry goes (<c>main</c>, <c>settings</c> or <c>none</c>).</summary>
public sealed record ModuleScreen(string Id, string Route, string Menu);

/// <summary>A table the module writes. A shared table has a <c>module</c> column, and the module's rows are those that name it (Q2).</summary>
public sealed record ModuleTable(string Database, string Table, bool Shared);

/// <summary>A module's declared resources; estimates until <paramref name="Measured"/>. Shown beside the measured figures, never a cap (D6b).</summary>
public sealed record ModuleBudget(double MemoryMiB, double CpuShare, double GpuSecondsPerHour, bool Measured);

/// <summary>The hardware a worker must have to run the module, and the hardware it runs better on: <c>cpu</c>, <c>intel_gpu</c>, <c>nvidia</c>.</summary>
public sealed record ModulePlacementNeeds(IReadOnlyList<string> Requires, IReadOnlyList<string> Prefers);

/// <summary>A permission the module needs, by name, at one of the levels: <c>normal</c>, <c>sensitive</c> or <c>privileged</c>.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name is the one the plan's contract gives: a manifest's permissions[] entry.")]
public sealed record ModulePermission(string Name, string Level);

/// <summary>
/// The rules between manifests and the settings catalogue that a schema cannot state. A pure function: the registry runs it at start
/// and refuses the start on any problem.
/// </summary>
public static class ModuleManifestRules
{
    /// <summary>Every problem of the manifests, together: each against the catalogue, and the manifests against each other.</summary>
    public static IReadOnlyList<string> Problems(IReadOnlyList<ModuleManifest> manifests, IReadOnlyList<SettingInfo> catalogue)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(catalogue);
        var problems = new List<string>();
        Dictionary<string, SettingInfo> known = catalogue.ToDictionary(info => info.Path, StringComparer.Ordinal);

        foreach (ModuleManifest manifest in manifests)
        {
            string who = $"The module {manifest.Id}";
            if (manifest.Schema != ModuleManifest.CurrentSchema)
            {
                problems.Add($"{who} has manifest schema {manifest.Schema}; this release reads schema {ModuleManifest.CurrentSchema}.");
            }

            if (!manifest.Settings.Contains(manifest.Switch.Setting, StringComparer.Ordinal))
            {
                problems.Add($"{who}: its switch {manifest.Switch.Setting} is not among the settings it owns.");
            }

            foreach (string path in manifest.Settings.Where(path => !known.ContainsKey(path)))
            {
                problems.Add($"{who} names the setting {path}, which is not in the settings catalogue.");
            }

            if (known.TryGetValue(manifest.Switch.Setting, out SettingInfo? info))
            {
                if (!string.Equals(info.Unit, "on/off", StringComparison.Ordinal))
                {
                    problems.Add($"{who}: its switch {manifest.Switch.Setting} is not an on/off setting.");
                }

                if (!info.AllowedAt(SettingLayer.Global) || manifest.Switch.PerCamera != info.AllowedAt(SettingLayer.Camera))
                {
                    problems.Add($"{who}: the scopes of its switch are not the layers {manifest.Switch.Setting} may be set at.");
                }
            }
            else if (!manifest.Settings.Contains(manifest.Switch.Setting, StringComparer.Ordinal))
            {
                problems.Add($"{who}: its switch {manifest.Switch.Setting} is not in the settings catalogue.");
            }
        }

        problems.AddRange(manifests.GroupBy(manifest => manifest.Id, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => $"Two manifests have the id {group.Key}."));

        problems.AddRange(manifests
            .SelectMany(manifest => manifest.Settings.Distinct(StringComparer.Ordinal).Select(path => (path, manifest.Id)))
            .GroupBy(claim => claim.path, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"The setting {group.Key} is claimed by more than one module: {string.Join(", ", group.Select(claim => claim.Id))}."));

        for (int i = 0; i < manifests.Count; i++)
        {
            for (int j = i + 1; j < manifests.Count; j++)
            {
                if (Overlap(manifests[i].ApiPrefix, manifests[j].ApiPrefix))
                {
                    problems.Add($"The modules {manifests[i].Id} and {manifests[j].Id} claim the same API section: {manifests[i].ApiPrefix} and {manifests[j].ApiPrefix}.");
                }
            }
        }

        return problems;
    }

    /// <summary>True when one prefix is the other, or the other's ancestor, segment by segment (<c>/api/v1/plates</c> holds <c>/api/v1/plates/lists</c>, not <c>/api/v1/platesx</c>).</summary>
    public static bool Overlap(string first, string second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        string a = first.TrimEnd('/');
        string b = second.TrimEnd('/');
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
            || b.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase);
    }
}
