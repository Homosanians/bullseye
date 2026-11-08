using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// A module whose manifest does not pass (the amendment: a broken manifest disables only that module). It is off whatever
/// its switch says, listed with the state <c>failed</c>, and its API section refuses writes. <paramref name="Manifest"/> is null when
/// the manifest could not be read at all; <paramref name="Id"/> is then its file's name.
/// </summary>
public sealed record FailedModule(string Id, string Name, ModuleManifest? Manifest, IReadOnlyList<string> Problems);

/// <summary>
/// The modules this box knows: the first-party manifests embedded in this assembly, each checked against the schema,
/// the settings catalogue and the settings targets when the host starts, in the order of their file names. A manifest that does not
/// pass, or that claims what a module before it already has (its id, a setting, an API section), turns off that module alone, logged
/// and listed as failed: the host and every other module start as before.
/// </summary>
public sealed partial class ModuleRegistry
{
    private const string ResourcePrefix = "modules/";

    /// <summary>A module id as the schema allows it, to name a manifest that does not pass by the id it gives.</summary>
    private static readonly Regex IdPattern = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <param name="manifests">The text of each manifest, by the name it is known by in the problems (its file name).</param>
    /// <param name="schema">The schema each manifest is checked against.</param>
    public ModuleRegistry(IReadOnlyList<(string Name, string Json)> manifests, ManifestSchema schema)
        : this(manifests, schema, SettingCatalog.All, SettingsTargets.Builtin, NullLogger.Instance)
    {
    }

    /// <param name="manifests">The text of each manifest, by the name it is known by in the problems (its file name).</param>
    /// <param name="schema">The schema each manifest is checked against.</param>
    /// <param name="catalogue">The settings the manifests may name.</param>
    /// <param name="targets">The places a manifest may contribute settings to.</param>
    /// <param name="logger">Where a manifest that does not pass is reported.</param>
    public ModuleRegistry(IReadOnlyList<(string Name, string Json)> manifests, ManifestSchema schema, IReadOnlyList<SettingInfo> catalogue,
        IReadOnlyList<SettingsTarget> targets, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(logger);
        Dictionary<string, SettingInfo> known = catalogue.ToDictionary(info => info.Path, StringComparer.Ordinal);
        Dictionary<string, SettingsTarget> places = targets.ToDictionary(target => target.Id, StringComparer.Ordinal);
        var accepted = new List<ModuleManifest>();
        var failed = new List<FailedModule>();
        foreach ((string name, string json) in manifests)
        {
            var problems = new List<string>();
            ModuleManifest? manifest = Read(name, json, schema, problems);
            if (manifest is not null)
            {
                problems.AddRange(ModuleManifestRules.Own(manifest, known, places));
                problems.AddRange(ModuleManifestRules.Conflicts(manifest, accepted));
            }

            if (problems.Count == 0)
            {
                accepted.Add(manifest!);
                continue;
            }

            (string id, string shown) = Naming(name, json, manifest);
            if (accepted.Any(module => module.Id == id) || failed.Any(module => module.Id == id))
            {
                id = Stem(name);
            }

            failed.Add(new FailedModule(id, shown, manifest, problems));
            ManifestRefused(logger, name, string.Join(" ", problems));
        }

        All = accepted.AsReadOnly();
        Failed = failed.AsReadOnly();
    }

    /// <summary>Every module that passed, in the order of its manifest's name.</summary>
    public IReadOnlyList<ModuleManifest> All { get; }

    /// <summary>Every module whose manifest did not pass: off, listed as failed.</summary>
    public IReadOnlyList<FailedModule> Failed { get; }

    /// <summary>The modules that ship with this build.</summary>
    public static ModuleRegistry Builtin(ILogger? logger = null) =>
        new(BuiltinTexts(), ManifestSchema.Builtin(), SettingCatalog.All, SettingsTargets.Builtin, logger ?? NullLogger.Instance);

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

    /// <summary>The failed module with this id, or null.</summary>
    public FailedModule? FailedOne(string id) => Failed.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));

    /// <summary>The module with this id, or null.</summary>
    public ModuleManifest? Find(string id) => All.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// The module whose API section holds the path, segment by segment, or null: a module that passed first, then a failed one whose
    /// manifest could be read, so a failed module's section is still known (and refused) rather than left open.
    /// </summary>
    public ModuleManifest? OwnerOf(PathString path) =>
        All.FirstOrDefault(module => path.StartsWithSegments(module.ApiPrefix, StringComparison.OrdinalIgnoreCase))
        ?? Failed.Select(module => module.Manifest).FirstOrDefault(module => module is not null && path.StartsWithSegments(module.ApiPrefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when this manifest is a failed module's: it is off whatever its switch says.</summary>
    public bool IsFailed(ModuleManifest module) => Failed.Any(failed => ReferenceEquals(failed.Manifest, module));

    /// <summary>The id and the name a manifest that did not pass is listed by: its own where it gives them, else its file's name.</summary>
    private static (string Id, string Name) Naming(string name, string json, ModuleManifest? manifest)
    {
        if (manifest is not null)
        {
            return (manifest.Id, manifest.Name);
        }

        string id = Stem(name);
        string shown = id;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (document.RootElement.TryGetProperty("id", out JsonElement given) && given.ValueKind == JsonValueKind.String && IdPattern.IsMatch(given.GetString()!))
                {
                    id = given.GetString()!;
                    shown = id;
                }

                if (document.RootElement.TryGetProperty("name", out JsonElement named) && named.ValueKind == JsonValueKind.String && named.GetString() is { Length: > 0 and <= 64 } text)
                {
                    shown = text;
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: the file's name is all there is.
        }

        return (id, shown);
    }

    /// <summary>A manifest's file name without its extension, as an id: <c>plates.json</c> is <c>plates</c>.</summary>
    private static string Stem(string name) => Path.GetFileNameWithoutExtension(name);

    [LoggerMessage(Level = LogLevel.Error, Message = "Modules: the manifest {Manifest} does not pass, so its module is off and listed as failed; the host and the other modules go on. {Problems}")]
    private static partial void ManifestRefused(ILogger logger, string manifest, string problems);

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
                Contributes = root.TryGetProperty("contributes", out JsonElement contributes) ? Contributions(contributes) : ModuleContributions.None,
                DeliverySteps = root.TryGetProperty("deliverySteps", out JsonElement steps)
                    ? [.. steps.EnumerateArray().Select(step => new ModuleDeliveryStep(Text(step, "id"), step.GetProperty("order").GetInt32(), Text(step, "permission")))]
                    : [],
            };
        }
    }

    private static ModuleContributions Contributions(JsonElement contributes) => new(
        [
            .. contributes.GetProperty("settings").EnumerateArray().Select(contribution => new ModuleSettingsContribution(
                Text(contribution, "target"), Text(contribution, "title"), contribution.GetProperty("order").GetInt32(), Texts(contribution, "rows"))),
        ]);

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
