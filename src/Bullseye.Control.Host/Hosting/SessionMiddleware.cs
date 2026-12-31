using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Finds who is asking, and refuses changes that another site asks for.
/// <para>
/// Two cookies. The session cookie (<see cref="CookieName"/>) is the session: <c>Path=/</c>, at
/// most the longest session the settings allow when it is set (<see cref="AccountStore.Limits"/>). The known-browser cookie
/// (<see cref="BrowserCookieName"/>) gives no access at all; it only lets the sign-in throttle
/// tell a browser that has signed in before from a guesser on the same address, so it goes to the
/// sign-in route only (<see cref="BrowserCookiePath"/>) and lives
/// <see cref="AccountStore.KnownBrowserLifetime"/>. Both are HttpOnly, SameSite=Strict, Secure
/// when the request came over HTTPS, and have no Domain. The server sets the known-browser
/// cookie at every sign-in and setup and never deletes it; it deletes the session cookie at
/// sign-out and whenever the cookie names no live session.
/// </para>
/// <para>
/// Cross-site requests. The session is a cookie the browser sends by itself, so a page on any
/// site could make the browser send a request with it. Two things stand against that: the cookies
/// are SameSite=Strict, and a request that changes something (any method but GET, HEAD and
/// OPTIONS) or opens a WebSocket must carry no <c>Origin</c> header or the site's own, and no
/// <c>Sec-Fetch-Site</c> header or one that says <c>same-origin</c> (or <c>none</c>, a request the
/// user made). Browsers send <c>Origin</c> on every such request; one that brings the session
/// cookie and neither header is refused too (<see cref="SaysWhereItCameFrom"/>). No custom
/// header is asked for: the web app sends none, and SameSite with these checks covers the same ground.
/// </para>
/// </summary>
public static class SessionMiddleware
{
    public const string CookieName = "bullseye_session";
    public const string BrowserCookieName = "bullseye_browser";
    public const string BrowserCookiePath = "/api/v1/session";

    private const int MaxLoggedOrigin = 100;

    private static readonly object UserKey = new();
    private static readonly object CookieWrittenKey = new();

    public static UserRecord? SignedInUser(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[UserKey] as UserRecord;
    }

    /// <summary>
    /// The signed-in user as access control sees them: their level, permissions and scopes as the store holds
    /// them now. The record was read from the store for this request (<c>FindSession</c> reads the user's row),
    /// so a change an admin made applies at the next request without waiting for anything to lapse.
    /// </summary>
    public static Principal? Principal(this HttpContext context) =>
        context.SignedInUser() is { } user ? new Principal(user.ToAccessUser()) : null;

    /// <summary>
    /// Leaves the session a request brought out of it, for the token gate: the request is a token's, and nothing after may take the user
    /// signed in beside it for who is asking. The session itself goes on.
    /// </summary>
    internal static void LeaveSessionOut(this HttpContext context) => context.Items.Remove(UserKey);

