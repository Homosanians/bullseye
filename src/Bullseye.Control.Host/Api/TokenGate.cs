using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Access tokens at the door. A request that carries <c>Authorization: Bearer</c> is a token's, also when it brings a session cookie. The
/// session is read before this, and an account that must choose its password first is told so before this; everything after goes by the
/// token:
/// <list type="bullet">
/// <item>Routed anywhere but a route that takes tokens (<see cref="Accepts"/>), it answers 401, a session cookie or not. The
/// key is not even looked at there.</item>
/// <item>On such a route the key is checked first. One that is not a live token's is counted per source in the tokens' own throttle
/// (<see cref="TokenGuard.Throttle"/>, the sign-in throttle's rules in an instance of its own, so it never delays a sign-in): 401, and 429
/// with <c>Retry-After</c> while that source waits. A right key is never kept waiting for what others sent from its source.</item>
/// <item>A live token whose maker is not an active administrator now is refused with 401. It works again once they are.</item>
/// <item>Any other live token is the request's (<see cref="TokenPrincipal"/>), a session beside it is left out, and the route's access filter
/// decides (<see cref="Access.RequireAccess"/>, <see cref="Refusal"/>): 403 for a right it was not given. None of this is counted as a
/// guess at a key. Only a token that is let in there is written as used.</item>
/// </list>
/// Each refusal is logged once per <see cref="TokenGuard.LogWindow"/>, and audited as "Access refused", folded within a minute: as the
/// token's when it is known, else as the system's, per source, an IPv4 address or an IPv6 /64 (<see cref="SignInThrottle.BucketOf"/>).
/// The key is never logged, audited or answered. After <c>UseRouting</c>, before <see cref="Access.UseSessionGate"/>.
/// </summary>
public static class TokenGate
{
    /// <summary>What the throttle counts attempts under, beside the source's address.</summary>
    internal const string ThrottleName = "#token";

    private const string Scheme = "Bearer";

    /// <summary>How long refusals of one kind fold into one audit row.</summary>
    private static readonly TimeSpan RefusalFold = TimeSpan.FromSeconds(60);

    private static readonly object LetInKey = new();

    /// <summary>
    /// The maker of the request's token as they are now, with the token; null when the request came with none. A session's user is
    /// <see cref="SessionMiddleware.Principal"/>, so a route that does not ask for this one refuses every token.
    /// </summary>
    public static Principal? TokenPrincipal(this HttpContext context) => LetInOf(context)?.Principal;

    /// <summary>The access token of the request, for its name; null when it came with none.</summary>
    public static AccessToken? Token(this HttpContext context) => LetInOf(context)?.Token;

    /// <summary>
    /// Marks a route a token may call. Whether one may is decided by <see cref="Access.RequireAccess"/>: on a route without it, or with an
    /// action no token may do, no token is taken after all.
    /// </summary>
    public static RouteHandlerBuilder AcceptsToken(this RouteHandlerBuilder route) => route.WithMetadata(new AcceptsTokenMetadata());

    /// <summary>True when the route the request was sent to takes tokens: it is marked so, and its access filter decides on an action a token may be given.</summary>
    public static bool Accepts(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint()?.Metadata is { } metadata
            && metadata.GetMetadata<AcceptsTokenMetadata>() is not null
            && Access.DecidedAction(metadata) is { } action
            && TokenRightRules.NeededFor(action) != TokenRights.None;
    }

