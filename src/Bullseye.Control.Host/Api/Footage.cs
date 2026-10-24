using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Marks the routes that answer recorded footage, or facts about it (coverage, segment lists, files, archives). A user who may
/// only watch live must reach none of them by any route; <c>LiveOnlyReachTests</c> walks every route and checks that each one
/// marked here states an action that needs Playback or more, and sends a live-only user to each.
/// </summary>
public static class Footage
{
    /// <summary>The actions that need Playback or more.</summary>
    public static IReadOnlySet<AccessAction> PlaybackActions { get; } = new HashSet<AccessAction>
    {
        AccessAction.ViewRecordings,
        AccessAction.Export,
        AccessAction.DeleteFootage,
        AccessAction.ManageCases,
    };

    /// <summary>Marks a route that answers recorded footage or facts about it.</summary>
    public static RouteHandlerBuilder ServesFootage(this RouteHandlerBuilder route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route.WithMetadata(new ServesFootageMetadata());
    }

    /// <summary>
    /// Marks a route that serves footage to whoever holds a share link, with no session: open on purpose. Task 19 (the shared
    /// routes) maps them with this; <c>LiveOnlyReachTests</c> accepts an open footage route only when it carries it.
    /// </summary>
    public static RouteHandlerBuilder SharedFootage(this RouteHandlerBuilder route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route.ServesFootage().AllowWithoutSession().WithMetadata(new SharedRouteMetadata());
    }

    /// <summary>The mark <see cref="SharedFootage"/> puts on a shared route.</summary>
    public sealed class SharedRouteMetadata;

    /// <summary>The mark <see cref="ServesFootage"/> puts on a route.</summary>
    public sealed class ServesFootageMetadata;
}
