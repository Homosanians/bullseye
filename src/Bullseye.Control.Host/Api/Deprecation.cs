namespace Bullseye.Control.Host.Api;

/// <summary>
/// A route kept for one release while its clients move (<c>alert-rules*</c> and <c>feed-views*</c> until their clients have moved): it answers as
/// before, and the OpenAPI document marks it deprecated.
/// </summary>
public static class Deprecation
{
    /// <summary>What marks a deprecated route; the document's operation transformer reads it.</summary>
    public sealed class Metadata;

    /// <summary>Marks the route deprecated in the OpenAPI document.</summary>
    public static RouteHandlerBuilder Deprecated(this RouteHandlerBuilder route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route.WithMetadata(new Metadata());
    }
}
