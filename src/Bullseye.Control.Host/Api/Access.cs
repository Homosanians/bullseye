using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Where the access decision is applied to the API.
/// <list type="bullet">
/// <item>Every request under <c>/api</c> needs a session (<see cref="UseSessionGate"/>), unless its route is marked with
/// <see cref="AllowWithoutSession"/>. Fourteen are, each with its reason in <c>AccessTests.Open</c>: sign-in and first-run setup,
/// the container's health check, the invite and share-link routes (a token is the proof), the sign-in form's words, the local
/// CA's public certificate and a camera's event notifications. A route that forgets to say what it does still needs a session.
/// The OpenAPI document, the one route outside <c>/api</c>, states <see cref="AccessAction.ChangeSystemSettings"/>: admins only.</item>
/// <item>A request with <c>Authorization: Bearer</c> is an access token's: <see cref="TokenGate"/> refuses it on every route but those marked
/// <see cref="TokenGate.AcceptsToken"/>. On those this gate lets a live one through, and <see cref="RequireAccess"/> decides for it as for a
/// user, with <see cref="TokenGate.TokenPrincipal"/>. No other filter here knows of tokens, so each refuses them. The routes for programs
/// (<see cref="TokenGate.RequireToken"/>) are the other way round: they know tokens alone.</item>
/// <item>Every other route says what it does with <see cref="RequireAccess"/>; the filter asks
/// <see cref="AccessControl.Decide"/> with the signed-in user and, for an action that concerns a
/// camera, the route's <c>id</c>. With one admin user the answer is yes, but
/// the call sites are where every user's rights are checked. <c>AccessTests</c> fails for a route that does neither.</item>
/// </list>
/// </summary>
public static class Access
{
    /// <summary>The API's version, the second part of every route (<c>api/v1/...</c>), and <c>contracts.api</c> in <c>release.json</c>.</summary>
    public const string ApiVersion = "v1";

