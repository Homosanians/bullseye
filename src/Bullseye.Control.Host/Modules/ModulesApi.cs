using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bullseye.Control.Host.Modules;

/// <summary>A module's declared resources: estimates until the module's <c>measured</c> is true.</summary>
public sealed record ModuleBudgetModel(double MemoryMiB, double CpuShare, double GpuSecondsPerHour);

/// <summary>A screen a module adds, and where its menu entry goes: <c>main</c>, <c>settings</c> or <c>none</c>.</summary>
public sealed record ModuleScreenModel(string Id, string Route, string Menu);

/// <summary>Some of a module's own settings at one settings target, as its manifest writes it (schema 2).</summary>
public sealed record ModuleSettingsContributionModel(string Target, string Title, int Order, IReadOnlyList<string> Rows);

/// <summary>What a module knows by name: the title of its row in the filter condition By name, the route of its API that answers them, and the page they are kept on.</summary>
public sealed record ModuleByNameModel(string Label, string Read, string Route);

/// <summary>What a module adds to the additive extension points: its settings contributions, the filter condition kinds it adds, and what it knows by name (null for none).</summary>
public sealed record ModuleContributesModel(IReadOnlyList<ModuleSettingsContributionModel> Settings, IReadOnlyList<string> FilterConditions, ModuleByNameModel? ByName);

/// <summary>A permission the module asked for: its name and its level, <c>normal</c>, <c>sensitive</c> or <c>privileged</c>.</summary>
public sealed record ModulePermissionModel(string Name, string Level);

/// <summary>A table the module writes: in a shared one its rows are those whose <c>module</c> column names it.</summary>
public sealed record ModuleTableModel(string Database, string Table, bool Shared);

/// <summary>
/// Rows of another module that go with a module's data: <paramref name="Count"/> rows of <paramref name="What"/> (<c>enrichments</c>,
/// <c>tier2_jobs</c>), which are <paramref name="Module"/>'s, named <paramref name="ModuleName"/>.
/// </summary>
public sealed record ModuleDataDependentModel(string Module, string ModuleName, string What, int Count);

/// <summary>What deleting a module's data would take with it, said before the confirmation: none for most modules.</summary>
public sealed record ModuleDataModel(IReadOnlyList<ModuleDataDependentModel> Dependents);

/// <summary>
/// One module as the web app sees it. <paramref name="On"/> is on globally or for any camera, and
/// <paramref name="OnCameras"/> names the cameras it is on for whose recordings the user may see (a module's data is read with
/// ViewRecordings, as plate reads are). <paramref name="State"/> is <c>on</c>, <c>off</c>, <c>failed</c> (a manifest that does not
/// pass), <c>unavailable</c> (not available yet: the model catalogue has no model at all of a task its manifest names, so there is
/// nothing to download and it cannot be switched on, whatever its switch holds), <c>no_worker</c> (no worker has
/// the hardware its manifest requires) or <c>needs_models</c> (on, but the model library lacks a present model of a task its
/// manifest names that the catalogue has; never for a module that is off).
/// <paramref name="Worker"/> is the worker it is placed on, null for the box itself (and for a module no worker can run), and
/// <paramref name="Unmet"/> the requirements no worker meets (<c>cpu</c>, <c>intel_gpu</c>, <c>nvidia</c>), empty when placed.
/// <paramref name="Backlog"/> is its queued tier-2 jobs: null until the tier-2 queue exists.
/// The switch is set through the settings API, at the path its <paramref name="Switch"/> names; there is no second way.
/// <paramref name="Contributes"/> is where its settings are drawn; the rest says what Settings › Modules shows of it, with
/// <paramref name="Problems"/> the reasons a failed module's manifest did not pass (empty otherwise).
/// </summary>
public sealed record ModuleModel(
    string Id,
    string Version,
    string Name,
    bool On,
    IReadOnlyList<string> OnCameras,
    bool Licensed,
    string State,
    string? Worker,
    ModuleBudgetModel Budget,
    bool Measured,
    int? Backlog,
    string Switch,
    IReadOnlyList<string> Settings,
    IReadOnlyList<ModuleScreenModel> Screens,
    IReadOnlyList<string> SearchFilters,
    IReadOnlyList<string> EventKinds,
    string ApiPrefix,
    IReadOnlyList<string> SwitchScopes,
    ModuleContributesModel Contributes,
    string LicenceKind,
    string Signing,
    IReadOnlyList<string> Models,
    IReadOnlyList<string> Prefers,
    IReadOnlyList<ModulePermissionModel> Permissions,
    IReadOnlyList<ModuleTableModel> Tables,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Unmet)
{
    /// <summary>
    /// While it is <c>needs_models</c>: each task of its manifest no present model does, with the family the model library lists its
    /// models under, in the manifest's order (the web app links to the library at that family). Empty in every other state, and when
    /// each task has a model but no complete set is in use.
    /// </summary>
    public IReadOnlyList<ModuleMissingModel> MissingModels { get; init; } = [];

    /// <summary>
    /// The download of the models it still needs, on or off: what switching it on would take, and how it stands while it runs. Null when it
    /// needs none, when one of them can only be uploaded, and for a module that cannot run (<c>failed</c>, <c>unavailable</c>, <c>no_worker</c>).
    /// </summary>
    public ModuleModelDownload? ModelDownload { get; init; }
}

