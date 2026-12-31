using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// A module whose manifest does not pass (a broken manifest disables only that module). It is off whatever
/// its switch says, listed with the state <c>failed</c>, and its API section refuses writes. <paramref name="Manifest"/> is null when
/// the manifest could not be read at all; <paramref name="Id"/> is then its file's name. <paramref name="Clashed"/>: it claimed what a module
/// accepted before it has (an id, a setting, an API section, a table), so its manifest says nothing about whose data is whose and its data
/// is never deleted through it. <paramref name="Id"/> is unique among all modules, failed or not: a clashing one is listed by its file's name.
/// </summary>
public sealed record FailedModule(string Id, string Name, ModuleManifest? Manifest, IReadOnlyList<string> Problems, bool Clashed = false);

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
        var refused = new List<(string Name, string Id, string Shown, ModuleManifest? Manifest, List<string> Problems, bool Clashed)>();
        foreach ((string name, string json) in manifests)
        {
            var problems = new List<string>();
            ModuleManifest? manifest = Read(name, json, schema, problems);
            bool clashed = false;
            if (manifest is not null)
            {
                problems.AddRange(ModuleManifestRules.Own(manifest, known, places));
                IReadOnlyList<string> conflicts = ModuleManifestRules.Conflicts(manifest, accepted);
                clashed = conflicts.Count > 0;
                problems.AddRange(conflicts);
            }

            if (problems.Count == 0)
            {
                accepted.Add(manifest!);
                continue;
            }

            (string id, string shown) = Naming(name, json, manifest);
            refused.Add((name, id, shown, manifest, problems, clashed));
            ManifestRefused(logger, name, string.Join(" ", problems));
        }

        // Ids are unique across the list, failed modules too, whichever file was read first: a failed one whose id is taken is
        // listed by its file's name, and by that name and a number when the name is taken as well.
        var taken = new HashSet<string>(accepted.Select(module => module.Id), StringComparer.Ordinal);
        var failed = new List<FailedModule>();
        foreach ((string name, string id, string shown, ModuleManifest? manifest, List<string> problems, bool clashed) in refused)
        {
            string unique = id;
            if (taken.Contains(unique))
            {
                unique = Stem(name);
                for (int n = 2; taken.Contains(unique); n++)
                {
                    unique = $"{Stem(name)}-{n}";
                }
            }

            taken.Add(unique);
            failed.Add(new FailedModule(unique, shown, manifest, problems, clashed || (manifest is not null && accepted.Any(module => module.Id == manifest.Id))));
        }

        All = accepted.AsReadOnly();
        Failed = failed.AsReadOnly();
        Features = [.. FeatureRules.Core, .. All.Where(module => module.UserAccess is not null).Select(module => module.UserAccess!.ToFeature())];
    }

    /// <summary>
    /// The features users are given a level of (permissions layer 1): the core's, then each module's that passed, whether it is on or not
    /// (a level chosen while a module is off still holds when it is switched on), in the order of its manifest.
    /// </summary>
    public IReadOnlyList<UserFeature> Features { get; }

    /// <summary>The feature with this id, or null.</summary>
    public UserFeature? Feature(string id) => Features.FirstOrDefault(feature => string.Equals(feature.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// The group of each module that passed and declares one, by the module's id, on or off (<see cref="ModuleFilters"/> says which are shown).
    /// </summary>
    public IEnumerable<FilterListGroup> FilterGroups =>
        All.Where(module => module.Contributes.FilterGroup is not null).Select(module => new FilterListGroup(
            module.Id, module.Contributes.FilterGroup!.Label, module.Contributes.FilterGroup.Order, module.Contributes.FilterGroup.Route));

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

    /// <summary>A manifest's file name without its extension, as an id: <c>demo.json</c> is <c>demo</c>.</summary>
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
                Tier2 = root.TryGetProperty("tier2", out JsonElement tier2)
                    ? new ModuleTier2(Text(tier2, "kind"), Texts(tier2, "labels"), tier2.TryGetProperty("event", out JsonElement made) ? made.GetString() : null, Text(tier2, "minConfidence"),
                        tier2.GetProperty("text").GetBoolean(), tier2.GetProperty("moments").GetInt32(), tier2.GetProperty("cropCapMiB").GetInt32())
                    {
                        EnrichesObjectEvent = tier2.TryGetProperty("enrichesObjectEvent", out JsonElement enriches) && enriches.GetBoolean(),
                        CalibratedKey = tier2.TryGetProperty("calibratedKey", out JsonElement calibrated) ? calibrated.GetString() : null,
                        ConsensusKey = tier2.TryGetProperty("consensusKey", out JsonElement consensus) ? consensus.GetString() : null,
                        UnfittedKey = tier2.TryGetProperty("unfittedKey", out JsonElement unfitted) ? unfitted.GetString() : null,
                        UnsureKey = tier2.TryGetProperty("unsureKey", out JsonElement unsure) ? unsure.GetString() : null,
                        CatchUp = tier2.TryGetProperty("catchUp", out JsonElement catchUp) && catchUp.GetBoolean(),
                        KeptDays = tier2.TryGetProperty("keptDays", out JsonElement keptDays) ? keptDays.GetString() : null,
                        ListCooldown = tier2.TryGetProperty("listCooldown", out JsonElement listCooldown) ? listCooldown.GetString() : null,
                        SubFallback = tier2.TryGetProperty("subFallback", out JsonElement subFallback) && subFallback.GetBoolean(),
                        PoolMoments = tier2.TryGetProperty("poolMoments", out JsonElement pool) && pool.GetBoolean(),
                        StaticPlaces = tier2.TryGetProperty("staticPlaces", out JsonElement places) && places.GetBoolean(),
                        OwnIngest = tier2.TryGetProperty("ownIngest", out JsonElement own) && own.GetBoolean(),
                        BottomCutMoments = tier2.TryGetProperty("bottomCutMoments", out JsonElement bottomCut) && bottomCut.GetBoolean(),
                    }
                    : null,
                RetiredEventKinds = root.TryGetProperty("retiredEventKinds", out _) ? Texts(root, "retiredEventKinds") : [],
                Scenes = root.TryGetProperty("scenes", out JsonElement scenes)
                    ? new ModuleScenes(Text(scenes, "interval"), Text(scenes, "eventGap"), scenes.TryGetProperty("change", out JsonElement change) ? change.GetString() : null)
                    : null,
                ModelChoice = root.TryGetProperty("modelChoice", out JsonElement choice)
                    ? new ModuleModelChoice(Text(choice, "setting"), Text(choice, "by"))
                    : null,
                ComingLater = root.TryGetProperty("comingLater", out JsonElement comingLater) && comingLater.GetBoolean(),
                OptionalModels = root.TryGetProperty("optionalModels", out _) ? Texts(root, "optionalModels") : [],
                Identities = root.TryGetProperty("identities", out JsonElement identities)
                    ? new ModuleIdentities(Text(identities, "kind"), Text(identities, "member"), Text(identities, "route"))
                    : null,
                UserAccess = root.TryGetProperty("userAccess", out JsonElement access) ? UserAccess(access) : null,
                Metrics = root.TryGetProperty("metrics", out JsonElement metrics)
                    ? [.. metrics.EnumerateArray().Select(metric => new ModuleMetric(Text(metric, "id"), Text(metric, "label"), Text(metric, "unit"), Text(metric, "kind")))]
                    : [],
            };
        }
    }

    private static ModuleContributions Contributions(JsonElement contributes) => new(
        [
            .. contributes.GetProperty("settings").EnumerateArray().Select(contribution => new ModuleSettingsContribution(
                Text(contribution, "target"), Text(contribution, "title"), contribution.GetProperty("order").GetInt32(), Texts(contribution, "rows"))),
        ])
    {
        FilterConditions = contributes.TryGetProperty("filterConditions", out _) ? Texts(contributes, "filterConditions") : [],
        FilterGroup = contributes.TryGetProperty("filterGroup", out JsonElement group) ? new ModuleFilterGroup(Text(group, "label"), group.GetProperty("order").GetInt32(), Text(group, "route")) : null,
        ByName = contributes.TryGetProperty("byName", out JsonElement known) ? new ModuleByName(Text(known, "label"), Text(known, "read"), Text(known, "route")) : null,
    };

    private static ModuleUserAccess UserAccess(JsonElement access)
    {
        JsonElement levels = access.GetProperty("levels");
        JsonElement defaults = access.GetProperty("defaults");
        return new ModuleUserAccess(
            Text(access, "feature"),
            Text(access, "name"),
            Text(levels, "view"),
            Text(levels, "manage"),
            new FeatureDefaults(Level(defaults, "viewOnly"), Level(defaults, "liveOnly")));
    }

    /// <summary>A level the schema has checked already: <c>none</c>, <c>view</c> or <c>manage</c>.</summary>
    private static FeatureLevel Level(JsonElement element, string name) =>
        FeatureRules.TryParse(Text(element, name), out FeatureLevel level) ? level : FeatureLevel.None;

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
