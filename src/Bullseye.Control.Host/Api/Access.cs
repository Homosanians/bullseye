using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Where the access decision is applied to the API.
/// <list type="bullet">
/// <item>Every request under <c>/api</c> needs a session (<see cref="UseSessionGate"/>), unless its route is marked with
/// <see cref="AllowWithoutSession"/>; only <c>GET session</c>, <c>POST session</c>,
/// <c>POST setup</c> and the container's health check <c>GET health/ready</c> are. A route that forgets to say what it does still needs a session.</item>
/// <item>Every other route says what it does with <see cref="RequireAccess"/>; the filter asks
/// <see cref="AccessControl.Decide"/> with the signed-in user and, for an action that concerns a
/// camera, the route's <c>id</c>. In Phase 1 the one user is an admin and the answer is yes, but
/// the call sites are what Phase 5 fills. <c>AccessTests</c> fails for a route that does neither.</item>
/// </list>
/// </summary>
public static class Access
{
    /// <summary>The <c>api/v1</c> group.</summary>
    public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.MapGroup("api/v1");
    }

    /// <summary>
    /// Answers 401 for every request under <c>/api</c> when nobody is signed in, unless the
    /// endpoint it was routed to is marked open (<see cref="AllowWithoutSession"/>) or is the
    /// catch-all for unknown routes. It goes by the request's path, not by how a route was mapped,
    /// so a route mapped on the app, with a leading slash, in a group of its own or as a plain
    /// <c>RequestDelegate</c> (which endpoint filters never see) needs a session all the same.
    /// </summary>
    public static IApplicationBuilder UseSessionGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        EndpointMetadataCollection? metadata = context.GetEndpoint()?.Metadata;
        bool open = metadata?.GetMetadata<OpenRouteMetadata>() is not null || metadata?.GetMetadata<FallbackMetadata>() is not null;
        if (context.Request.Path.StartsWithSegments("/api") && !open && context.Principal() is null)
        {
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
            await Problems.NoSession().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });
    /// <summary>Marks one of the four routes that answer without a session.</summary>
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
                    AuditRefusal(http, principal, action, cameraId);
                    return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", decision.Reason.ToString());
                }

                return await next(context).ConfigureAwait(false);
            })
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>How long refusals of the same user, action and camera fold into one audit row.</summary>
    private static readonly TimeSpan RefusalFold = TimeSpan.FromSeconds(60);

    /// <summary>A refusal in the audit log, folded with the others of the same user, action and camera within a minute.</summary>
    private static void AuditRefusal(HttpContext http, Principal principal, AccessAction action, string? cameraId)
    {
        try
        {
            string? camera = cameraId is not null && CameraIds.IsCanonical(cameraId) ? cameraId : null;
            string where = string.Empty;
            if (camera is not null)
            {
                where = " on " + (http.RequestServices.GetService<CameraStore>()?.Find(camera)?.Name ?? camera);
            }

            AuditEntry entry = http.Audit(AuditActions.AccessRefused, $"{http.SignedInUser()?.Name ?? "A user"} was refused {action}{where}.", camera, "refused") with
            {
                FoldKey = string.Join('|', principal.User.Id, action, camera),
                FoldWithin = RefusalFold,
            };
            http.Record(entry);
        }
#pragma warning disable CA1031 // A refusal is answered whatever the audit does.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Not audited.
        }
    }

    /// <summary>The access action a route states.</summary>
    public sealed record ActionMetadata(AccessAction Action);

    /// <summary>A route that answers without a session.</summary>
    public sealed class OpenRouteMetadata;

    /// <summary>The catch-all that answers an unknown <c>api/</c> route.</summary>
    public sealed class FallbackMetadata;
}
