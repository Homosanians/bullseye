using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Modules;

namespace Bullseye.Control.Host.Library;

/// <summary>How one model of the library is used, and what choosing it writes (null when it cannot be chosen).</summary>
/// <param name="Usage"><see cref="ModelUsage.InUse"/>, <see cref="ModelUsage.Fallback"/>, <see cref="ModelUsage.WhenNeeded"/> or <see cref="ModelUsage.NotUsed"/>.</param>
/// <param name="Set">The set it belongs to, for a module with a model choice: what the page joins into one block. Null otherwise.</param>
public sealed record ModelRole(string Usage, ModelChoice? Choice, ModelSet? Set = null);

/// <summary>What "Use this model" writes: the module's choice setting and the set's name.</summary>
/// <param name="Label">The set's name as people read it: its models' catalogue <c>title</c>, else <paramref name="Value"/>.</param>
public sealed record ModelChoice(string Setting, string Value, string Label);

/// <summary>
/// The set a module's model belongs to (its manifest's <c>modelChoice</c>): every model of it, installed or not, carries it, so the page
/// shows the set as one block with one title, one size and one "Use this model".
/// </summary>
/// <param name="Setting">The module's choice setting.</param>
/// <param name="Value">The set's name: what choosing it writes.</param>
/// <param name="Label">The set's name as people read it: its models' catalogue <c>title</c>, else <paramref name="Value"/>.</param>
/// <param name="Complete">Every model of it is installed, at one version: only then can it be used.</param>
public sealed record ModelSet(string Setting, string Value, string Label, bool Complete);

/// <summary>
/// Which model each module uses (with several models installed, which one works must be
/// plain). One rule, read by the library's page and by what the AI host is sent, so the page says what the AI host loads:
/// <list type="bullet">
/// <item>the detector is the one <c>detection.model</c> names;</item>
/// <item>a module's optional model (the catalogue's <c>optional</c>: a reader of another script beside the fixed-slot one) is used when
/// needed, beside the others;</item>
/// <item>a module with a model choice (its manifest's <c>modelChoice</c>) uses the set its setting names, when every model of it is installed
/// at one version; else the first complete set in the catalogue's order. The other complete sets are fallbacks the admin may choose;</item>
/// <item>any other module task uses its first installed model in the catalogue's order.</item>
/// </list>
/// The AI host takes the model of a task sent last, so the control host sends it only the models used (<see cref="NotUsedByModules"/>).
/// Core code names no module: the tasks, the setting and the field that groups a set are the manifests'.
/// </summary>
public static class ModelUsage
{
    /// <summary>The module, or the detector, uses it now.</summary>
    public const string InUse = "in_use";

    /// <summary>Installed and complete, but another model of its role is used: the admin may choose it.</summary>
    public const string Fallback = "fallback";

    /// <summary>An optional model, used beside the others when what it reads comes.</summary>
    public const string WhenNeeded = "when_needed";

    /// <summary>Not installed, or installed but not used (another detector, or a set missing a model).</summary>
    public const string NotUsed = "not_used";

    /// <param name="entries">The library as it stands, in the catalogue's order.</param>
    /// <param name="modules">The modules whose manifests name tasks.</param>
    /// <param name="detectorInForce">The model <c>detection.model</c> names.</param>
    /// <param name="setting">A setting's global value by its path, as text; null when it has none.</param>
    public static IReadOnlyDictionary<string, ModelRole> Of(
        IReadOnlyList<LibraryEntry> entries, IEnumerable<ModuleManifest> modules, string? detectorInForce, Func<string, string?> setting)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(setting);
        var roles = new Dictionary<string, ModelRole>(StringComparer.Ordinal);
        foreach (LibraryEntry entry in entries)
        {
            roles[entry.Model.Name] = new ModelRole(
                entry.Model.Task == ModelCatalogue.DetectTask && entry.Model.Name == detectorInForce ? InUse : NotUsed,
                null);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ModuleManifest module in modules)
        {
            string[] tasks = [.. module.Models.Where(task => task != ModelCatalogue.DetectTask && seen.Add(task))];
            if (tasks.Length == 0)
            {
                continue;
            }

            LibraryEntry[] own = [.. entries.Where(entry => tasks.Contains(entry.Model.Task, StringComparer.Ordinal))];
            foreach (LibraryEntry optional in own.Where(entry => entry.Present && entry.Model.Optional))
            {
                roles[optional.Model.Name] = new ModelRole(WhenNeeded, null);
            }

            LibraryEntry[] required = [.. own.Where(entry => !entry.Model.Optional)];
            if (module.ModelChoice is { } choice)
            {
                Choose(roles, required, tasks, choice, setting(choice.Setting));
            }
            else
            {
                foreach (string task in tasks)
                {
                    if (required.FirstOrDefault(entry => entry.Present && entry.Model.Task == task) is { } first)
                    {
                        roles[first.Model.Name] = new ModelRole(InUse, null);
                    }
                }
            }
        }

