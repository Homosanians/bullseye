using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// A saved filter as one person reads it, wherever its events are shown to them (the feed, Search, a preview, a count, the explain view): its
/// faces only on the cameras whose faces they may read (<see cref="FaceConditionReaders"/>), and of the lists it names only those of the modules
/// they view (<see cref="ListScope"/>). A notice is cut for its recipient too, and more closely: its lists also by the module's own rule for the
/// event's camera (<see cref="ListReaders"/>), which is not asked here. The core names no module.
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
        return scoped is not null && services.GetService<ModuleRegistry>() is { } registry
            ? ListScope.Within(scoped, id => ModuleGate.ListNotViewed(who, id, registry, services.GetService<ListStore>()) is null)
            : scoped;
    }
}
