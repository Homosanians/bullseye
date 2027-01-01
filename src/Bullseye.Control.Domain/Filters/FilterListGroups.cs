using Bullseye.Control.Domain.Modules.Added;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One heading every list of filters is drawn under (one grouping everywhere): its id, the label a drop-down shows over it,
/// and its place. Groups are drawn in <see cref="Order"/>, then by <see cref="Id"/> (ordinal), so two that share an order never swap.
/// <paramref name="Route"/>: the page the group's lists are on, for a module's group; null for the core's.
/// </summary>
public sealed record FilterListGroup(string Id, string Label, int Order, string? Route = null);

/// <summary>
/// The filter groups (an additive extension point, so modules add groups side by side): the core's four, and any a module adds beside them. A module's
/// group comes in through its manifest (<see cref="Modules.ModuleContributions.FilterGroup"/>), never by core code naming the module; the core here
/// names none. Pure: the host builds it anew for each request, as the modules people add come and go while it runs.
/// </summary>
public sealed class FilterListGroups
{
    /// <summary>All events, Detections and the box's own built-ins (camera offline and the rest).</summary>
    public const string System = "system";

    /// <summary>My private filters.</summary>
    public const string Mine = "mine";

    /// <summary>The public filters people made, and Bullseye's own that may be changed (Camera alarms and the rest).</summary>
    public const string Shared = "shared";

    /// <summary>Other users' private filters: listed only to an admin, read-only.</summary>
    public const string Other = "other";

    /// <summary>The core's groups. A module's group takes an order between or after them (spaced by 100 to leave room).</summary>
    public static IReadOnlyList<FilterListGroup> Core { get; } =
    [
        new(System, "System", 0),
        new(Mine, "Mine", 100),
        new(Shared, "Shared", 200),
        new(Other, "Other people's", 300),
    ];

    /// <summary>The core's groups with the ones added beside them. A group id taken twice, or an empty one, is refused.</summary>
    public FilterListGroups(IEnumerable<FilterListGroup> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        FilterListGroup[] all = [.. Core, .. added];
        if (all.FirstOrDefault(group => string.IsNullOrWhiteSpace(group.Id) || string.IsNullOrWhiteSpace(group.Label)) is { } blank)
        {
            throw new InvalidOperationException($"A filter group needs an id and a label: \"{blank.Id}\".");
        }

        if (all.GroupBy(group => group.Id, StringComparer.Ordinal).FirstOrDefault(same => same.Count() > 1) is { } taken)
        {
            throw new InvalidOperationException($"The filter group {taken.Key} is registered more than once.");
        }

        Ordered = [.. all.OrderBy(group => group.Order).ThenBy(group => group.Id, StringComparer.Ordinal)];
    }

    /// <summary>Every group, in the order lists draw them.</summary>
    public IReadOnlyList<FilterListGroup> Ordered { get; }

    /// <summary>
    /// The group <paramref name="filter"/> is listed under for <paramref name="viewerUserId"/>: the built-ins under System, a module's filter under
    /// its module's group (under Shared when that group is not registered: a module this build does not have, or whose manifest failed), that of a
    /// module a person added under that module's always, known or not, as it is never taken for something a person made, another
    /// public filter under Shared, the viewer's own private one under Mine and anyone else's under Other.
    /// </summary>
    public string GroupOf(Filter filter, string viewerUserId)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.BuiltIn is BuiltInFilters.AllEvents or BuiltInFilters.Detections
            || filter.BuiltIn?.StartsWith(BuiltInFilters.SystemPrefix, StringComparison.Ordinal) == true)
        {
            return System;
        }

        if (filter.Module is { } module
            && (module.StartsWith(ModuleSource.Prefix, StringComparison.Ordinal) || Ordered.Any(group => string.Equals(group.Id, module, StringComparison.Ordinal))))
        {
            return module;
        }

        if (filter.Visibility == FilterVisibility.Public || filter.OwnerUserId is null)
        {
            return Shared;
        }

        return string.Equals(filter.OwnerUserId, viewerUserId, StringComparison.Ordinal) ? Mine : Other;
    }
}
