using System.Globalization;
using System.Net;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Home Assistant mode tokens at the door (modes plan, Task 6). A request that carries <c>Authorization: Bearer</c> is a mode token's,
/// whatever else it carries:
/// <list type="bullet">
/// <item>Routed anywhere but a route marked <see cref="AcceptsModeToken"/> (<c>GET modes</c>, <c>PUT</c> and <c>DELETE modes/active</c>), it
/// answers 401 before anything else runs, a session cookie or not. The secret is not even looked at there. It is logged and audited as
/// "Access refused", folded per source and route.</item>
/// <item>On such a route, the attempt is counted by the sign-in throttle under the source's address (<see cref="SignInThrottle"/>, as an
/// invite is), so a guesser waits as at sign-in: 429 with <c>Retry-After</c>. A secret that is not a live token's answers 401, logged and
/// audited; a right one takes the count back, and the token is the request's (<see cref="ModeToken(HttpContext)"/>), which the route's
/// access filter lets through (<see cref="Access.RequireAccess"/>).</item>
/// </list>
/// A token is never a <see cref="Bullseye.Control.Domain.Access.Principal"/>, so no other access filter can let it through. The secret is
/// never logged, audited or answered. After <c>UseRouting</c>, before <see cref="Access.UseSessionGate"/>.
/// </summary>
public static class ModeTokenGate
{
    /// <summary>What the throttle counts mode-token attempts under, beside the source's address.</summary>
    internal const string ThrottleName = "#mode-token";

    private const string Scheme = "Bearer";

    /// <summary>How long refusals from one source on one route fold into one audit row.</summary>
    private static readonly TimeSpan RefusalFold = TimeSpan.FromSeconds(60);

    private static readonly object TokenKey = new();

    /// <summary>The mode token the request was let in with, or null.</summary>
    public static ModeToken? ModeToken(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[TokenKey] as ModeToken;
    }

    /// <summary>Marks one of the three routes a mode token may call. The route still states its action with <see cref="Access.RequireAccess"/>.</summary>
    public static RouteHandlerBuilder AcceptsModeToken(this RouteHandlerBuilder route) => route.WithMetadata(new AcceptsModeTokenMetadata());

    /// <summary>True when the route the request was sent to accepts a mode token.</summary>
    public static bool Accepts(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint()?.Metadata.GetMetadata<AcceptsModeTokenMetadata>() is not null;
    }

    public static IApplicationBuilder UseModeTokens(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Presented(context.Request) is not { } presented)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        IPAddress? source = ClientAddress.Of(context);
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ApiMeasurements measurements = context.RequestServices.GetRequiredService<ApiMeasurements>();
        string method = context.Request.Method;
        if (!Accepts(context))
        {
            string route = context.GetEndpoint() is RouteEndpoint endpoint && endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null
                ? endpoint.RoutePattern.RawText?.TrimStart('/') ?? "a route"
                : "a route that does not exist";
            ControlLog.ModeTokenElsewhere(logger, source, method, route);
            measurements.Refused("mode_token");
            Audit(context, source, $"A mode token was refused {method} {route}.", string.Join('|', "elsewhere", source, method, route));
            await Refusal("A mode token only reads and switches the mode.").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        SignInThrottle throttle = context.RequestServices.GetRequiredService<SignInThrottle>();
        SignInAdmission admission = throttle.Begin(source, ThrottleName);
        if (!admission.Allowed)
        {
            ControlLog.ModeTokenTurnedAway(logger, source, admission.RetryAfterSeconds);
            measurements.Refused("mode_token");
            context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts", "Wait as long as Retry-After says and try again.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        ModeToken? token = context.RequestServices.GetRequiredService<ModeTokens>().Verify(presented);
        if (token is null)
        {
            ControlLog.ModeTokenNotValid(logger, source);
            measurements.Refused("mode_token");
            Audit(context, source, "A mode token that is not valid was refused.", string.Join('|', "not-valid", source));
            await Refusal("The token is not valid. It may have been revoked.").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        throttle.Succeeded(source, ThrottleName);
        context.Items[TokenKey] = token;
        await next(context).ConfigureAwait(false);
    });

    /// <summary>The secret of a <c>Bearer</c> authorization (empty when it has none); null when the request carries no bearer at all.</summary>
    private static string? Presented(HttpRequest request)
    {
        Microsoft.Extensions.Primitives.StringValues values = request.Headers.Authorization;
        string? bearer = null;
        foreach (string? value in values)
        {
            string header = value?.Trim() ?? string.Empty;
            if (header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) && (header.Length == Scheme.Length || header[Scheme.Length] is ' ' or '\t'))
            {
                // Two bearers are no one's: an empty secret is never valid.
                bearer = bearer is null ? header[Scheme.Length..].Trim() : string.Empty;
            }
        }

        return bearer;
    }

    private static IResult Refusal(string detail) =>
        Problems.Of(StatusCodes.Status401Unauthorized, Problems.ModeTokenRefused, "This token may not do this", detail);

    private static void Audit(HttpContext context, IPAddress? source, string description, string foldKey)
    {
        var entry = new AuditEntry(AuditActions.AccessRefused, "refused", "system", null, null, null, null, description, source?.ToString())
        {
            FoldKey = "mode-token|" + foldKey,
            FoldWithin = RefusalFold,
        };
        context.Record(entry);
    }

    /// <summary>A route a mode token may call.</summary>
    public sealed class AcceptsModeTokenMetadata;
}
