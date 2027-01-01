using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// A saved filter, or what Search asks, as one person reads it, wherever its events are shown to them (the feed, Search, a preview, a count, the
/// explain view) and wherever they are told of one (a notice). The one rule for every list and known thing a filter names: it is read by who
/// views its module's feature, on the cameras that module's own rule allows (<see cref="ListReaders"/>); one that is gone, whose module is not
/// known any more, by who may read it in every module that offers the condition, so that deleting it never shows its old matches to anyone new.
/// An unknown face is of no one, and is read by the rule of any module that offers it. The rest is cut out, never refused and never told. The
/// core names no module.
/// </summary>
public sealed class FilterReading(ModuleRegistry? registry, ListReaders? rules, ListStore? lists, IdentityStore? identities)
{
    /// <summary>The one answer to a known thing one is not shown and to one that is none, so it never tells who or what is known.</summary>
    public const string NotFound = "One of those named was not found.";

    /// <summary>The rules of the host's modules.</summary>
    public static FilterReading Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new FilterReading(services.GetService<ModuleRegistry>(), services.GetService<ListReaders>(), services.GetService<ListStore>(), services.GetService<IdentityStore>());
    }

    /// <summary>The filter as <paramref name="who"/> reads it.</summary>
    public static Filter For(IServiceProvider services, Filter filter, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Conditions is { } conditions ? filter with { Conditions = For(services, conditions, who, cameras) } : filter;
    }

    /// <summary>The conditions as <paramref name="who"/> reads them; null stays null.</summary>
    public static FilterConditions? For(IServiceProvider services, FilterConditions? conditions, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        return conditions is null || !Cuts(conditions) ? conditions : Of(services).Within(conditions, who, [.. cameras.List().Select(camera => camera.Id)]);
    }

    /// <summary>The conditions as <paramref name="who"/> reads them on <paramref name="cameras"/>, all there are or the one of the event asked about.</summary>
    public FilterConditions Within(FilterConditions conditions, Principal? who, IReadOnlyList<string?> cameras)
    {
        return FilterScope.Within(conditions, new FilterSight(
            id => OnAll(ModulesOfList(id)),
            id => OnAll(ModulesOfNamed(id)),
            () => On(camera => ReadsUnknown(who, camera))));

        // Whose it is is looked up once, not for each camera.
        IReadOnlySet<string>? OnAll(IReadOnlyList<string> modules) => On(camera => ReadsAll(who, modules, camera));

        // Null, every camera, while no rule refuses one: a removed camera's old matches too.
        IReadOnlySet<string>? On(Func<string?, bool> reads)
        {
            IReadOnlyList<string?> asked = cameras.Count > 0 ? cameras : [null];
            string?[] read = [.. asked.Where(reads)];
            return read.Length == asked.Count ? null : read.OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>Whether <paramref name="who"/> may read a match of the list <paramref name="listId"/> on this camera.</summary>
    public bool ReadsList(Principal? who, string listId, string? cameraId) => ReadsAll(who, ModulesOfList(listId), cameraId);

    /// <summary>Whether <paramref name="who"/> may read that <paramref name="identityId"/> was seen on this camera.</summary>
    public bool ReadsNamed(Principal? who, string identityId, string? cameraId) => ReadsAll(who, ModulesOfNamed(identityId), cameraId);

    /// <summary>Whether <paramref name="who"/> may read a face of no known person on this camera.</summary>
    public bool ReadsUnknown(Principal? who, string? cameraId) => Offering(UnknownFaceCondition.Name).Any(module => Reads(who, module, cameraId));

    /// <summary>
    /// Whether <paramref name="who"/> may read what <paramref name="module"/> knows of an event on this camera: they view its feature, and its own
    /// rule, if it has one, does not refuse them.
    /// </summary>
    public bool Reads(Principal? who, string module, string? cameraId) =>
        (registry is null || ModuleGate.FeatureOfModuleNotViewed(who, module, registry) is null) && rules?.Refuses(who, module, cameraId) != true;

    /// <summary>The module whose rule decides who reads a list: its own; of one that is gone, every module that has lists.</summary>
    public IReadOnlyList<string> ModulesOfList(string listId) => OwnerOr(lists?.Get(listId)?.Module, ListMatchCondition.Name);

    /// <summary>The module whose rule decides who reads a known thing: its own; of one that is gone, every module that offers to name one.</summary>
    public IReadOnlyList<string> ModulesOfNamed(string identityId) => OwnerOr(identities?.Get(identityId)?.Module, IdentityMatchCondition.Name);

    /// <summary>
    /// The refusal of a known thing that <paramref name="who"/> writes into a filter and is not shown: answered as a made-up id is. Those in
    /// <paramref name="kept"/> (the stored filter's) are not asked again. Null when every one is shown.
    /// </summary>
    public FieldError? Unshown(FilterConditions? conditions, Principal? who, CameraStore cameras, string field, IReadOnlyList<string>? kept = null)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        string[] asked = [.. IdentityMatchCondition.Named(conditions?.All ?? []).Except(kept ?? [], StringComparer.Ordinal)];
        return asked.Length > 0 && cameras.List() is { } all && asked.Any(id => !Shows(who, id, all.Select(camera => camera.Id))) ? new FieldError(field, NotFound) : null;
    }

    /// <summary>Whether <paramref name="who"/> is shown this known thing; false for one that is none.</summary>
    public bool Shows(Principal? who, string identityId, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        return Shows(who, identityId, cameras.List().Select(camera => camera.Id));
    }

    /// <summary>
    /// Whether <paramref name="who"/> is shown this known thing where its module lists them: by its module's own rule, or, without one, as a
    /// module's lists and identities are read (<see cref="ListReaders.SeesAll"/>).
    /// </summary>
    private bool Shows(Principal? who, string identityId, IEnumerable<string> cameras) =>
        identities?.Get(identityId) is { } known && registry?.Find(known.Module) is { } module && ModuleGate.FeatureOfModuleNotViewed(who, module.Id, registry) is null
        && (rules?.Of(module.Id) is { } rule ? rule.Shows(who, identityId) : ListReaders.SeesAll(who, module.UserAccess?.ToFeature(), cameras));

    private static bool Cuts(FilterConditions conditions) => FilterScope.AsksWho(conditions.All) || ListMatchCondition.Named(conditions.All).Count > 0;

    private bool ReadsAll(Principal? who, IReadOnlyList<string> modules, string? cameraId) => modules.Count > 0 && modules.All(module => Reads(who, module, cameraId));

    // A module that is not among the box's any more has no rule to ask: what it kept is read as what is deleted is.
    private IReadOnlyList<string> OwnerOr(string? module, string kind) =>
        module is not null && (registry is null || registry.Find(module) is not null) ? [module] : Offering(kind);

    private IReadOnlyList<string> Offering(string kind) =>
        [.. (registry?.All ?? []).Where(module => module.Contributes.FilterConditions.Contains(kind, StringComparer.Ordinal)).Select(module => module.Id)];
}
