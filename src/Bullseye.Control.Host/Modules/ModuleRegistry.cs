using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Microsoft.AspNetCore.Http;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The modules this box knows: the first-party manifests embedded in this assembly, each checked against the schema
/// and against the settings catalogue when the host starts. A manifest that does not pass, or two that claim one setting or one
/// API section, refuse the start: a module is declared once, and nothing about it is left to be found at its first request.
/// </summary>
public sealed class ModuleRegistry
{
    private const string ResourcePrefix = "modules/";

    /// <param name="manifests">The text of each manifest, by the name it is known by in the problems (its file name).</param>
    /// <param name="schema">The schema each manifest is checked against.</param>
    /// <exception cref="ControlStartException">A manifest does not pass, or the manifests conflict.</exception>
    public ModuleRegistry(IReadOnlyList<(string Name, string Json)> manifests, ManifestSchema schema)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(schema);
        var problems = new List<string>();
        var read = new List<ModuleManifest>();
        foreach ((string name, string json) in manifests)
        {
            if (Read(name, json, schema, problems) is { } manifest)
            {
                read.Add(manifest);
            }
        }

        problems.AddRange(ModuleManifestRules.Problems(read, SettingCatalog.All));
        if (problems.Count > 0)
        {
            throw new ControlStartException([.. problems.Select(problem => $"Module manifests: {problem}")]);
        }

        All = read.AsReadOnly();
    }

    /// <summary>Every module, in the order of its manifest's name.</summary>
    public IReadOnlyList<ModuleManifest> All { get; }

    /// <summary>The modules that ship with this build.</summary>
    /// <exception cref="ControlStartException">A built-in manifest does not pass.</exception>
    public static ModuleRegistry Builtin() => new(BuiltinTexts(), ManifestSchema.Builtin());

    /// <summary>The text of every built-in manifest, by its file name: for the schema test.</summary>
    internal static IReadOnlyList<(string Name, string Json)> BuiltinTexts()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        return
        [
            .. assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(name => (name[ResourcePrefix.Length..], ReadResource(assembly, name))),
        ];
    }

    /// <summary>The module with this id, or null.</summary>
    public ModuleManifest? Find(string id) => All.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));

    /// <summary>The module whose API section holds the path, segment by segment, or null.</summary>
    public ModuleManifest? OwnerOf(PathString path) =>
        All.FirstOrDefault(module => path.StartsWithSegments(module.ApiPrefix, StringComparison.OrdinalIgnoreCase));

    private static ModuleManifest? Read(string name, string json, ManifestSchema schema, List<string> problems)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            problems.Add($"{name} is not JSON.");
            return null;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            IReadOnlyList<string> refused = schema.Check(root);
            if (refused.Count > 0)
            {
                problems.AddRange(refused.Select(problem => $"{name}: {problem}"));
                return null;
            }

            return new ModuleManifest(
                root.GetProperty("schema").GetInt32(),
                Text(root, "id"),
                Text(root, "version"),
                Text(root, "name"),
                Text(root, "signing"),
                new ModuleLicenceInfo(Text(root.GetProperty("licence"), "flag"), Text(root.GetProperty("licence"), "kind")),
                new ModuleSwitch(Text(root.GetProperty("switch"), "setting"), Texts(root.GetProperty("switch"), "scopes")),
                Texts(root, "settings"),
                [.. root.GetProperty("screens").EnumerateArray().Select(screen => new ModuleScreen(Text(screen, "id"), Text(screen, "route"), Text(screen, "menu")))],
                Texts(root, "searchFilters"),
                Texts(root, "eventKinds"),
                Text(root.GetProperty("api"), "prefix"),
                [.. root.GetProperty("tables").EnumerateArray().Select(table => new ModuleTable(Text(table, "database"), Text(table, "table"), table.GetProperty("shared").GetBoolean()))],
                Texts(root, "models"),
                Budget(root.GetProperty("budget")),
                new ModulePlacementNeeds(Texts(root.GetProperty("placement"), "requires"), Texts(root.GetProperty("placement"), "prefers")),
                [.. root.GetProperty("permissions").EnumerateArray().Select(permission => new ModulePermission(Text(permission, "name"), Text(permission, "level")))])
            {
                DeliverySteps = root.TryGetProperty("deliverySteps", out JsonElement steps)
                    ? [.. steps.EnumerateArray().Select(step => new ModuleDeliveryStep(Text(step, "id"), step.GetProperty("order").GetInt32(), Text(step, "permission")))]
                    : [],
            };
        }
    }

    private static ModuleBudget Budget(JsonElement budget) => new(
        budget.GetProperty("memoryMiB").GetDouble(),
        budget.GetProperty("cpuShare").GetDouble(),
        budget.GetProperty("gpuSecondsPerHour").GetDouble(),
        budget.GetProperty("measured").GetBoolean());

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static string[] Texts(JsonElement element, string name) => [.. element.GetProperty(name).EnumerateArray().Select(item => item.GetString()!)];

    private static string ReadResource(Assembly assembly, string name)
    {
        using Stream stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The module manifest {name} is not part of this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