    /// <summary>The <c>api/v1</c> group.</summary>
    public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.MapGroup("api/" + ApiVersion);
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
        bool open = metadata?.GetMetadata<OpenRouteMetadata>() is not null || metadata?.GetMetadata<FallbackMetadata>() is not null
            || context.TokenPrincipal() is not null;
        if (context.Request.Path.StartsWithSegments("/api") && !open && context.Principal() is null)
        {
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
            await Problems.NoSession().ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });
    /// <summary>Marks one of the fourteen routes that answer without a session (<c>AccessTests.Open</c>).</summary>
    public static RouteHandlerBuilder AllowWithoutSession(this RouteHandlerBuilder route) =>
        route.WithMetadata(new OpenRouteMetadata());

    public static RouteHandlerBuilder RequireAccess(this RouteHandlerBuilder route, AccessAction action) =>
        route
            .WithMetadata(new ActionMetadata(action))
            .WithMetadata(new DecidedMetadata(action))
            .AddEndpointFilter(async (context, next) =>
            {
                HttpContext http = context.HttpContext;
                string? cameraId = AccessControl.ConcernsCamera(action) ? http.GetRouteValue("id") as string : null;
                if (http.TokenPrincipal() is not null)
                {
                    return TokenGate.Refusal(http, action, cameraId) ?? await next(context).ConfigureAwait(false);
                }

                if (http.Principal() is not { } principal)
                {
                    http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
                    return Problems.NoSession();
                }

                AccessDecision decision = AccessControl.Decide(principal, action, cameraId);
                if (!decision.Allowed)
                {
                    return Refuse(http, principal, action, cameraId, decision.Reason);
                }

                return await next(context).ConfigureAwait(false);
            })
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>
    /// A feature level the route needs on top of its action (permissions layer 1): the route states its action with
    /// <see cref="RequireAccess"/> first, and this filter, which runs after it, refuses a user whose level of <paramref name="feature"/>
    /// is below <paramref name="level"/> with 403, logged and audited as every refusal is. The route says so with
    /// <see cref="FeatureMetadata"/>, which the module gate and the route matrix read.
    /// </summary>
    public static RouteHandlerBuilder RequireFeature(this RouteHandlerBuilder route, UserFeature feature, FeatureLevel level)
    {
        ArgumentNullException.ThrowIfNull(feature);
        return route
            .WithMetadata(new FeatureMetadata(feature, level))
            .AddEndpointFilter(async (context, next) => FeatureRefusal(context.HttpContext, feature, level) ?? await next(context).ConfigureAwait(false))
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    /// <summary>The 403 when the signed-in user's level of <paramref name="feature"/> is below <paramref name="level"/>; null when it is not.</summary>
    public static IResult? FeatureRefusal(HttpContext http, UserFeature feature, FeatureLevel level)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(feature);
        if (http.Principal() is not { } principal)
        {
            http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
            return Problems.NoSession();
        }

        AccessDecision decision = AccessControl.DecideFeature(principal, feature, level);
        if (decision.Allowed)
        {
            return null;
        }

        ILogger logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ControlLog.FeatureDenied(logger, principal.User.Id, feature.Id, FeatureRules.WireName(level), decision.Reason);
        http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("forbidden");
        try
        {
            AuditEntry entry = http.Audit(AuditActions.AccessRefused, $"{http.SignedInUser()?.Name ?? "A user"} was refused {feature.Id} ({FeatureRules.WireName(level)}).", null, "refused") with
            {
                FoldKey = string.Join('|', principal.User.Id, feature.Id, FeatureRules.WireName(level)),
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

        return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", decision.Reason.ToString());
    }

    /// <summary>The signed-in user's level of <paramref name="feature"/>, tokens and all; none without a session.</summary>
    public static FeatureLevel FeatureLevelOf(HttpContext http, UserFeature feature)
    {
        ArgumentNullException.ThrowIfNull(http);
        Principal? principal = http.Principal();
        return AccessControl.DecideFeature(principal, feature, FeatureLevel.Manage).Allowed ? FeatureLevel.Manage
            : AccessControl.DecideFeature(principal, feature, FeatureLevel.View).Allowed ? FeatureLevel.View
            : FeatureLevel.None;
    }

    /// <summary>
    /// The access decision for a route about the camera in its <c>id</c> that does not tell a camera the user may not see from one
    /// that does not exist: an id that names no camera, and a camera outside the
    /// user's view, both answer the same 404; a camera the user sees but may not do <paramref name="action"/> on answers 403.
    /// <paramref name="alternative"/>, when given, is a second action that allows the route too (the snapshot: recordings or
    /// editing the camera). The route states <paramref name="action"/> like any other (<see cref="ActionMetadata"/>), and says
    /// it hides cameras with <see cref="HidesCameraMetadata"/>.
    /// </summary>
    public static RouteHandlerBuilder RequireCameraAccess(this RouteHandlerBuilder route, AccessAction action, AccessAction? alternative = null)
    {
        if (!AccessControl.ConcernsCamera(action) || (alternative is { } other && !AccessControl.ConcernsCamera(other)))
        {
            throw new ArgumentException("Only an action that concerns a camera can hide one.", nameof(action));
        }

        return route
            .WithMetadata(new ActionMetadata(action))
            .WithMetadata(new HidesCameraMetadata(alternative))
            .AddEndpointFilter(async (context, next) =>
            {
                HttpContext http = context.HttpContext;
                if (http.Principal() is not { } principal)
                {
                    http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("session_required");
                    return Problems.NoSession();
                }

                return CameraRefusal(http, principal, action, alternative, http.GetRouteValue("id") as string, "The device")
                    ?? await next(context).ConfigureAwait(false);
            })
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// The decision of <see cref="RequireCameraAccess"/> for a camera a handler has found itself (the camera of an object):
    /// an unknown camera and one outside the user's view answer the same 404 for <paramref name="missing"/>, a visible camera without
    /// <paramref name="action"/> (nor <paramref name="alternative"/>) answers 403, logged and audited as every refusal is; null when allowed.
    /// </summary>
    public static IResult? CameraRefusal(HttpContext http, Principal principal, AccessAction action, AccessAction? alternative, string? cameraId, string missing)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(principal);
        bool known = cameraId is not null && CameraIds.IsCanonical(cameraId) && http.RequestServices.GetRequiredService<CameraStore>().Find(cameraId) is not null;
        AccessDecision sees = AccessControl.Decide(principal, AccessAction.ViewLive, cameraId);
        if (!known || !sees.Allowed)
        {
            // A hidden camera is logged and audited as what was refused, seeing it, and answered as one that does not exist.
            if (known)
            {
                _ = Refuse(http, principal, AccessAction.ViewLive, cameraId, sees.Reason);
            }

            return Problems.Missing(missing);
        }

        AccessDecision decision = AccessControl.Decide(principal, action, cameraId);
        if (!decision.Allowed && alternative is { } second && AccessControl.Decide(principal, second, cameraId) is { Allowed: true } allowed)
        {
            decision = allowed;
        }

        return decision.Allowed ? null : Refuse(http, principal, action, cameraId, decision.Reason);
    }

    /// <summary>
    /// A second action a handler needs besides its route's (an analysis replay: the camera's recordings by the route, and admin here):
    /// null when the signed-in user may do <paramref name="action"/>, else the 403, logged and audited as every refusal is.
    /// </summary>
    public static IResult? Require(HttpContext http, AccessAction action, string? cameraId = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.Principal() is not { } principal)
        {
            return Problems.NoSession();
        }

        AccessDecision decision = AccessControl.Decide(principal, action, AccessControl.ConcernsCamera(action) ? cameraId : null);
        return decision.Allowed ? null : Refuse(http, principal, action, cameraId, decision.Reason);
    }

    /// <summary>
    /// A refusal: the log line (with the camera id only when it is in canonical form), the measurement and the audit row, and the
    /// 403 it answers. Every access filter refuses through here, and a handler whose store found that the user may no longer do it.
    /// </summary>
    internal static IResult Refuse(HttpContext http, Principal principal, AccessAction action, string? cameraId, AccessReason reason)
    {
        ILogger logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ControlLog.AccessDenied(logger, principal.User.Id, action, cameraId is null ? "-" : CameraIds.IsCanonical(cameraId) ? cameraId : "(not a camera id)", reason);
        http.RequestServices.GetRequiredService<ApiMeasurements>().Refused("forbidden");
        AuditRefusal(http, principal, action, cameraId);
        return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "You may not do this", reason.ToString());
    }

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

    /// <summary>
    /// The action the filter of <see cref="RequireAccess"/> decides on for the route, for a session and a token alike; null when it has no
    /// such filter. <see cref="ActionMetadata"/> says only what a route is about: it may decide by itself, and knows no tokens then.
    /// </summary>
    internal static AccessAction? DecidedAction(EndpointMetadataCollection metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.GetMetadata<DecidedMetadata>()?.Action;
    }

    /// <summary>Private, so that no route can say it without the filter.</summary>
    private sealed record DecidedMetadata(AccessAction Action);

    /// <summary>The access action a route states.</summary>
    public sealed record ActionMetadata(AccessAction Action);

    /// <summary>The feature level a route needs on top of its action (<see cref="RequireFeature"/>).</summary>
    public sealed record FeatureMetadata(UserFeature Feature, FeatureLevel Level);

    /// <summary>
    /// A route that answers a camera outside the user's view as one that does not exist (<see cref="RequireCameraAccess"/>), and the
    /// second action that allows it too, if any.
    /// </summary>
    public sealed record HidesCameraMetadata(AccessAction? Alternative);

    /// <summary>A route that answers without a session.</summary>
    public sealed class OpenRouteMetadata;

    /// <summary>The catch-all that answers an unknown <c>api/</c> route.</summary>
    public sealed class FallbackMetadata;
}
