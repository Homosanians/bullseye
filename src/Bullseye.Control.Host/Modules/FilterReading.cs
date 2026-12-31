using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// A saved filter, or what Search asks, as one person reads it, wherever its events are shown to them (the feed, Search, a preview, a count, the
/// explain view): its faces only on the cameras whose faces they may read (<see cref="FaceConditionReaders"/>), and of the lists it names only
/// those of the modules they view, each on the cameras its module's own rule lets them read it (<see cref="ListReaders"/>); of a list that is
/// gone, on those every module with lists allows. A notice asks its recipient the same, for the event's camera. The core names no module.
/// </summary>
public static class FilterReading
{
    /// <summary>The filter as <paramref name="who"/> reads it.</summary>
    public static Filter For(IServiceProvider services, Filter filter, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Conditions is { } conditions ? filter with { Conditions = For(services, conditions, who, cameras) } : filter;
    }

    /// <summary>The conditions as <paramref name="who"/> reads them; null stays null.</summary>
    public static FilterConditions? For(IServiceProvider services, FilterConditions? conditions, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(services);
        FilterConditions? scoped = FaceConditionReaders.Of(services).Scoped(conditions, who, cameras);
        if (scoped is null || ListMatchCondition.Named(scoped.All).Count == 0 || services.GetService<ModuleRegistry>() is not { } registry)
        {
            return scoped;
        }

        ListStore? lists = services.GetService<ListStore>();
        string[] seen = [.. cameras.List().Select(camera => camera.Id)];
        return ListScope.Within(scoped, id => ModuleGate.ListNotViewed(who, id, registry, lists) is not null
            ? new HashSet<string>()
            : CamerasOf(services.GetService<ListReaders>(), who, ModuleGate.ModulesOfList(id, registry, lists), seen));
    }

    /// <summary>The cameras <paramref name="who"/> may read lists of all these modules on; null, every one, while no rule refuses one (a removed camera's old matches too).</summary>
    private static HashSet<string>? CamerasOf(ListReaders? readers, Principal? who, IReadOnlyList<string> modules, string[] cameras)
    {
        HashSet<string> read = [.. cameras.Where(camera => !modules.Any(module => readers?.Refuses(who, module, camera) == true))];
        return read.Count == cameras.Length ? null : read;
    }
}