    /// <summary>
    /// A signed-in user who must change their password (an admin set it, or made the account with it) reaches only
    /// <c>GET session</c>, <c>PUT session/password</c>, <c>DELETE session</c> and the UI text catalogs (<c>GET i18n/…</c>,
    /// for that screen's own words): every other route under
    /// <c>/api</c> answers 403 <see cref="Problems.PasswordChangeRequired"/>. After <see cref="UseSessions"/>.
    /// By design the gate covers the open routes too (invites, <c>POST session</c>, setup) for a request that carries
    /// a signed-in must-change session: that person has an account and has one thing to do first.
    /// </summary>
    public static IApplicationBuilder UsePasswordChangeGate(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.SignedInUser() is { MustChangePassword: true } user
            && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !IsSessionRoute(context.Request))
        {
            ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
            string method = context.Request.Method;
            PathString path = new(CameraNotifyApi.LoggedPath(context.Request.Path));
            ControlLog.PasswordChangeRequired(logger, user.Id, method, path);
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("password_change_required");
            await Problems.Of(StatusCodes.Status403Forbidden, Problems.PasswordChangeRequired, "Choose a new password to go on", "Change your password first.").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    });

    private static bool IsSessionRoute(HttpRequest request)
    {
        string path = request.Path.Value?.TrimEnd('/') ?? string.Empty;
        bool session = (HttpMethods.IsGet(request.Method) || HttpMethods.IsDelete(request.Method))
            && string.Equals(path, "/api/v1/session", StringComparison.OrdinalIgnoreCase);
        bool password = HttpMethods.IsPut(request.Method)
            && string.Equals(path, "/api/v1/session/password", StringComparison.OrdinalIgnoreCase);

        // The words of the change-password screen itself.
        bool catalog = HttpMethods.IsGet(request.Method)
            && path.StartsWith(I18nApi.PathPrefix, StringComparison.OrdinalIgnoreCase);
        return session || password || catalog;
    }

    /// <summary>
    /// True when the request is not from another site: its <c>Origin</c> is absent or the
    /// scheme, host and port the request was sent to, and its <c>Sec-Fetch-Site</c> is absent,
    /// <c>same-origin</c> or <c>none</c>. <c>Origin: null</c> (a sandboxed frame, a redirect
    /// across sites) is another site.
    /// </summary>
    public static bool IsSameOrigin(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length > 0 && fetchSite is not ("same-origin" or "none"))
        {
            return false;
        }

        string origin = request.Headers.Origin.ToString();
        if (origin.Length == 0)
        {
            return true;
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? from) || from.AbsolutePath != "/" || from.Query.Length > 0)
        {
            return false;
        }

        int port = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return string.Equals(from.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(from.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && from.Port == port;
    }

    /// <summary>
    /// True when the request carries <c>Origin</c> or <c>Sec-Fetch-Site</c>. Every current browser
    /// sends one of them on a request that changes something; a change that brings the session
    /// cookie and neither header comes from a browser too old to tell, and is refused rather than
    /// left to SameSite alone. A client without a cookie (a script, a test) is not asked.
    /// </summary>
    public static bool SaysWhereItCameFrom(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Headers.Origin.ToString().Length > 0 || request.Headers["Sec-Fetch-Site"].ToString().Length > 0;
    }

    public static IApplicationBuilder UseSessions(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        HttpRequest request = context.Request;
        bool changes = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method));
        bool guarded = changes || context.WebSockets.IsWebSocketRequest;
        if (guarded && (!IsSameOrigin(request) || (SessionToken(context) is not null && !SaysWhereItCameFrom(request))))
        {
            string origin = request.Headers.Origin.ToString();
            ControlLog.CrossOrigin(
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory),
                request.Method,
                new PathString(CameraNotifyApi.LoggedPath(request.Path)),
                ClientAddress.Of(context),
                origin.Length > MaxLoggedOrigin ? origin[..MaxLoggedOrigin] : origin,
                request.Headers["Sec-Fetch-Site"].ToString());
            context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("cross_origin");
            await Problems.Of(StatusCodes.Status403Forbidden, Problems.CrossOrigin, "This request did not come from this site").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        AccountStore accounts = context.RequestServices.GetRequiredService<AccountStore>();
        if (SessionToken(context) is { } token)
        {
            SessionLookup found = accounts.LookUpSession(token);
            if (found.User is { } user)
            {
                context.Items[UserKey] = user;
            }
            else
            {
                Refused(context, accounts, found);

                // The cookie names no live session: drop it, unless the route sets a new one.
                context.Response.OnStarting(() =>
                {
                    if (!context.Items.ContainsKey(CookieWrittenKey))
                    {
                        DeleteSessionCookie(context);
                    }

                    return Task.CompletedTask;
                });
            }

            await next(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);

        // No cookie at all says something only where a session was wanted: cameras' notifications, shares and health
        // probes come without one every time.
        if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
        {
            Refused(context, accounts, new SessionLookup(null, SessionRefusal.NoCookie, null, null, null));
        }
    });

    /// <summary>
    /// Says once for the request why it had no live session, and counts it (<c>bullseye.control.sessions.refused</c>): the
    /// evidence for a user who is signed out sooner than the settings say. Never the token, nor any address.
    /// </summary>
    private static void Refused(HttpContext context, AccountStore accounts, SessionLookup found)
    {
        accounts.CountRefusal(found.Refusal);
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        var path = new PathString(CameraNotifyApi.LoggedPath(context.Request.Path));

        // No cookie is every signed-out page, probe and script, and an unknown token is anyone's to make up: counted, and said
        // only at Debug. The rest end a real session, said at Information once per session in RepeatWindow.
        if (found.Refusal is SessionRefusal.NoCookie or SessionRefusal.UnknownToken)
        {
            string missing = SessionRefusals.Name(found.Refusal);
            ControlLog.SessionMissing(logger, context.Request.Method, path, missing);
            return;
        }

        if (!logger.IsEnabled(LogLevel.Information)
            || !Said.FirstIn($"{found.UserId}:{found.OpenedMs}", context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()))
        {
            return;
        }

        SessionLimits limits = accounts.Limits;
        string reason = SessionRefusals.Name(found.Refusal);
        string idleFor = Words(found.IdleFor);
        string age = Words(found.Age);
        string idleLimit = Words(limits.Idle);
        string longest = Words(limits.Lifetime);
        ControlLog.SessionRefused(logger, context.Request.Method, path, reason, found.UserId ?? "-", idleFor, age, idleLimit, longest);
    }

    /// <summary>A session's refusal is said at most once in this long (a burst of requests with an ended cookie is one line).</summary>
    internal static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(10);

    private static readonly RecentKeys Said = new(RepeatWindow, 1024);

    /// <summary>
    /// The keys seen within a window, at most a bounded number of them: when full, the ones past the window go, and if none
    /// has, all go (a flood then says a line again, never grows the memory).
    /// </summary>
    internal sealed class RecentKeys(TimeSpan window, int capacity)
    {
        private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        /// <summary>True when the key was not seen within the window before <paramref name="now"/>; it is seen now.</summary>
        public bool FirstIn(string key, DateTimeOffset now)
        {
            lock (_gate)
            {
                if (_seen.TryGetValue(key, out DateTimeOffset at) && now - at < window)
                {
                    return false;
                }

                if (_seen.Count >= capacity)
                {
                    foreach (string old in _seen.Where(pair => now - pair.Value >= window).Select(pair => pair.Key).ToList())
                    {
                        _seen.Remove(old);
                    }

                    if (_seen.Count >= capacity)
                    {
                        _seen.Clear();
                    }
                }

                _seen[key] = now;
                return true;
            }
        }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _seen.Count;
                }
            }
        }
    }

    /// <summary>A length of time in a log line: whole days from a day up, else hours and minutes; "-" for none.</summary>
    internal static string Words(TimeSpan? span) => span switch
    {
        null => "-",
        { TotalDays: >= 1 } days => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{days.TotalDays:0.#} days"),
        { } hours => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)hours.TotalHours} h {hours.Minutes} min"),
    };

    /// <summary>
    /// The session cookie's value as the request carried it, or null. Null too once the request was let in as an access token's: a cookie
    /// that came beside the token opens nothing for it and holds nothing open.
    /// </summary>
    public static string? SessionToken(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Token() is null ? PlainHttpCookies.Read(context, CookieName) : null;
    }

    /// <summary>The known-browser cookie's value as the request carried it, or null. Only the session route receives it.</summary>
    public static string? BrowserToken(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return PlainHttpCookies.Read(context, BrowserCookieName);
    }

    /// <summary>Sets both cookies: the session, and the known browser (which renews its life even when the token is the one that came).</summary>
    public static void SetCookies(HttpContext context, string sessionToken, string browserToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrEmpty(sessionToken);
        ArgumentException.ThrowIfNullOrEmpty(browserToken);
        context.Items[CookieWrittenKey] = true;
        // The cookie lives as long as the session can: the longest session the settings allow now.
        TimeSpan longest = context.RequestServices.GetRequiredService<AccountStore>().Limits.Lifetime;
        PlainHttpCookies.Append(context, CookieName, sessionToken, Options(context, "/", longest));
        PlainHttpCookies.Append(context, BrowserCookieName, browserToken, Options(context, BrowserCookiePath, AccountStore.KnownBrowserLifetime));
    }

    /// <summary>Tells the browser to drop the session cookie. The known-browser cookie is never deleted by the server.</summary>
    public static void DeleteSessionCookie(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Items[CookieWrittenKey] = true;
        PlainHttpCookies.Delete(context, CookieName, Options(context, "/", null));
    }

    /// <summary>An address as it may be logged; "unknown" when there is none.</summary>
    internal static string SourceText(IPAddress? address) => address?.ToString() ?? "unknown";

    /// <summary>
    /// <c>Secure</c> follows the scheme the browser used: HTTPS to the box, or behind a trusted
    /// proxy the forwarded proto. The path is under the base path the proxy serves the box at
    /// (<see cref="HttpRequest.PathBase"/>), or the browser would never send the cookie back.
    /// </summary>
    private static CookieOptions Options(HttpContext context, string path, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = context.Request.IsHttps,
        Path = context.Request.PathBase.HasValue ? context.Request.PathBase.Add(path == "/" ? PathString.Empty : new PathString(path)).Value : path,
        MaxAge = maxAge,
        IsEssential = true,
    };
}