/// <summary>The models a module still needs, as one download. It starts only by <c>POST modules/{id}/models</c>, never by the module's switch.</summary>
/// <param name="Size">The bytes of those left to ask for, which <c>POST</c> names as <c>size</c>; while it runs, of all that were asked for.</param>
/// <param name="Done">The bytes so far.</param>
/// <param name="Models">How many models it is.</param>
/// <param name="Running">All of it comes now. While only a part does, the rest is what this says.</param>
/// <param name="Failed">Why the last one failed, as a code (<see cref="Library.LinkEnds"/> or <see cref="Library.LibraryOutcome"/>); null otherwise.</param>
public sealed record ModuleModelDownload(long Size, long Done, int Models, bool Running, string? Failed);

/// <summary>A task a module needs that no installed model does, and the model family the model library lists its models under.</summary>
public sealed record ModuleMissingModel(string Task, string Family);

/// <summary>
/// <c>GET /api/v1/modules</c>: every module and whether it is on, for every signed-in user, since the UI of a module exists only while
/// it is on. <c>POST /api/v1/modules/{id}/models</c>: an admin downloads the models the module still needs, naming the size they were shown; <c>DELETE</c> stops it.
/// <c>DELETE /api/v1/modules/{id}/data</c>: an admin deletes what the module made, only while it is off.
/// </summary>
public static class ModulesApi
{
    public const string StateOn = "on";
    public const string StateOff = "off";
    public const string StateFailed = "failed";
    public const string StateNoWorker = "no_worker";
    public const string StateNeedsModels = "needs_models";
    public const string StateUnavailable = "unavailable";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("modules", (HttpContext context, ModuleRegistry registry, SettingsStore settings, CameraStore cameras, Notifications.DeliveryPipeline delivery,
            ModuleWorkers workers, ModuleData data, Library.ModelLibrary library, Library.ModelDownloads downloads) =>
        {
            Principal viewer = context.Principal()!;
            string[] all = [.. cameras.List().Select(camera => camera.Id)];
            var view = new StoredSettingsView(settings.Snapshot());
            return Results.Ok(Build(registry, view, all, id => AccessControl.Decide(viewer, AccessAction.ViewRecordings, id).Allowed, delivery.FailedModules,
                workers.Current(), data.TablesOf, module => ControlApp.ModelsPresentFor(library, module), module => Available(library, module),
                module => Library.ModelUsage.Missing(library.List(), module),
                module => downloads.Group(module.Id, coming => ToInstall(library, settings, module, coming))));
        })
        .WithName("GetModules").WithTags("Modules")
        .RequireAccess(AccessAction.UseApp)
        .Produces<IReadOnlyList<ModuleModel>>();