    public static IApplicationBuilder UseTokens(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Presented(context.Request) is not { } presented)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!Accepts(context))
        {
            await RefuseElsewhere(context).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (context.RequestServices.GetRequiredService<AccessTokens>().Verify(presented) is not { } token)
        {
            await RefuseKey(context).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (context.RequestServices.GetRequiredService<AccountStore>().FindUser(token.CreatedBy) is not { Role: Role.Admin, Status: UserStatus.Active } maker)
        {
            await RefuseToken(
                context,
                token,
                "the administrator who made it is not active",
                cameraId: null,
                Refused("The administrator who made this token is disabled, or is no administrator any more. The token is refused as long as that is so.")).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        context.LeaveSessionOut();
        context.Items[LetInKey] = new LetIn(token, new Principal(maker.ToAccessUser(), token.ToApiToken()));
        await next(context).ConfigureAwait(false);
    });

    /// <summary>
    /// Decides <paramref name="action"/> for the request's token: the answer that refuses it, or null when it may go on, which is then
    /// written as its last use.
    /// </summary>
    internal static IResult? Refusal(HttpContext context, AccessAction action, string? cameraId)
    {
        LetIn who = LetInOf(context) ?? throw new InvalidOperationException("The request brought no token.");
        AccessDecision decision = AccessControl.Decide(who.Principal, action, cameraId);
        if (decision.Allowed)
        {
            // It may have been revoked while the request was on its way here.
            return context.RequestServices.GetRequiredService<AccessTokens>().Use(who.Token) is not null
                ? null
                : RefuseToken(context, who.Token, "it was revoked or has expired", cameraId, Refused(NotValid));
        }

        // A stored set of rights that is not closed allows nothing, so for it too the answer is the right that is missing.
        if (decision.Reason is AccessReason.TokenRightMissing or AccessReason.TokenTooNarrow)
        {
            TokenRights needed = TokenRightRules.NeededFor(action);
            string right = TokenRightRules.WireName(needed);
            context.RequestServices.GetRequiredService<RefusedRights>().Note(who.Token.Id, needed);
            return RefuseToken(context, who.Token, $"it lacks the right {right}", cameraId, Problems.Of(
                StatusCodes.Status403Forbidden,
                Problems.TokenRightMissing,
                "This token lacks a right",
                $"The token was not given the right {right}. A token's rights never change: an administrator can make a new one that has it.",
                extensions: new Dictionary<string, object?> { ["right"] = right }));
        }

        return RefuseToken(context, who.Token, "it may not do this there", cameraId, Problems.Of(
            StatusCodes.Status403Forbidden, Problems.Forbidden, "This token may not do this", decision.Reason.ToString()));
    }

    private const string NotValid = "The token is not valid. It may have been revoked.";

    /// <summary>A token sent to a route that takes none. It is not looked at, so nothing is known of it.</summary>
    private static IResult RefuseElsewhere(HttpContext context)
    {
        IPAddress? source = ClientAddress.Of(context);
        string bucket = SignInThrottle.BucketOf(source);
        string method = context.Request.Method;
        string route = RouteOf(context);
        if (Guard(context).FirstInWindow("elsewhere", bucket))
        {
            ControlLog.TokenElsewhere(Logger(context), source, method, route);
        }

        AuditUnknown(context, source, $"An access token was refused {method} {route}.", string.Join('|', "elsewhere", bucket, method, route));
        return Refused("No token can be used here.");
    }

    /// <summary>A key that is not a live token's: a guess, for all that is known, and counted as one.</summary>
    private static IResult RefuseKey(HttpContext context)
    {
        IPAddress? source = ClientAddress.Of(context);
        string bucket = SignInThrottle.BucketOf(source);
        TokenGuard guard = Guard(context);
        SignInAdmission admission = guard.Throttle.Begin(source, ThrottleName);
        if (!admission.Allowed)
        {
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused(Measured);
            if (guard.FirstInWindow("waiting", bucket))
            {
                ControlLog.TokenTurnedAway(Logger(context), source, admission.RetryAfterSeconds);
            }

            context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts", "Wait as long as Retry-After says and try again.");
        }

        if (guard.FirstInWindow("not-valid", bucket))
        {
            ControlLog.TokenNotValid(Logger(context), source);
        }

        AuditUnknown(context, source, "An access token that is not valid was refused.", string.Join('|', "not-valid", bucket));
        return Refused(NotValid);
    }

    /// <summary>
    /// Refuses a live token with <paramref name="answer"/>, logged and audited as its own. <paramref name="why"/> goes on from "was
    /// refused: ".
    /// </summary>
    private static IResult RefuseToken(HttpContext context, AccessToken token, string why, string? cameraId, IResult answer)
    {
        IPAddress? source = ClientAddress.Of(context);
        string method = context.Request.Method;
        string route = RouteOf(context);
        if (Guard(context).FirstInWindow(why, token.Id))
        {
            ControlLog.TokenDenied(Logger(context), token.Id, source, method, route, why);
        }

        context.RequestServices.GetRequiredService<ApiMeasurements>().Refused(Measured);
        string? camera = CameraIds.IsCanonical(cameraId) ? cameraId : null;
        context.Record(context.AuditAs(token, AuditActions.AccessRefused, $"{token.Name} was refused {method} {route}: {why}.", camera, "refused") with
        {
            FoldKey = string.Join('|', "token", token.Id, SignInThrottle.BucketOf(source), method, route, camera, why),
            FoldWithin = RefusalFold,
        });
        return answer;
    }

    private static void AuditUnknown(HttpContext context, IPAddress? source, string description, string foldKey)
    {
        context.RequestServices.GetRequiredService<ApiMeasurements>().Refused(Measured);
        context.Record(new AuditEntry(AuditActions.AccessRefused, "refused", "system", null, null, null, null, description, source?.ToString())
        {
            FoldKey = "token|" + foldKey,
            FoldWithin = RefusalFold,
        });
    }

    /// <summary>The reason the refusals are measured under.</summary>
    private const string Measured = "token";

    private static IResult Refused(string detail) =>
        Problems.Of(StatusCodes.Status401Unauthorized, Problems.TokenRefused, "This token may not do this", detail);

    /// <summary>The route as it is mapped, never the path that was sent.</summary>
    private static string RouteOf(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint endpoint && endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null
            ? endpoint.RoutePattern.RawText?.TrimStart('/') ?? "a route"
            : "a route that does not exist";

    private static TokenGuard Guard(HttpContext context) => context.RequestServices.GetRequiredService<TokenGuard>();

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);

    private static LetIn? LetInOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[LetInKey] as LetIn;
    }

    /// <summary>The key of a <c>Bearer</c> authorization (empty when it has none); null when the request carries no bearer at all.</summary>
    private static string? Presented(HttpRequest request)
    {
        Microsoft.Extensions.Primitives.StringValues values = request.Headers.Authorization;
        string? bearer = null;
        foreach (string? value in values)
        {
            string header = value?.Trim() ?? string.Empty;
            if (header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) && (header.Length == Scheme.Length || header[Scheme.Length] is ' ' or '\t'))
            {
                // Two bearers are no one's: an empty key is never valid.
                bearer = bearer is null ? header[Scheme.Length..].Trim() : string.Empty;
            }
        }

        return bearer;
    }

    /// <summary>A route marked for tokens.</summary>
    public sealed class AcceptsTokenMetadata;

    /// <summary>A route for tokens alone, with the action the token needs the right to; null when any live token may call it.</summary>
    public sealed record TokenRouteMetadata(AccessAction? Action);

    /// <summary>The live token a request came with, and who it acts for.</summary>
    private sealed record LetIn(AccessToken Token, Principal Principal);
}

