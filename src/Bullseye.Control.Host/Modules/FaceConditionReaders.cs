using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Who reads the face conditions (<c>identity_match</c>, <c>unknown_face</c>, usable in saved filters, notices and the
/// feed): the rule of each module that offers them (<see cref="IListReaders"/>), its access feature and the recordings of the
/// face's camera. Every place that reads a filter for someone reads its face conditions through this, so a reader, or a notice's recipient,
/// without the access finds no face and is never shown a name, while the rest of the filter reads as ever. The core names no module.
/// </summary>
public sealed class FaceConditionReaders
{
    private readonly IListReaders[] _readers;

    private FaceConditionReaders(IListReaders[] readers) => _readers = readers;

    /// <summary>No module offers the conditions: nobody reads a face.</summary>
    public static FaceConditionReaders None { get; } = new([]);

    /// <summary>The rules of the modules that offer <c>identity_match</c>.</summary>
    public static FaceConditionReaders Of(ModuleRegistry? registry, ListReaders? all) =>
        registry is null || all is null
            ? None
            : new([.. registry.All
                .Where(module => module.Contributes.FilterConditions.Contains(IdentityMatchCondition.Name, StringComparer.Ordinal))
                .Select(module => all.Of(module.Id)).OfType<IListReaders>()]);

    /// <summary>The rules of the host's modules.</summary>
    public static FaceConditionReaders Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Of(services.GetService<ModuleRegistry>(), services.GetService<ListReaders>());
    }

    /// <summary>Whether <paramref name="who"/> may read a face seen on <paramref name="cameraId"/>, and the person it names.</summary>
    public bool MayRead(Principal? who, string? cameraId) => cameraId is not null && _readers.Any(reader => reader.MayRead(who, cameraId));

    /// <summary>Whether <paramref name="who"/> is shown the person <paramref name="identityId"/>.</summary>
    public bool Shows(Principal? who, string identityId) => _readers.Any(reader => reader.Shows(who, identityId));

    /// <summary>The cameras among <paramref name="cameraIds"/> whose faces <paramref name="who"/> may read.</summary>
    public HashSet<string> Cameras(Principal? who, IEnumerable<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(cameraIds);
        return [.. cameraIds.Where(camera => MayRead(who, camera))];
    }

    /// <summary>The conditions read through <paramref name="who"/>'s eyes: every face condition on the cameras whose faces they may read.</summary>
    public FilterConditions? Scoped(FilterConditions? conditions, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        return conditions is not null && FaceScope.Holds(conditions.All)
            ? FaceScope.Within(conditions, Cameras(who, cameras.List().Select(camera => camera.Id)))
            : conditions;
    }

    /// <summary>The filter read through <paramref name="who"/>'s eyes (<see cref="Scoped(FilterConditions?, Principal?, CameraStore)"/>).</summary>
    public Filter Scoped(Filter filter, Principal? who, CameraStore cameras)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Conditions is { } conditions && FaceScope.Holds(conditions.All) ? filter with { Conditions = Scoped(conditions, who, cameras) } : filter;
    }

    /// <summary>
    /// The refusal of a person <paramref name="who"/> writes into a filter, or asks in a draft, whom they are not shown: answered as a made-up
    /// id is, so it never tells who exists. People in <paramref name="kept"/> (the stored filter's) are not asked again. Null when every one
    /// is shown.
    /// </summary>
    public FieldError? Unshown(FilterConditions? conditions, Principal? who, string field, IReadOnlyList<string>? kept = null)
    {
        if (conditions is null)
        {
            return null;
        }

        bool hidden = FaceScope.People(conditions.All)
            .Where(id => kept is null || !kept.Contains(id, StringComparer.Ordinal))
            .Any(id => !Shows(who, id));
        return hidden ? new FieldError(field, PersonNotFound) : null;
    }

    /// <summary>The one answer for a person asked who is not shown, or is no one.</summary>
    public const string PersonNotFound = "A person was not found.";
}
