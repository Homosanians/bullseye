using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The one module check on a module's API section. While a module is off on every camera (or its licence is not granted),
/// a write under its prefix answers 409 <see cref="Problems.ModuleOff"/>; its reads always answer, since its data is kept until
/// deleted, and so does a route marked <see cref="AnswersWhileModuleOff"/> (its delete-all). It goes by the request's path, so a
/// module's route needs nothing of its own to be gated. It runs after the session gate: a request with no session is 401 first.
/// The route's own access check comes first as well: a request the route would refuse (403, or 404 for a hidden camera) is passed
/// on to that route's filter, which refuses, logs and audits it as always; only a permitted write to a module that is off is 409.
/// </summary>
public static class ModuleGate
{
    /// <summary>Gates every request under a module's API prefix.</summary>
    public static IApplicationBuilder UseModuleGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Holds(context) is { } module)
        {
            await Problems.Of(
                StatusCodes.Status409Conflict,
                Problems.ModuleOff,
                $"{module.Name} is off",
                $"Switch {module.Name} on for a camera to change its data. Its data is kept and can still be read or deleted.",
                extensions: new Dictionary<string, object?> { ["module"] = module.Id }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });

    /// <summary>Marks a module's route that answers while the module is off: its delete-all ("delete everything this module made").</summary>
    public static RouteHandlerBuilder AnswersWhileModuleOff(this RouteHandlerBuilder route) =>
        route.WithMetadata(new AnswersWhileOffMetadata());

    /// <summary>The module that refuses this request, or null when it goes on.</summary>
    private static ModuleManifest? Holds(HttpContext context)
    {
        if (IsRead(context.Request.Method) || context.GetEndpoint()?.Metadata.GetMetadata<AnswersWhileOffMetadata>() is not null)
        {
            return null;
        }

        ModuleRegistry? registry = context.RequestServices.GetService<ModuleRegistry>();
        if (registry?.OwnerOf(context.Request.Path) is not { } module || RouteRefuses(context))
        {
            return null;
        }

        return IsOn(context.RequestServices, registry, module) ? null : module;
    }

    /// <summary>
    /// Whether a module is on now: not failed, its licence granted, available (<see cref="ModulesApi.Available(Library.ModelLibrary, ModuleManifest)"/>: catalogued, not coming later), and switched
    /// on for a camera (or globally).
    /// </summary>
    public static bool IsOn(IServiceProvider services, ModuleRegistry registry, ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(module);
        if (registry.IsFailed(module) || !ModuleLicence.IsGranted(module.Id)
            || (services.GetService<Library.ModelLibrary>() is { } library && !ModulesApi.Available(library, module)))
        {
            return false;
        }

        SettingsStore settings = services.GetRequiredService<SettingsStore>();
        CameraStore cameras = services.GetRequiredService<CameraStore>();
        return ModuleState.IsOn(module, new StoredSettingsView(settings.Snapshot()), cameras.List().Select(camera => camera.Id));
    }

    /// <summary>
    /// The refusal of filter conditions that use a kind a module contributes (<see cref="ModuleContributions.FilterConditions"/>, such as
    /// <c>list_match</c>) while no module contributing it is on: such a condition is offered, and accepted in a filter that is written, only
    /// while one is. Null when every kind is free to use. <paramref name="keptLists"/>: the lists the stored filter names already, not asked again.
    /// </summary>
    public static FieldError? ConditionsRefusal(IServiceProvider services, Domain.Filters.FilterConditions? conditions, IReadOnlyList<string>? keptLists = null) =>
        ConditionsOff(services, conditions, keptLists)?.Error;

    /// <summary>
    /// <see cref="ConditionsRefusal"/> with the module that is off: the list's own module, or the first that offers the condition (null
    /// when none does). Search answers it as <see cref="Problems.ModuleOff"/>, naming the module, so the page can say the module is off
    /// and link to it instead of blaming what was typed.
    /// </summary>
    public static (FieldError Error, ModuleManifest? Module)? ConditionsOff(IServiceProvider services, Domain.Filters.FilterConditions? conditions,
        IReadOnlyList<string>? keptLists = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (conditions is null || services.GetService<ModuleRegistry>() is not { } registry)
        {
            return null;
        }

        // A list_match on known lists needs each list's own module on (PR 458): plates and faces both offer the kind.
        string[] named = [.. Asked(conditions, keptLists)];
        string?[] owners = [.. named.Select(id => services.GetService<ListStore>()?.Get(id)?.Module)];
        if (named.Length > 0 && owners.All(owner => owner is not null))
        {
            foreach (string owner in owners.OfType<string>().Distinct(StringComparer.Ordinal))
            {
                if (registry.Find(owner) is { } module && !IsOn(services, registry, module))
                {
                    return (new FieldError("conditions", $"The condition {Domain.Filters.ListMatchCondition.Name} names a list of {module.Name}, which needs switching on for a camera first."), module);
                }
            }
        }

        // A list_match that names only lists the stored filter had is kept as it is, whatever is off.
        bool keptOnly = named.Length == 0 && Domain.Filters.ListMatchCondition.Named(conditions.All).Count > 0;
        foreach (string kind in Kinds(conditions.All).Where(ModuleContributions.FilterConditionKinds.Contains).Distinct(StringComparer.Ordinal)
            .Where(kind => !(keptOnly && kind == Domain.Filters.ListMatchCondition.Name)))
        {
            ModuleManifest[] givers = [.. registry.All.Where(module => module.Contributes.FilterConditions.Contains(kind, StringComparer.Ordinal))];
            if (!givers.Any(module => IsOn(services, registry, module)))
            {
                string names = givers.Length == 0 ? "a module that offers it" : string.Join(" or ", givers.Select(module => module.Name));
                return (new FieldError("conditions", $"The condition {kind} needs {names} switched on for a camera first."), givers.FirstOrDefault());
            }
        }

        return null;
    }

    /// <summary>
    /// The refusal of filter conditions whose kind a module contributes (its reads' <c>text_match</c>, its lists' <c>list_match</c>) for a
    /// user below view on that module's feature (its manifest's <c>userAccess</c>; permissions layer 1): the 403 of
    /// <see cref="Access.FeatureRefusal"/>, logged and audited. A kind is allowed when the user views the feature of one module that
    /// contributes it, or when one contributing module declares no feature. Null when every kind is allowed. The core names no module.
    /// <paramref name="reading"/>: a filter read for its user (the feed, Search's <c>filter=</c>, a preview, the explain view), not written;
    /// its face conditions are then never refused, as they are read through the reader's own access (<see cref="FaceConditionReaders"/>):
    /// a saved filter whose owner lost the faces access keeps working and finds no face. Its lists are read the same way (<see cref="FilterReading"/>)
    /// as long as they may view one of them. <paramref name="keptLists"/>: the lists the stored filter names already, not asked again when it is
    /// written: someone who lost one still changes the rest of their filter. <paramref name="cutLists"/>: a draft that is only previewed, whose
    /// lists are read as a saved filter's are.
    /// </summary>
    public static IResult? ConditionsFeatureRefusal(HttpContext context, Domain.Filters.FilterConditions? conditions, bool reading = false, IReadOnlyList<string>? keptLists = null,
        bool cutLists = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (conditions is null || context.RequestServices.GetService<ModuleRegistry>() is not { } registry)
        {
            return null;
        }

        return FeatureNotViewed(context.Principal(), conditions, registry, context.RequestServices.GetService<ListStore>(), reading, keptLists, cutLists) is { } feature
            ? Access.FeatureRefusal(context, feature, Domain.Access.FeatureLevel.View)
            : null;
    }

    /// <summary>Every condition kind a filter's conditions use, those inside an any-of too.</summary>
    public static IEnumerable<string> KindsOf(Domain.Filters.FilterConditions? conditions) =>
        conditions is null ? [] : Kinds(conditions.All).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The first module feature that <paramref name="who"/> does not view among those of the modules contributing <paramref name="kinds"/>
    /// (a kind is allowed when one contributing module's feature is viewed, or one contributing module declares none); null when every kind
    /// is allowed. The one rule for Search, filters and notices (permissions layer 1); it names no module.
    /// </summary>
    public static Domain.Access.UserFeature? FeatureNotViewed(Domain.Access.Principal? who, IEnumerable<string> kinds, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(registry);
        foreach (string kind in kinds.Where(ModuleContributions.FilterConditionKinds.Contains).Distinct(StringComparer.Ordinal))
        {
            ModuleManifest[] givers = [.. registry.All.Where(module => module.Contributes.FilterConditions.Contains(kind, StringComparer.Ordinal))];
            if (givers.Length == 0 || givers.Any(module => module.UserAccess is null))
            {
                continue;
            }

            Domain.Access.UserFeature[] features = [.. givers.Select(module => module.UserAccess!.ToFeature())];
            if (!features.Any(feature => Domain.Access.AccessControl.DecideFeature(who, feature, Domain.Access.FeatureLevel.View).Allowed))
            {
                return features[0];
            }
        }

        return null;
    }

    /// <summary>
    /// The first module feature that <paramref name="who"/> does not view among those a filter's conditions need (permissions layer 1): a
    /// <c>list_match</c> by the modules whose lists it names (faces and plates both offer the kind, and a plate list must never be
    /// told to a user who may not view plates because faces offers it too); every other kind by the modules offering it. A list whose module
    /// is not known (gone, never there, or no <paramref name="lists"/>) needs the feature of every module offering <c>list_match</c> that
    /// declares one. Null when every condition is allowed. <paramref name="reading"/>: the face conditions are left out, read through the
    /// reader's own access instead (<see cref="FaceConditionReaders"/>), and so are the lists while one of them is allowed (<see cref="Domain.Filters.ListScope"/>).
    /// </summary>
    public static Domain.Access.UserFeature? FeatureNotViewed(Domain.Access.Principal? who, Domain.Filters.FilterConditions? conditions, ModuleRegistry registry,
        ListStore? lists, bool reading = false, IReadOnlyList<string>? keptLists = null, bool cutLists = false)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (conditions is null)
        {
            return null;
        }

        Domain.Access.UserFeature?[] refusals = [.. Asked(conditions, keptLists).Select(id => ListNotViewed(who, id, registry, lists))];
        if (refusals.FirstOrDefault(feature => feature is not null) is { } notViewed && !((reading || cutLists) && refusals.Any(feature => feature is null)))
        {
            return notViewed;
        }

        return FeatureNotViewed(who, KindsOf(conditions).Where(kind => kind != Domain.Filters.ListMatchCondition.Name
            && !(reading && kind is Domain.Filters.IdentityMatchCondition.Name or Domain.Filters.UnknownFaceCondition.Name)), registry);
    }

    /// <summary>
    /// The feature <paramref name="who"/> would need to view this list and does not: its module's, or, of a list whose module is not known (gone,
    /// or no <paramref name="lists"/>), that of any module that has lists. Null when they may view it.
    /// </summary>
    public static Domain.Access.UserFeature? ListNotViewed(Domain.Access.Principal? who, string listId, ModuleRegistry registry, ListStore? lists)
    {
        ArgumentNullException.ThrowIfNull(listId);
        ArgumentNullException.ThrowIfNull(registry);
        return ModulesOfList(listId, registry, lists).Select(module => ListFeatureNotViewed(who, module, registry)).FirstOrDefault(feature => feature is not null);
    }

    /// <summary>
    /// The modules whose rules decide who reads a list: its own, or, of a list whose module is not known (gone, or no <paramref name="lists"/>),
    /// every module that has lists, so that deleting a list never shows its old matches to anyone new.
    /// </summary>
    public static IReadOnlyList<string> ModulesOfList(string listId, ModuleRegistry registry, ListStore? lists)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return lists?.Get(listId)?.Module is { } owner
            ? [owner]
            : [.. registry.All.Where(module => module.Contributes.FilterConditions.Contains(Domain.Filters.ListMatchCondition.Name, StringComparer.Ordinal)).Select(module => module.Id)];
    }

    /// <summary>The lists the conditions name, less those the stored filter names already.</summary>
    private static IEnumerable<string> Asked(Domain.Filters.FilterConditions conditions, IReadOnlyList<string>? keptLists) =>
        Domain.Filters.ListMatchCondition.Named(conditions.All).Where(id => keptLists?.Contains(id, StringComparer.Ordinal) != true);

    /// <summary>
    /// The feature of the module whose list a match is of, when <paramref name="who"/> does not view it (permissions layer 1); null when they
    /// do, or when the module declares no feature.
    /// </summary>
    public static Domain.Access.UserFeature? ListFeatureNotViewed(Domain.Access.Principal? who, string module, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(registry);
        return registry.Find(module)?.UserAccess?.ToFeature() is { } feature
            && !Domain.Access.AccessControl.DecideFeature(who, feature, Domain.Access.FeatureLevel.View).Allowed
                ? feature
                : null;
    }

    private static IEnumerable<string> Kinds(IEnumerable<Domain.Filters.FilterCondition> conditions) =>
        conditions.SelectMany(condition => condition is Domain.Filters.AnyOfCondition anyOf
            ? anyOf.Groups.SelectMany(Kinds).Prepend(condition.Kind)
            : [condition.Kind]);

    /// <summary>
    /// Whether the route's access filter (<see cref="Access.RequireAccess"/> or <see cref="Access.RequireCameraAccess"/>) would refuse
    /// this request. The same decision without its side effects: the filter itself refuses, logs and audits once the gate lets it on.
    /// </summary>
    private static bool RouteRefuses(HttpContext context)
    {
        EndpointMetadataCollection? metadata = context.GetEndpoint()?.Metadata;
        if (metadata?.GetMetadata<Access.ActionMetadata>() is not { } stated)
        {
            return false;
        }

        // A token's request has no session's user: it is judged as the token, or its change would pass a module that is off.
        if ((context.TokenPrincipal() ?? context.Principal()) is not { } principal)
        {
            return true;
        }

        if (metadata.GetMetadata<Access.FeatureMetadata>() is { } feature && !AccessControl.DecideFeature(principal, feature.Feature, feature.Level).Allowed)
        {
            return true;
        }

        AccessAction action = stated.Action;
        string? cameraId = AccessControl.ConcernsCamera(action) ? context.GetRouteValue("id") as string : null;
        if (metadata.GetMetadata<Access.HidesCameraMetadata>() is not { } hides)
        {
            return !AccessControl.Decide(principal, action, cameraId).Allowed;
        }

        bool known = cameraId is not null && CameraIds.IsCanonical(cameraId)
            && context.RequestServices.GetRequiredService<CameraStore>().Find(cameraId) is not null;
        bool allowed = known
            && AccessControl.Decide(principal, AccessAction.ViewLive, cameraId).Allowed
            && (AccessControl.Decide(principal, action, cameraId).Allowed
                || (hides.Alternative is { } alternative && AccessControl.Decide(principal, alternative, cameraId).Allowed));
        return !allowed;
    }

    private static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private sealed class AnswersWhileOffMetadata;
}

/// <summary>The stored setting layers as <see cref="ISettingsView"/>: one snapshot, so every camera is read from the same save.</summary>
public sealed class StoredSettingsView(StoredSettings stored) : ISettingsView
{
    public EffectiveSettings GlobalSettings() => stored.ResolveGlobal().Settings;

    public EffectiveSettings CameraSettings(string cameraId) => stored.Resolve(cameraId).Settings;
}