        return roles;
    }

    /// <summary>
    /// The present models of a module task that no module uses now (<see cref="Fallback"/> or <see cref="NotUsed"/>): the AI host is not sent
    /// them, and loses those it keeps, so the model of a task it takes is the one used. A task no manifest names is left as it was: sent.
    /// </summary>
    /// <param name="namedTasks">The tasks some module's manifest names, failed modules' too.</param>
    public static IReadOnlySet<string> NotUsedByModules(IReadOnlyDictionary<string, ModelRole> roles, IReadOnlyList<LibraryEntry> entries, IEnumerable<string> namedTasks)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(namedTasks);
        var named = namedTasks.ToHashSet(StringComparer.Ordinal);
        return entries
            .Where(entry => entry.Present && entry.Model.Task != ModelCatalogue.DetectTask && named.Contains(entry.Model.Task)
                && roles.TryGetValue(entry.Model.Name, out ModelRole? role) && role.Usage is Fallback or NotUsed)
            .Select(entry => entry.Model.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The set a module with a model choice uses now, as its vectors name it: the set's name (its models' <c>embedModel</c> for Smart search)
    /// and its models' version. Null for a module with no choice, or none complete.
    /// </summary>
    public static (string Model, string Version)? ChosenSet(IReadOnlyDictionary<string, ModelRole> roles, IReadOnlyList<LibraryEntry> entries, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(module);
        if (module.ModelChoice is null)
        {
            return null;
        }

        foreach (LibraryEntry entry in entries.Where(entry => module.Models.Contains(entry.Model.Task, StringComparer.Ordinal)))
        {
            if (roles.TryGetValue(entry.Model.Name, out ModelRole? role) && role is { Usage: InUse, Set: { } set })
            {
                return (set.Value, entry.Model.Version);
            }
        }

        return null;
    }

    /// <summary>Whether every task of the module has a model it uses now: what makes it ready (an optional model alone never does).</summary>
    public static bool Ready(IReadOnlyDictionary<string, ModelRole> roles, IReadOnlyList<LibraryEntry> entries, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(module);
        // A task the manifest marks optional (the faces' body re-ID) is used when present and never keeps the module from being ready.
        return module.Models.Where(task => !module.OptionalModels.Contains(task, StringComparer.Ordinal)).All(task => entries.Any(entry => entry.Model.Task == task && entry.Present && !entry.Model.Optional
            && (task == ModelCatalogue.DetectTask || (roles.TryGetValue(entry.Model.Name, out ModelRole? role) && role.Usage == InUse))));
    }

    /// <summary>
    /// The tasks of the module that no present model does, each with the family the catalogue lists its models under (that of its first
    /// entry that is not optional), in the manifest's order: what a module that needs models lacks, and where the model library lists it.
    /// A task the manifest marks optional is never missing. Empty when every task has a present model (a module can still not be
    /// <see cref="Ready"/>: two sets each half present), and for a task the catalogue has no model of, which has no family to name.
    /// </summary>
    public static IReadOnlyList<(string Task, string Family)> Missing(IReadOnlyList<LibraryEntry> entries, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(module);
        var missing = new List<(string, string)>();
        foreach (string task in module.Models.Where(task => !module.OptionalModels.Contains(task, StringComparer.Ordinal)))
        {
            LibraryEntry[] own = [.. entries.Where(entry => entry.Model.Task == task && !entry.Model.Optional)];
            if (own.Length > 0 && !own.Any(entry => entry.Present))
            {
                missing.Add((task, own[0].Model.Family));
            }
        }

        return missing;
    }

    /// <summary>
    /// The models the module still needs installed to be <see cref="Ready"/>, in the manifest's order: what switching it on would download. Empty
    /// when it is ready. For a module with a model choice, those of one set: the one its setting names, else the first with a model on its way,
    /// else the first with a model installed already, else the first in the catalogue's order. Otherwise a model of each task that has none, the
    /// one on its way before the first. Never an optional model or a
    /// task the manifest marks optional.
    /// </summary>
    /// <param name="setting">A setting's global value by its path, as text; null when it has none.</param>
    /// <param name="coming">Whether a model, by its name, is being downloaded now.</param>
    public static IReadOnlyList<CatalogueModel> ToInstall(
        IReadOnlyList<LibraryEntry> entries, ModuleManifest module, Func<string, string?> setting, Func<string, bool> coming)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(coming);
        if (Ready(Of(entries, [module], null, setting), entries, module))
        {
            return [];
        }

        string[] tasks = [.. module.Models.Where(task => !module.OptionalModels.Contains(task, StringComparer.Ordinal))];
        LibraryEntry[] usable = [.. entries.Where(entry => !entry.Model.Optional && tasks.Contains(entry.Model.Task, StringComparer.Ordinal))];
        if (module.ModelChoice is { } choice)
        {
            // One version throughout: a set of two versions is never complete (see Choose).
            LibraryEntry[][] sets =
            [
                .. usable.Where(entry => Field(entry.Model.Entry, choice.By) is not null)
                    .GroupBy(entry => (Name: Field(entry.Model.Entry, choice.By), entry.Model.Version))
                    .Select(set => set.ToArray())
                    .Where(set => tasks.All(task => set.Any(entry => entry.Model.Task == task))),
            ];
            string? named = setting(choice.Setting);
            LibraryEntry[][] chosen = [.. sets.Where(set => Field(set[0].Model.Entry, choice.By) == named)];
            sets = chosen.Length > 0 ? chosen : sets;
            usable = sets.FirstOrDefault(set => set.Any(entry => coming(entry.Model.Name)))
                ?? sets.FirstOrDefault(set => set.Any(entry => entry.Present))
                ?? sets.FirstOrDefault()
                ?? [];
        }

        return
        [
            .. tasks.Select(task => usable.Where(entry => entry.Model.Task == task).ToArray())
                .Where(own => own.Length > 0 && !own.Any(entry => entry.Present))
                .Select(own => (own.FirstOrDefault(entry => coming(entry.Model.Name)) ?? own[0]).Model),
        ];
    }

    /// <summary>
    /// The sets of a module with a model choice: its models grouped by the manifest's field. A set is complete when it has a present model of
    /// every task and they are of one version; the one named, if complete, else the first complete, is used.
    /// </summary>
    private static void Choose(Dictionary<string, ModelRole> roles, LibraryEntry[] required, string[] tasks, ModuleModelChoice choice, string? named)
    {
        var sets = new List<(string Name, LibraryEntry[] Members)>();
        foreach (LibraryEntry entry in required)
        {
            if (Field(entry.Model.Entry, choice.By) is not { } name)
            {
                continue;
            }

            int at = sets.FindIndex(set => set.Name == name);
            if (at < 0)
            {
                sets.Add((name, [entry]));
            }
            else
            {
                sets[at] = (name, [.. sets[at].Members, entry]);
            }
        }

        string[] complete = [.. sets.Where(set => Complete(set.Members, tasks)).Select(set => set.Name)];
        string LabelOf(LibraryEntry[] members, string name) => members.Select(member => Field(member.Model.Entry, "title")).FirstOrDefault(title => title is not null) ?? name;
        string? used = complete.Contains(named, StringComparer.Ordinal) ? named : complete.FirstOrDefault();
        foreach ((string name, LibraryEntry[] members) in sets)
        {
            bool whole = complete.Contains(name, StringComparer.Ordinal);
            var set = new ModelSet(choice.Setting, name, LabelOf(members, name), whole);
            foreach (LibraryEntry member in members)
            {
                roles[member.Model.Name] = !whole || !member.Present ? roles[member.Model.Name] with { Set = set }
                    : name == used ? new ModelRole(InUse, null, set)
                    : new ModelRole(Fallback, new ModelChoice(choice.Setting, name, set.Label), set);
            }
        }
    }

    private static bool Complete(LibraryEntry[] members, string[] tasks)
    {
        LibraryEntry[] present = [.. members.Where(member => member.Present)];
        return tasks.All(task => present.Any(member => member.Model.Task == task))
            && present.Select(member => member.Model.Version).Distinct(StringComparer.Ordinal).Count() == 1;
    }

    private static string? Field(JsonObject entry, string key) =>
        entry[key] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}
