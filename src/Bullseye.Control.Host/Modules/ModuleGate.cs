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
    /// while one is. Null when every kind is free to use. <paramref name="kept"/>: the lists and the known things the stored filter names already
    /// (<see cref="NamedIn"/>), not asked again.
    /// </summary>
    public static FieldError? ConditionsRefusal(IServiceProvider services, Domain.Filters.FilterConditions? conditions, IReadOnlyList<string>? kept = null) =>
        ConditionsOff(services, conditions, kept)?.Error;

    /// <summary>
    /// <see cref="ConditionsRefusal"/> with the module that is off: that of a list or a known thing it names, or the first that offers the
    /// condition (null when none does). Search answers it as <see cref="Problems.ModuleOff"/>, naming the module, so the page can say the module
    /// is off and link to it instead of blaming what was typed. It names a module, so a known thing the asker is not <paramref name="shown"/>
    /// is taken for one that is none (null: they are shown every one, or have been refused it already).
    /// </summary>
    public static (FieldError Error, ModuleManifest? Module)? ConditionsOff(IServiceProvider services, Domain.Filters.FilterConditions? conditions,
        IReadOnlyList<string>? kept = null, Func<string, bool>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (conditions is null || services.GetService<ModuleRegistry>() is not { } registry)
        {
            return null;
        }

        // Several modules offer these kinds: what one names needs its own module on. A kind that names only what the stored filter had is kept as
        // it is, whatever is off.
        var keptKinds = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string kind, string what, IReadOnlyList<string> named, Func<string, string?> ownerOf) in new (string, string, IReadOnlyList<string>, Func<string, string?>)[]
        {
            (Domain.Filters.ListMatchCondition.Name, "a list", Domain.Filters.ListMatchCondition.Named(conditions.All), id => services.GetService<ListStore>()?.Get(id)?.Module),
            (Domain.Filters.IdentityMatchCondition.Name, "someone or something known", Domain.Filters.IdentityMatchCondition.Named(conditions.All), id => shown?.Invoke(id) == false ? null : services.GetService<IdentityStore>()?.Get(id)?.Module),
        })
        {
            string?[] owners = [.. Asked(named, kept).Select(ownerOf)];
            if (named.Count > 0 && owners.Length == 0)
            {
                keptKinds.Add(kind);
            }
            else if (owners.All(owner => owner is not null)
                && owners.OfType<string>().Distinct(StringComparer.Ordinal).Select(registry.Find).FirstOrDefault(module => module is not null && !IsOn(services, registry, module)) is { } off)
            {
                return (new FieldError("conditions", $"The condition {kind} names {what} of {off.Name}, which needs switching on for a camera first."), off);
            }
        }

        foreach (string kind in KindsOf(conditions).Where(kind => ModuleContributions.FilterConditionKinds.Contains(kind) && !keptKinds.Contains(kind)))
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
    /// The refusal of filter conditions whose kind a module contributes for a user below view on that module's feature (its manifest's
    /// <c>userAccess</c>; permissions layer 1): the 403 of <see cref="Access.FeatureRefusal"/>, logged and audited. Null when every one is
    /// allowed (<see cref="FeatureNotViewed(Domain.Access.Principal?, Domain.Filters.FilterConditions?, ModuleRegistry, FilterReading, ConditionUse, IReadOnlyList{string}?)"/>).
    /// </summary>
    public static IResult? ConditionsFeatureRefusal(HttpContext context, Domain.Filters.FilterConditions? conditions, ConditionUse use, IReadOnlyList<string>? kept = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (conditions is null || context.RequestServices.GetService<ModuleRegistry>() is not { } registry)
        {
            return null;
        }

        return FeatureNotViewed(context.Principal(), conditions, registry, FilterReading.Of(context.RequestServices), use, kept) is { } feature
            ? Access.FeatureRefusal(context, feature, Domain.Access.FeatureLevel.View)
            : null;
    }

    /// <summary>Every condition kind a filter's conditions use, those inside an any-of too.</summary>
    public static IEnumerable<string> KindsOf(Domain.Filters.FilterConditions? conditions) =>
        conditions is null ? [] : Kinds(conditions.All).Distinct(StringComparer.Ordinal);

    /// <summary>The ids of the lists and of the known things a filter's conditions name, those inside an any-of too.</summary>
    public static IReadOnlyList<string> NamedIn(Domain.Filters.FilterConditions? conditions) =>
        conditions is null ? [] : [.. Domain.Filters.ListMatchCondition.Named(conditions.All), .. Domain.Filters.IdentityMatchCondition.Named(conditions.All)];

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
    /// The first module feature that <paramref name="who"/> does not view among those a filter's conditions need for this
    /// <paramref name="use"/> of them; null when every condition is allowed. What a filter names (its lists, the known things, an unknown face) is
    /// never asked of a filter that is read, since the reader is shown only what is theirs of it (<see cref="FilterReading"/>); any other kind a
    /// module offers (a read's text) is. A list written needs the feature of the module whose list it is (one of no known module, of every module
    /// with lists), <paramref name="kept"/> ones not asked again: someone who lost one still changes the rest of their filter.
    /// </summary>
    public static Domain.Access.UserFeature? FeatureNotViewed(Domain.Access.Principal? who, Domain.Filters.FilterConditions? conditions, ModuleRegistry registry,
        FilterReading reading, ConditionUse use, IReadOnlyList<string>? kept = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(reading);
        if (conditions is null)
        {
            return null;
        }

        if (use == ConditionUse.Written && Asked(Domain.Filters.ListMatchCondition.Named(conditions.All), kept).SelectMany(reading.ModulesOfList)
            .Select(module => FeatureOfModuleNotViewed(who, module, registry)).FirstOrDefault(feature => feature is not null) is { } notViewed)
        {
            return notViewed;
        }

        IEnumerable<string> kinds = KindsOf(conditions);
        return FeatureNotViewed(who, use switch
        {
            ConditionUse.Read => kinds.Except([Domain.Filters.ListMatchCondition.Name, Domain.Filters.IdentityMatchCondition.Name, Domain.Filters.UnknownFaceCondition.Name], StringComparer.Ordinal),
            ConditionUse.Written => kinds.Where(kind => !NamesOnlyKept(conditions, kind, kept)),
            _ => kinds,
        }, registry);
    }

    /// <summary>Whether every list, or every known thing, a kind names in these conditions is one the stored filter names already.</summary>
    private static bool NamesOnlyKept(Domain.Filters.FilterConditions conditions, string kind, IReadOnlyList<string>? kept)
    {
        IReadOnlyList<string> named = kind switch
        {
            Domain.Filters.ListMatchCondition.Name => Domain.Filters.ListMatchCondition.Named(conditions.All),
            Domain.Filters.IdentityMatchCondition.Name => Domain.Filters.IdentityMatchCondition.Named(conditions.All),
            _ => [],
        };
        return named.Count > 0 && !Asked(named, kept).Any();
    }

    /// <summary>What is named, less what the stored filter names already.</summary>
    private static IEnumerable<string> Asked(IReadOnlyList<string> named, IReadOnlyList<string>? kept) => named.Where(id => kept?.Contains(id, StringComparer.Ordinal) != true);

    /// <summary>
    /// The feature of a module when <paramref name="who"/> does not view it (permissions layer 1); null when they do, or when the module
    /// declares no feature.
    /// </summary>
    public static Domain.Access.UserFeature? FeatureOfModuleNotViewed(Domain.Access.Principal? who, string module, ModuleRegistry registry)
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

/// <summary>What a person does with filter conditions, and so what they are asked for (<see cref="ModuleGate.ConditionsFeatureRefusal"/>).</summary>
public enum ConditionUse
{
    /// <summary>They write them into a filter: every list they add is of a module they view.</summary>
    Written,

    /// <summary>They ask Search for them by its own words: they view a module that offers each kind, and find only what is theirs.</summary>
    Asked,

    /// <summary>A filter, saved or a draft, is read for them (the feed, Search, a preview, the explain view, a notice): they find only what is theirs.</summary>
    Read,
}

/// <summary>The stored setting layers as <see cref="ISettingsView"/>: one snapshot, so every camera is read from the same save.</summary>
public sealed class StoredSettingsView(StoredSettings stored) : ISettingsView
{
    public EffectiveSettings GlobalSettings() => stored.ResolveGlobal().Settings;

    public EffectiveSettings CameraSettings(string cameraId) => stored.Resolve(cameraId).Settings;
}
