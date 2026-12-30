using Bullseye.Control.Domain.Filters;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Whether a module's own filters are there: a module that is off shows nothing and tells no one, so its filters and its group are left out
/// of every list, and its filters send no notices. They are kept, with their subscriptions and places, for when the module is on again.
/// </summary>
public static class ModuleFilters
{
    /// <summary>
    /// Whether the module of that id is on, each module read once for as long as the answer is held: hold it for one request, not longer.
    /// A module this build does not have, or whose manifest failed, is not on.
    /// </summary>
    public static Func<string, bool> On(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
        var read = new Dictionary<string, bool>(StringComparer.Ordinal);
        return id =>
        {
            if (!read.TryGetValue(id, out bool on))
            {
                read[id] = on = registry.All.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal)) is { } module
                    && ModuleGate.IsOn(services, registry, module);
            }

            return on;
        };
    }

    /// <summary>The filters that are there now: all but those of a module that is off.</summary>
    public static IEnumerable<Filter> Shown(this IEnumerable<Filter> filters, IServiceProvider services)
    {
        Func<string, bool> on = On(services);
        return filters.Where(filter => filter.Module is not { } module || on(module));
    }

    /// <summary>The groups that are there now: all but those of a module that is off.</summary>
    public static IEnumerable<FilterListGroup> Shown(this FilterListGroups groups, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(groups);
        Func<string, bool> on = On(services);
        HashSet<string> modules = [.. services.GetRequiredService<ModuleRegistry>().FilterGroups.Select(group => group.Id)];
        return groups.Ordered.Where(group => !modules.Contains(group.Id) || on(group.Id));
    }
}
