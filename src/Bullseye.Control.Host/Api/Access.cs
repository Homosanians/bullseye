using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Where the access decision is applied to the API.
/// <list type="bullet">
/// <item>Every route of <see cref="MapApi"/> needs a session, unless it is marked with
/// <see cref="AllowWithoutSession"/>; only <c>GET session</c>, <c>POST session</c> and
/// <c>POST setup</c> are. A route that forgets to say what it does still needs a session.</item>
/// <item>Every other route says what it does with <see cref="RequireAccess"/>; the filter asks
/// <see cref="AccessControl.Decide"/> with the signed-in user and, for an action that concerns a
/// camera, the route's <c>id</c>. In Phase 1 the one user is an admin and the answer is yes, but
/// the call sites are what Phase 5 fills. <c>AccessTests</c> fails for a route that does neither.</item>
/// </list>
/// </summary>
public static class Access
{
    /// <summary>The <c>api/v1</c> group. Every endpoint in it needs a session unless it is marked open (<see cref="UseSessionGate"/>).</summary>
    public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.MapGroup("api/v1").WithMetadata(new ApiMetadata());
    }

    /// <summary>
    /// Answers 401 for an endpoint of <see cref="MapApi"/> that is not open when nobody is signed
    /// in. A middleware after routing, not an endpoint filter: filters run only for route-handler
    /// delegates, and an endpoint mapped with a plain <c>RequestDelegate</c> (a WebSocket relay,
    /// say) would skip them.
    /// </summary>
    public static IApplicationBuilder UseSessionGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        EndpointMetadataCollection? metadata = context.GetEndpoint()?.Metadata;
        if (metadata?.GetMetadata<ApiMetadata>() is not null && metadata.GetMetadata<OpenRouteMetadata>() is null && context.Principal() is null)
        {
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
            await Problems.NoSession().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });

    /// <summary>Marks one of the three routes that answer without a session.</summary>
    public static RouteHandlerBuilder AllowWithoutSession(this RouteHandlerBuilder route) =>
        route.WithMetadata(new OpenRouteMetadata());

    public static RouteHandlerBuilder RequireAccess(this RouteHandlerBuilder route, AccessAction action) =>
        route
            .WithMetadata(new ActionMetadata(action))
            .AddEndpointFilter(async (context, next) =>
            {
                HttpContext http = context.HttpContext;
                if (http.Principal() is not { } principal)
                {
                    http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
                    return Problems.NoSession();
                }

                string? cameraId = AccessControl.ConcernsCamera(action) ? http.GetRouteValue("id") as string : null;
                AccessDecision decision = AccessControl.Decide(principal, action, cameraId);
                if (!decision.Allowed)
                {
                    ILogger logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
                    ControlLog.AccessDenied(logger, principal.User.Id, action, cameraId is null ? "-" : CameraIds.IsCanonical(cameraId) ? cameraId : "(not a camera id)", decision.Reason);
                    http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("forbidden");
                    return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", decision.Reason.ToString());
                }

                return await next(context).ConfigureAwait(false);
            })
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>The access action a route states.</summary>
    public sealed record ActionMetadata(AccessAction Action);

    /// <summary>An endpoint of the <c>api/v1</c> group.</summary>
    public sealed class ApiMetadata;

    /// <summary>A route that answers without a session.</summary>
    public sealed class OpenRouteMetadata;

    /// <summary>The catch-all that answers an unknown <c>api/</c> route.</summary>
    public sealed class FallbackMetadata;
}
