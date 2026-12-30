using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Mode tokens at the door. A request that carries <c>Authorization: Bearer</c> is a mode token's,
/// whatever else it carries:
/// <list type="bullet">
/// <item>Routed anywhere but a route marked <see cref="AcceptsToken"/> (<c>GET modes</c>, <c>PUT</c> and <c>DELETE modes/active</c>), it
/// answers 401 before anything else runs, a session cookie or not. The secret is not even looked at there. It is logged and audited as
/// "Access refused", folded per source and route.</item>
/// <item>A source is an IPv4 address or an IPv6 /64 (<see cref="SignInThrottle.BucketOf"/>), for the audit's folding and for the log, which
/// says each kind of refusal once per source per <see cref="TokenGuard.LogWindow"/>.</item>
/// <item>On such a route, the secret is checked first: a live token's is let in at once, whatever else came from its source, and is the
/// request's (<see cref="Token(HttpContext)"/>), which the route's access filter lets through (<see cref="Access.RequireAccess"/>). One
/// that was not given the right the route needs is refused as it is anywhere else; it is no guess, so it is not counted. A secret that is
/// not a live token's is counted per source in the tokens' own throttle (<see cref="TokenGuard.Throttle"/>, the sign-in throttle's rules
/// in an instance of its own, so it never delays a sign-in): 401, logged and audited, and 429 with <c>Retry-After</c> while that source
/// waits.</item>
/// </list>
/// A token is never a <see cref="Bullseye.Control.Domain.Access.Principal"/>, so no other access filter can let it through. The secret is
/// never logged, audited or answered. After <c>UseRouting</c>, before <see cref="Access.UseSessionGate"/>.
/// </summary>
public static class TokenGate
{
    /// <summary>What the throttle counts mode-token attempts under, beside the source's address.</summary>
    internal const string ThrottleName = "#mode-token";

    private const string Scheme = "Bearer";

    /// <summary>How long refusals from one source on one route fold into one audit row.</summary>
    private static readonly TimeSpan RefusalFold = TimeSpan.FromSeconds(60);

    private static readonly object RequestToken = new();

    /// <summary>The mode token the request was let in with, or null.</summary>
    public static AccessToken? Token(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[RequestToken] as AccessToken;
    }

    /// <summary>The creator of the request's token as they are now, with the token; null when no token was let in.</summary>
    public static Principal? TokenPrincipal(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return null;
    }

    /// <summary>
    /// Marks one of the three routes a mode token may call, with the right it needs there. The route still states its action with
    /// <see cref="Access.RequireAccess"/>.
    /// </summary>
    public static RouteHandlerBuilder AcceptsToken(this RouteHandlerBuilder route, TokenRights needed = TokenRights.None) => route.WithMetadata(new AcceptsTokenMetadata(needed));

    /// <summary>True when the route the request was sent to accepts a mode token.</summary>
    public static bool Accepts(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint()?.Metadata.GetMetadata<AcceptsTokenMetadata>() is not null;
    }

    public static IApplicationBuilder UseTokens(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Presented(context.Request) is not { } presented)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        IPAddress? source = ClientAddress.Of(context);
        string bucket = SignInThrottle.BucketOf(source);
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ApiMeasurements measurements = context.RequestServices.GetRequiredService<ApiMeasurements>();
        TokenGuard guard = context.RequestServices.GetRequiredService<TokenGuard>();
        string method = context.Request.Method;
        if (context.GetEndpoint()?.Metadata.GetMetadata<AcceptsTokenMetadata>() is not { } accepted)
        {
            await RefuseHereAsync().ConfigureAwait(false);
            return;
        }

        // The secret first: 256 random bits cost one hash to check, so a right token is never kept waiting for what others sent from its
        // source. Only a wrong one is counted, in the tokens' own throttle (never sign-in's).
        AccessToken? token = context.RequestServices.GetRequiredService<AccessTokens>().Verify(presented);
        if (token is not null)
        {
            // Everything after this lets the request's token through, so one without the right never becomes it.
            if (!accepted.LetsIn(token.Rights))
            {
                await RefuseHereAsync().ConfigureAwait(false);
                return;
            }

            context.Items[RequestToken] = token;
            await next(context).ConfigureAwait(false);
            return;
        }

        measurements.Refused("mode_token");
        SignInAdmission admission = guard.Throttle.Begin(source, ThrottleName);
        if (!admission.Allowed)
        {
            if (guard.FirstInWindow("waiting", bucket))
            {
                ControlLog.TokenTurnedAway(logger, source, admission.RetryAfterSeconds);
            }

            context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts", "Wait as long as Retry-After says and try again.")
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (guard.FirstInWindow("not-valid", bucket))
        {
            ControlLog.TokenNotValid(logger, source);
        }

        Audit(context, source, "A mode token that is not valid was refused.", string.Join('|', "not-valid", bucket));
        await Refusal("The token is not valid. It may have been revoked.").ExecuteAsync(context).ConfigureAwait(false);

        async Task RefuseHereAsync()
        {
            string route = context.GetEndpoint() is RouteEndpoint endpoint && endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null
                ? endpoint.RoutePattern.RawText?.TrimStart('/') ?? "a route"
                : "a route that does not exist";
            if (guard.FirstInWindow("elsewhere", bucket))
            {
                ControlLog.TokenElsewhere(logger, source, method, route);
            }

            measurements.Refused("mode_token");
            Audit(context, source, $"A mode token was refused {method} {route}.", string.Join('|', "elsewhere", bucket, method, route));
            await Refusal("A mode token only reads and switches the mode.").ExecuteAsync(context).ConfigureAwait(false);
        }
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
        Problems.Of(StatusCodes.Status401Unauthorized, Problems.TokenRefused, "This token may not do this", detail);

    private static void Audit(HttpContext context, IPAddress? source, string description, string foldKey)
    {
        var entry = new AuditEntry(AuditActions.AccessRefused, "refused", "system", null, null, null, null, description, source?.ToString())
        {
            FoldKey = "mode-token|" + foldKey,
            FoldWithin = RefusalFold,
        };
        context.Record(entry);
    }

    /// <summary>A route a mode token may call, and the right it needs there.</summary>
    public sealed class AcceptsTokenMetadata(TokenRights needed)
    {
        /// <summary>
        /// True for a set of rights that holds the needed one. A set that is not closed allows nothing, and a route that needs no right lets
        /// no token in.
        /// </summary>
        public bool LetsIn(TokenRights rights) => needed != TokenRights.None && TokenRightRules.IsClosed(rights) && rights.HasFlag(needed);
    }
}

/// <summary>
/// What the mode-token gate remembers between requests: its own throttle for wrong tokens (the sign-in throttle's rules, apart from
/// sign-in's counts), and when each kind of refusal was last logged for a source, so a flood is one warning per source per window.
/// In memory, at most <see cref="MaxSources"/> sources; a restart forgets it. Threads: any.
/// </summary>
public sealed class TokenGuard(TimeProvider time)
{
    /// <summary>How long a source's refusal of one kind is logged once.</summary>
    public static readonly TimeSpan LogWindow = TimeSpan.FromMinutes(1);

    /// <summary>The sources remembered for the log at most.</summary>
    public const int MaxSources = 10_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _logged = new(StringComparer.Ordinal);

    /// <summary>Wrong tokens, per source.</summary>
    public SignInThrottle Throttle { get; } = new(time);

    /// <summary>True for the first refusal of <paramref name="kind"/> from <paramref name="bucket"/> in a window: the one to log.</summary>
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