/// <summary>
/// What the token gate remembers between requests: its own throttle for wrong keys (the sign-in throttle's rules, apart from
/// sign-in's counts), and when each kind of refusal was last logged for a source or a token, so a flood is one warning each per window.
/// In memory, at most <see cref="MaxSources"/> of them; a restart forgets it. Threads: any.
/// </summary>
public sealed class TokenGuard(TimeProvider time)
{
    /// <summary>How long one kind of refusal, of a source or a token, is logged once.</summary>
    public static readonly TimeSpan LogWindow = TimeSpan.FromMinutes(1);

    /// <summary>The sources and tokens remembered for the log at most.</summary>
    public const int MaxSources = 10_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _logged = new(StringComparer.Ordinal);

    /// <summary>Wrong keys, per source.</summary>
    public SignInThrottle Throttle { get; } = new(time);

    /// <summary>True for the first refusal of <paramref name="kind"/> for <paramref name="bucket"/>, a source or a token's id, in a window: the one to log.</summary>
    public bool FirstInWindow(string kind, string bucket)
    {
        string key = kind + "|" + bucket;
        long now = time.GetTimestamp();
        lock (_gate)
        {
            if (_logged.TryGetValue(key, out long at) && time.GetElapsedTime(at, now) < LogWindow)
            {
                return false;
            }

            if (_logged.Count >= MaxSources)
            {
                foreach (string old in _logged.Where(entry => time.GetElapsedTime(entry.Value, now) >= LogWindow).Select(entry => entry.Key).ToList())
                {
                    _logged.Remove(old);
                }

                if (_logged.Count >= MaxSources)
                {
                    _logged.Clear();
                }
            }

            _logged[key] = now;
            return true;
        }
    }
}