        api.MapPost("modules/{id}/models", (string id, long size, HttpContext context, ModuleRegistry registry, SettingsStore settings, Library.ModelLibrary library,
            Library.ModelDownloads downloads) =>
        {
            if (registry.Find(id) is not { } module)
            {
                return Problems.Missing("The module");
            }

            string user = context.SignedInUser()?.Name ?? "An admin";
            IReadOnlyList<string> started = [];
            Library.DownloadStart start = Available(library, module)
                ? downloads.StartGroup(
                    module.Id, ToInstall(library, settings, module, downloads.Runs), size,
                    name => context.Audit(AuditActions.ModelChanged, $"{user} downloaded the model {name}.", target: name), out started)
                : Library.DownloadStart.NoSource;
            // The admin's action is on record at once; each model's outcome follows when its download ends. Asking for what comes already is neither.
            if (start != Library.DownloadStart.Running)
            {
                context.Record(context.Audit(
                    AuditActions.ModelChanged,
                    start == Library.DownloadStart.Started
                        ? $"{user} started the download of the models of {module.Name}: {string.Join(", ", started)}."
                        : $"{user} was refused the download of the models of {module.Name}: {start}.",
                    outcome: start == Library.DownloadStart.Started ? "done" : "refused",
                    target: module.Id));
            }

            return start switch
            {
                Library.DownloadStart.Started or Library.DownloadStart.Running => Results.Accepted(),
                Library.DownloadStart.NoSpace => ModelsApi.Refused(nameof(Library.LibraryOutcome.NoSpace), StatusCodes.Status507InsufficientStorage),
                _ => ModelsApi.Refused(start.ToString()),
            };
        })
        .WithName("DownloadModuleModels").WithTags("Modules")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status507InsufficientStorage);

        api.MapDelete("modules/{id}/models", (string id, HttpContext context, ModuleRegistry registry, SettingsStore settings, Library.ModelLibrary library,
            Library.ModelDownloads downloads) =>
        {
            if (registry.Find(id) is not { } module || !downloads.CancelGroup(ToInstall(library, settings, module, downloads.Runs)))
            {
                return Problems.Missing("The download");
            }

            context.Record(context.Audit(AuditActions.ModelChanged, $"{context.SignedInUser()?.Name ?? "An admin"} stopped the download of the models of {module.Name}.", target: module.Id));
            return Results.NoContent();
        })
        .WithName("StopModuleModelDownload").WithTags("Modules")
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("modules/{id}/data", (string id, ModuleRegistry registry, ModuleData data) =>
            (registry.Find(id) ?? registry.FailedOne(id)?.Manifest) is { } module
                ? Results.Ok(new ModuleDataModel(Dependents(registry, data, module)))
                : Problems.Missing("The module"))
            .WithName("GetModuleData").WithTags("Modules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ModuleDataModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("modules/{id}/data", DeleteData)
            .WithName("DeleteModuleData").WithTags("Modules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IReadOnlyList<Library.CatalogueModel> ToInstall(
        Library.ModelLibrary library, SettingsStore settings, ModuleManifest module, Func<string, bool> coming) =>
        Library.ModelUsage.ToInstall(library.List(), module, ModelsApi.SettingOf(settings), coming);

    /// <summary>
    /// Deletes the module's data by its manifest's tables (only while it is off, so nothing writes while it goes).
    /// <paramref name="confirm"/> is the module's id again, so a stray request deletes nothing. Its settings are kept. Audited.
    /// </summary>
    /// <param name="dependents">How many rows of other modules the confirmation said go with it; needed when there are any.</param>
    private static IResult DeleteData(string id, string? confirm, int? dependents, HttpContext context, ModuleRegistry registry, SettingsStore settings,
        CameraStore cameras, ModuleData data)
    {
        ModuleManifest? accepted = registry.Find(id);
        FailedModule? broken = accepted is null ? registry.FailedOne(id) : null;
        ModuleManifest? module = accepted ?? broken?.Manifest;
        if (module is null)
        {
            return Problems.Missing("The module");
        }

        if (!string.Equals(confirm, id, StringComparison.Ordinal))
        {
            return Problems.Invalid(new FieldError("confirm", "Name the module again to confirm: its data cannot be brought back."));
        }

        // A failed manifest that clashed with a module, or names its id or own tables, would delete that module's rows: never through it.
        if (broken is not null && (broken.Clashed || registry.All.Any(other => SharesData(module, other))))
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ModuleDataShared,
                $"{broken.Name}'s data cannot be told apart",
                "Its manifest names what another module has, so deleting by it would delete that module's data.",
                extensions: new Dictionary<string, object?> { ["module"] = broken.Id });
        }

        // On by the module that writes under this id, failed or not: its data goes only while nothing writes it.
        ModuleManifest live = registry.Find(module.Id) ?? module;
        if (ModuleState.IsOn(live, new StoredSettingsView(settings.Snapshot()), cameras.List().Select(camera => camera.Id)))
        {
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ModuleOn,
                $"{live.Name} is on",
                $"Switch {live.Name} off on every camera first: its data is deleted only while nothing writes it.",
                extensions: new Dictionary<string, object?> { ["module"] = live.Id });
        }

        // Other modules' rows that hang from its data go only when the confirmation said how many (nothing removed silently). They are
        // counted again inside the deletion's transaction: a count that changed since stops it before anything goes.
        ModuleDataDeletion deletion = data.Delete(module, dependents ?? 0);

        // Its identities may be gone: the audit reads their names again (IdentityStore.Cached).
        context.RequestServices.GetService<IdentityStore>()?.ForgetAll();
        if (deletion.Refused)
        {
            IReadOnlyList<ModuleDataDependentModel> now = Named(registry, deletion.Dependents);
            int total = now.Sum(dependent => dependent.Count);
            return Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ModuleDataDependents,
                $"Other modules' data goes with {module.Name}'s",
                $"{total} rows of other modules hang from {module.Name}'s data. Confirm them by their count.",
                extensions: new Dictionary<string, object?> { ["module"] = module.Id, ["dependents"] = now });
        }

        string user = context.SignedInUser()?.Name ?? "-";
        int rows = deletion.Deleted.Values.Sum();
        // Audited whatever the outcome: a database that failed keeps all its rows, one that went before it stays gone.
        context.Record(AuditActions.ModuleDataDeleted, deletion.Failure is null
            ? $"{user} deleted the data of {module.Name}: {rows} rows from {deletion.Deleted.Count} tables. Its settings are kept."
            : $"{user} deleted part of the data of {module.Name}: {rows} rows from {deletion.Deleted.Count} tables; the {deletion.FailedDatabase} database failed and kept its rows.");
        // Each other module whose rows went with it is audited as its own deletion, by the rows actually deleted.
        foreach (IGrouping<string, ModuleDataDependentModel> other in Named(registry, deletion.Dependents).GroupBy(dependent => dependent.Module, StringComparer.Ordinal))
        {
            ModuleDataDependentModel first = other.First();
            string rowsOf = string.Join(", ", other.Select(dependent => $"{dependent.Count} rows of {dependent.What}"));
            context.Record(AuditActions.ModuleDataDeleted, $"{user} deleted data of {first.ModuleName} with the data of {module.Name}: {rowsOf}.");
        }

        if (deletion.Failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(deletion.Failure).Throw();
        }

        return Results.NoContent();
    }

    /// <summary>What of other modules goes with the module's data, each with the name of the module whose rows they are.</summary>
    private static IReadOnlyList<ModuleDataDependentModel> Dependents(ModuleRegistry registry, ModuleData data, ModuleManifest module) =>
        Named(registry, data.DependentsOf(module));

    private static IReadOnlyList<ModuleDataDependentModel> Named(ModuleRegistry registry, IEnumerable<ModuleDataDependent> dependents) =>
    [
        .. dependents.Select(dependent => new ModuleDataDependentModel(
            dependent.Module, registry.Find(dependent.Module)?.Name ?? dependent.Module, dependent.What, dependent.Count)),
    ];

    /// <summary>Whether a failed manifest names another module's data: its id, or one of its own tables.</summary>
    private static bool SharesData(ModuleManifest module, ModuleManifest other) =>
        string.Equals(module.Id, other.Id, StringComparison.Ordinal)
        || module.Tables.Any(table => !table.Shared && other.Tables.Any(theirs => !theirs.Shared && theirs.Database == table.Database && theirs.Table == table.Table));

    /// <param name="failed">The modules cut off by a breaker (a delivery step that kept failing): their state is <c>failed</c>.</param>
    /// <param name="workers">The workers to place the modules on; null for the box's own as known without its word, one CPU.</param>
    /// <param name="tablesOf">The tables a module's data is in (<see cref="ModuleData.TablesOf"/>); null for its manifest's alone.</param>
    /// <param name="modelsPresent">Whether the model library has every model a module needs; null: all present.</param>
    /// <param name="modelsCatalogued">Whether a module is available (<see cref="Available(Library.ModelLibrary, ModuleManifest)"/>): not coming later, and the model catalogue has a model of every task it needs; null: all.</param>
    /// <param name="missingModels">The tasks a module lacks a present model of, with their families (<see cref="Library.ModelUsage.Missing"/>); asked only while it needs models; null: none named.</param>
    /// <param name="download">How the download of what a module still needs stands; asked only of a module that can run; null: none.</param>
    internal static IReadOnlyList<ModuleModel> Build(
        ModuleRegistry registry, ISettingsView settings, IReadOnlyList<string> cameras, Func<string, bool> sees, IReadOnlySet<string>? failed = null,
        IReadOnlyList<ModuleWorker>? workers = null, Func<ModuleManifest, IReadOnlyList<ModuleTable>>? tablesOf = null,
        Func<ModuleManifest, bool>? modelsPresent = null, Func<ModuleManifest, bool>? modelsCatalogued = null,
        Func<ModuleManifest, IReadOnlyList<(string Task, string Family)>>? missingModels = null,
        Func<ModuleManifest, Library.GroupProgress?>? download = null) =>
    [
        .. registry.All.Select(module =>
        {
            bool licensed = ModuleLicence.IsGranted(module.Id);
            bool on = ModuleState.IsOn(module, settings, cameras);
            ModulePlace place = ModulePlacement.Place(module.Placement, workers ?? [ModuleWorker.LocalCpu]);
            string state = failed?.Contains(module.Id) == true ? StateFailed
                : modelsCatalogued?.Invoke(module) == false ? StateUnavailable
                : place.Worker is null ? StateNoWorker
                : !(on && licensed) ? StateOff
                : modelsPresent?.Invoke(module) == false ? StateNeedsModels
                : StateOn;
            return Model(module, module.Id, module.Name, on, [.. ModuleState.OnCameras(module, settings, cameras).Where(sees)], licensed, state, [])
                with
                {
                    Worker = place.Worker == ModuleWorker.LocalId ? null : place.Worker,
                    Unmet = place.Unmet,
                    Tables = [.. (tablesOf?.Invoke(module) ?? module.Tables).Select(table => new ModuleTableModel(table.Database, table.Table, table.Shared))],
                    MissingModels = state == StateNeedsModels
                        ? [.. (missingModels?.Invoke(module) ?? []).Select(need => new ModuleMissingModel(need.Task, need.Family))]
                        : [],
                    ModelDownload = state is StateOff or StateNeedsModels or StateOn && download?.Invoke(module) is { } now
                        ? new ModuleModelDownload(now.Size, now.Done, now.Models, now.Running, now.Failed)
                        : null,
                };
        }),
        // A failed module owns nothing the web app draws: no switch, no contributions (another module may hold the same paths).
        .. registry.Failed.Select(broken => broken.Manifest is { } manifest
            ? Model(manifest, broken.Id, broken.Name, false, [], ModuleLicence.IsGranted(broken.Id), StateFailed, broken.Problems)
                with { Switch = string.Empty, Contributes = new ModuleContributesModel([], [], null) }
            : Unreadable(broken)),
    ];

    /// <summary>
    /// Whether the module is available (no switch without a working feature behind it): its manifest does not mark it
    /// <see cref="ModuleManifest.ComingLater"/>, and the catalogue has a model of every task it names (<see cref="ModelsCatalogued(Library.ModelLibrary, ModuleManifest)"/>).
    /// Not available, it reads <see cref="StateUnavailable"/> ("Coming later"), cannot be switched on, and starts nothing, whatever files
    /// the library holds.
    /// </summary>
    public static bool Available(Library.ModelLibrary library, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(library);
        return Available(library.Catalogue, module);
    }

    /// <summary>Whether the module is available against this catalogue (<see cref="Available(Library.ModelLibrary, ModuleManifest)"/>).</summary>
    public static bool Available(Library.ModelCatalogue catalogue, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return !module.ComingLater && ModelsCatalogued(catalogue, module);
    }

    /// <summary>
    /// Whether the model catalogue has a model of every task the module names, downloaded or not: a module with a task nothing in the
    /// catalogue does is not available yet (<see cref="StateUnavailable"/>), since there is nothing to download. Read from the catalogue
    /// alone, with no look at the library's files, as the module gate asks it on every write.
    /// </summary>
    public static bool ModelsCatalogued(Library.ModelLibrary library, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(library);
        return ModelsCatalogued(library.Catalogue, module);
    }

    /// <summary>Whether the catalogue has a model of every task the module names (<see cref="ModelsCatalogued(Library.ModelLibrary, ModuleManifest)"/>).</summary>
    public static bool ModelsCatalogued(Library.ModelCatalogue catalogue, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(module);
        return module.Models.All(task => catalogue.Models.Any(model => model.Task == task));
    }

    /// <summary>
    /// The refusal of a change that switches on a module that is not available yet (<see cref="Available(Library.ModelLibrary, ModuleManifest)"/>), as the switch's
    /// field error; null when the change switches none on. Switching one off is always allowed.
    /// </summary>
    public static FieldError? UnavailableSwitch(IReadOnlyDictionary<string, System.Text.Json.JsonElement> values, ModuleRegistry? registry, Library.ModelLibrary? library)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (registry is null || library is null)
        {
            return null;
        }

        foreach (ModuleManifest module in registry.All)
        {
            if (values.TryGetValue(module.Switch.Setting, out System.Text.Json.JsonElement value) && value.ValueKind == System.Text.Json.JsonValueKind.True
                && !Available(library, module))
            {
                return new FieldError(module.Switch.Setting, module.ComingLater
                    ? $"{module.Name} is not available yet: it comes in a later release."
                    : $"{module.Name} is not available yet: there are no models for it to run.");
            }
        }

        return null;
    }

    private static ModuleModel Model(ModuleManifest module, string id, string name, bool on, IReadOnlyList<string> onCameras, bool licensed, string state,
        IReadOnlyList<string> problems) => new(
        id,
        module.Version,
        name,
        on,
        onCameras,
        licensed,
        state,
        null,
        new ModuleBudgetModel(module.Budget.MemoryMiB, module.Budget.CpuShare, module.Budget.GpuSecondsPerHour),
        module.Budget.Measured,
        null,
        module.Switch.Setting,
        module.Settings,
        [.. module.Screens.Select(screen => new ModuleScreenModel(screen.Id, screen.Route, screen.Menu))],
        module.SearchFilters,
        module.EventKinds,
        module.ApiPrefix,
        module.Switch.Scopes,
        new ModuleContributesModel([.. module.Contributes.Settings.Select(contribution =>
            new ModuleSettingsContributionModel(contribution.Target, contribution.Title, contribution.Order, contribution.Rows))], module.Contributes.FilterConditions,
            module.Contributes.ByName is { } known ? new ModuleByNameModel(known.Label, known.Read, known.Route) : null),
        module.Licence.Kind,
        module.Signing,
        module.Models,
        module.Placement.Prefers,
        [.. module.Permissions.Select(permission => new ModulePermissionModel(permission.Name, permission.Level))],
        [.. module.Tables.Select(table => new ModuleTableModel(table.Database, table.Table, table.Shared))],
        problems,
        []);

    /// <summary>A module whose manifest could not be read: its name, failed, and nothing else.</summary>
    private static ModuleModel Unreadable(FailedModule failed) => new(
        failed.Id, "0.0.0", failed.Name, false, [], false, StateFailed, null, new ModuleBudgetModel(0, 0, 0), false, null, string.Empty,
        [], [], [], [], string.Empty, [], new ModuleContributesModel([], [], null), "free", "unsigned", [], [], [], [], failed.Problems, []);
}
