using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules.Added;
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
/// <item>The routes for programs (<see cref="RequireToken"/>) are for programs alone: without a key they answer 401, whoever is signed in.</item>
/// <item>The key of an added module is taken on the routes for programs as a token's is, and on those for modules alone
/// (<see cref="ForModules"/>), which take no token. Anywhere else it answers 401. What it may do is its record's, as it is at this request:
/// <see cref="ModuleRefusals"/> says why not.</item>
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
    /// The maker of the request's token as they are now, with the token, or the added module; null when the request came with no key. A session's
    /// user is <see cref="SessionMiddleware.Principal"/>, so a route that does not ask for this one refuses every program.
    /// </summary>
    public static Principal? TokenPrincipal(this HttpContext context) => LetInOf(context)?.Principal;

    /// <summary>The program the request came from; null when it came with no key.</summary>
    public static ProgramCaller? Program(this HttpContext context) => LetInOf(context)?.Program;

    /// <summary>The access token of the request; null when it came with none, as an added module's does (<see cref="Program"/>).</summary>
    public static AccessToken? Token(this HttpContext context) => context.Program()?.Token;

    /// <summary>A watch over the program of the request, for as long as its stream of events is open.</summary>
    internal static IProgramWatch WatchProgram(this HttpContext context)
    {
        LetInProgram who = Who(context);
        IServiceProvider services = context.RequestServices;
        AccountStore accounts = services.GetRequiredService<AccountStore>();
        TimeProvider time = services.GetRequiredService<TimeProvider>();
        return who.Program.Token is { } token
            ? new TokenWatch(services.GetRequiredService<AccessTokens>(), accounts, token.Id, time)
            : new ModuleEventsWatch(services.GetRequiredService<AddedModuleStore>(), accounts, who.Key, time);
    }

    /// <summary>A watch over the key the request's module sent, for as long as its channel is open.</summary>
    internal static ModuleWatch WatchModule(this HttpContext context)
    {
        LetInProgram who = Who(context);
        IServiceProvider services = context.RequestServices;
        return new ModuleWatch(
            services.GetRequiredService<AddedModuleStore>(), services.GetRequiredService<AccountStore>(), who.Program.Module!.Number, who.Key, services.GetRequiredService<TimeProvider>());
    }

    /// <summary>
    /// Logs that the body of an added module's request was refused, one line a minute for each <paramref name="reason"/>: its key alone lets it
    /// send as many as its budget has. False when the request is no module's, and nothing was logged.
    /// </summary>
    internal static bool LogRefusedBody(this HttpContext context, ILogger logger, string path, string reason)
    {
        if (context.Program() is not { Module: not null } program)
        {
            return false;
        }

        if (Guard(context).FirstInWindow("body " + reason, program.Id, out int leftOut))
        {
            ControlLog.ModuleBodyRefused(logger, program.Id, path, reason, leftOut);
        }

        return true;
    }

    /// <summary>
    /// Marks a route of the app a token may call as well. Whether one may is decided by <see cref="Access.RequireAccess"/>: on a route without
    /// it, or with an action no token may do, no token is taken after all.
    /// </summary>
    public static RouteHandlerBuilder AcceptsToken(this RouteHandlerBuilder route) => route.WithMetadata(new AcceptsTokenMetadata());

    /// <summary>
    /// A route for programs, which no session opens. The token, or the added module, needs the right to <paramref name="action"/>, and is refused
    /// by its name without it; null lets any live token in, and any module that may do anything. The filter knows no camera: a route that tells of cameras asks
    /// <see cref="AccessControl.Decide"/> about each, and answers one the token may not read as one that does not exist
    /// (<see cref="RefuseHidden"/>).
    /// </summary>
    /// <exception cref="ArgumentException">No token may do <paramref name="action"/>.</exception>
    public static RouteHandlerBuilder RequireToken(this RouteHandlerBuilder route, AccessAction? action)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (action is { } stated && TokenRightRules.NeededFor(stated) == TokenRights.None)
        {
            throw new ArgumentException("No token may do this, so the route would let nobody in.", nameof(action));
        }

        route
            .AcceptsToken()
            .WithMetadata(new TokenRouteMetadata(action))
            .AddEndpointFilter(async (context, next) => RightRefusal(context.HttpContext, action) ?? await next(context).ConfigureAwait(false))
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return route;
    }

    /// <summary>A route for added modules alone: no session and no access token opens it.</summary>
    /// <param name="action">What the module needs the right to; null when it needs none.</param>
    /// <param name="always">
    /// True for what it needs to find out where it stands: it is answered before a person allowed it, while it is off and with developer mode off.
    /// </param>
    /// <exception cref="ArgumentException">No module may do <paramref name="action"/>.</exception>
    public static RouteHandlerBuilder ForModules(this RouteHandlerBuilder route, AccessAction? action, bool always = false)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (action is { } stated && ModuleRightRules.NeededFor(stated) == TokenRights.None)
        {
            throw new ArgumentException("No module may do this, so the route would let nobody in.", nameof(action));
        }

        route
            .WithMetadata(new ModuleRouteMetadata(action, always))
            .AddEndpointFilter(async (context, next) =>
                ModuleRefusal(context.HttpContext, Who(context.HttpContext).Program.Module!, action, always) ?? await next(context).ConfigureAwait(false))
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return always && action is null ? route : route.ProducesProblem(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// True when the route the request was sent to takes a program's key: it is marked for tokens, and its access filter decides on an action a
    /// token may be given, or it is for programs or for modules alone.
    /// </summary>
    public static bool Accepts(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.GetEndpoint()?.Metadata is { } metadata
            && (metadata.GetMetadata<ModuleRouteMetadata>() is not null
                || (metadata.GetMetadata<AcceptsTokenMetadata>() is not null
                    && (metadata.GetMetadata<TokenRouteMetadata>() is not null
                        || (Access.DecidedAction(metadata) is { } action && TokenRightRules.NeededFor(action) != TokenRights.None))));
    }

    /// <summary>
    /// Whom a live token acts for: its maker as they are now, with the token. Null while they are no active administrator, and the token is
    /// then refused.
    /// </summary>
    internal static Principal? PrincipalOf(AccessToken token, AccountStore accounts)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(accounts);
        return accounts.FindUser(token.CreatedBy) is { Role: Role.Admin, Status: UserStatus.Active } maker
            ? new Principal(maker.ToAccessUser(), token.ToApiToken())
            : null;
    }

    /// <summary>
    /// The added module to decide on, as it is now. Null while the administrator who made its key is no active one, and the key is refused then:
    /// it has not ended, and works again once they are.
    /// </summary>
    internal static Principal? PrincipalOf(ModuleCaller module, AccountStore accounts)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(accounts);
        return accounts.FindUser(module.Key.MakerId) is { Role: Role.Admin, Status: UserStatus.Active } ? Principal.Of(module.ToActor()) : null;
    }

    public static IApplicationBuilder UseTokens(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (Presented(context.Request) is not { } presented)
        {
            EndpointMetadataCollection? metadata = context.GetEndpoint()?.Metadata;
            bool forModules = metadata?.GetMetadata<ModuleRouteMetadata>() is not null;
            if (forModules || metadata?.GetMetadata<TokenRouteMetadata>() is not null)
            {
                context.RequestServices.GetRequiredService<ApiMeasurements>().Refused("token_required");
                await Problems.Of(
                    StatusCodes.Status401Unauthorized,
                    Problems.TokenRefused,
                    forModules ? "A module's key is needed" : "An access token is needed",
                    forModules
                        ? "This address is for modules. Send the module's key as Authorization: Bearer."
                        : "This address is for programs. Send an access token as Authorization: Bearer.").ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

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
            if (LetModuleIn(context, presented) is { } refusal)
            {
                await refusal.ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
            return;
        }

        if (context.GetEndpoint()!.Metadata.GetMetadata<ModuleRouteMetadata>() is not null)
        {
            await RefuseToken(context, token, "the address is for modules", cameraId: null, Refused("No token can be used here.")).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (PrincipalOf(token, context.RequestServices.GetRequiredService<AccountStore>()) is not { } principal)
        {
            await RefuseToken(
                context,
                token,
                "the administrator who made it is not active",
                cameraId: null,
                Refused("The administrator who made this token is disabled, or is no administrator any more. The token is refused as long as that is so.")).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        LetIn(context, new LetInProgram(ProgramCaller.Of(token), principal, presented));
        await next(context).ConfigureAwait(false);
    });

    private static void LetIn(HttpContext context, LetInProgram who)
    {
        context.LeaveSessionOut();
        context.Items[LetInKey] = who;
    }

    /// <summary>
    /// Lets the added module in whose key was presented: null when it is, else the answer that refuses it. Its use is noted only then, so a key that
    /// is presented while its maker is disabled stays unused. What the module may do is the route's to decide.
    /// </summary>
    private static IResult? LetModuleIn(HttpContext context, string key)
    {
        AddedModuleStore modules = context.RequestServices.GetRequiredService<AddedModuleStore>();
        DateTimeOffset now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (modules.FindByKey(key, now) is not { Stage: ModuleStage.Live } found)
        {
            return RefuseKey(context);
        }

        EndpointMetadataCollection metadata = context.GetEndpoint()!.Metadata;
        if (metadata.GetMetadata<ModuleRouteMetadata>() is null && metadata.GetMetadata<TokenRouteMetadata>() is null)
        {
            return RefuseModule(context, found, "no module can be used there", cameraId: null, RefusedModule("No module can be used here."));
        }

        if (PrincipalOf(found, context.RequestServices.GetRequiredService<AccountStore>()) is null)
        {
            return RefuseModule(
                context,
                found,
                "the administrator who made its key is not active",
                cameraId: null,
                RefusedModule("The administrator who made this module's key is disabled. The key is refused as long as that is so."));
        }

        // As the module is once its use is written, which may be later than it was found. One that was removed since has no key any more.
        if (modules.Use(found, key, now) is not { } module)
        {
            return RefuseGone(context, found);
        }

        LetIn(context, new LetInProgram(ProgramCaller.Of(module), Principal.Of(module.ToActor()), key));
        return null;
    }

    /// <summary>The answer to a module that was removed while its request was on its way.</summary>
    internal static IResult RefuseGone(HttpContext context) => RefuseGone(context, Who(context).Program.Module!);

    private static IResult RefuseGone(HttpContext context, ModuleCaller module) =>
        RefuseModule(context, module, "its key has ended", cameraId: null, RefusedModule("The key is not valid any more."));

    /// <summary>
    /// Decides <paramref name="action"/> for the request's program: the answer that refuses it, or null when it may go on, which is then
    /// written as a token's last use.
    /// </summary>
    internal static IResult? Refusal(HttpContext context, AccessAction action, string? cameraId)
    {
        LetInProgram who = Who(context);
        AccessDecision decision = AccessControl.Decide(who.Principal, action, cameraId);
        if (who.Program.Token is not { } token)
        {
            ModuleCaller module = who.Program.Module!;

            // Where the module stands is asked here too, and not left to the route: the decision knows its rights and cameras alone.
            return ModuleRefusal(context, module, action, always: false)
                ?? (decision.Allowed ? null : RefuseModule(context, module, "it may not do this there", cameraId, Problems.Of(
                    StatusCodes.Status403Forbidden, Problems.Forbidden, "This module may not do this", decision.Reason.ToString())));
        }

        if (decision.Allowed)
        {
            return EndedRefusal(context, token, cameraId);
        }

        // A stored set of rights that is not closed allows nothing, so for it too the answer is the right that is missing.
        if (decision.Reason is AccessReason.TokenRightMissing or AccessReason.TokenTooNarrow)
        {
            return RefuseRight(context, token, action, cameraId);
        }

        return RefuseToken(context, token, "it may not do this there", cameraId, Problems.Of(
            StatusCodes.Status403Forbidden, Problems.Forbidden, "This token may not do this", decision.Reason.ToString()));
    }

    /// <summary>
    /// <see cref="Refusal"/> for a route for programs: only the right is asked for, as the route is about every camera the program may read.
    /// The token acts for an active administrator, who may do all that a right opens.
    /// </summary>
    private static IResult? RightRefusal(HttpContext context, AccessAction? action)
    {
        ProgramCaller who = Who(context).Program;
        if (who.Token is not { } token)
        {
            return ModuleRefusal(context, who.Module!, action, always: false);
        }

        return action is { } needed && !TokenRightRules.Allows(token.Rights, needed)
            ? RefuseRight(context, token, needed, cameraId: null)
            : EndedRefusal(context, token, cameraId: null);
    }

    /// <summary>
    /// The answer to a module that may do nothing now, unless <paramref name="always"/>, or that was not given the right to
    /// <paramref name="action"/>; null when it may go on.
    /// </summary>
    private static IResult? ModuleRefusal(HttpContext context, ModuleCaller module, AccessAction? action, bool always)
    {
        if (!always && ModuleRefusals.StandingOf(module, context.RequestServices.GetRequiredService<AddedModuleStore>()) is { } standing)
        {
            string why = standing switch
            {
                ModuleRefusals.DeveloperModeOff => "developer mode is off",
                ModuleRefusals.NotAllowedYet => "it is not allowed yet",
                _ => "it is off",
            };
            return RefuseModule(context, module, why, cameraId: null, ModuleRefusals.Of(standing, ModuleRefusals.DetailOf(standing)));
        }

        if (action is not { } needed || ModuleRightRules.Allows(module.Rights, needed))
        {
            return null;
        }

        TokenRights right = ModuleRightRules.NeededFor(needed);
        if (right == TokenRights.None)
        {
            return RefuseModule(context, module, "no module may do it", cameraId: null, Problems.Of(
                StatusCodes.Status403Forbidden, Problems.Forbidden, "This module may not do this", "No module may do this."));
        }

        string name = ModuleRightRules.NamesOf(right)[0];
        return RefuseModule(
            context,
            module,
            $"it may not {(right == TokenRights.SendEvents ? "send events" : RightWords.Of(right))}",
            cameraId: null,
            ModuleRefusals.Of(ModuleRefusals.RightMissing, $"The module was not given the right {name}. An administrator can give it.", right: name));
    }

    /// <summary>
    /// Answers <paramref name="missing"/> to a program that asked for a camera it may not read, or for what is that camera's: word for word the
    /// answer when there is no such thing. That it was refused is known to the log and the audit alone.
    /// </summary>
    internal static IResult RefuseHidden(HttpContext context, string cameraId, IResult missing)
    {
        const string Why = "the camera is not one of its own";
        ProgramCaller who = Who(context).Program;
        return who.Token is { } token
            ? RefuseToken(context, token, Why, cameraId, missing)
            : RefuseModule(context, who.Module!, Why, cameraId, missing);
    }

    /// <summary>Writes the token's use; the refusal when it was revoked or expired while the request was on its way here.</summary>
    private static IResult? EndedRefusal(HttpContext context, AccessToken token, string? cameraId) =>
        context.RequestServices.GetRequiredService<AccessTokens>().Use(token) is not null
            ? null
            : RefuseToken(context, token, "it was revoked or has expired", cameraId, Refused(NotValid));

    private static IResult RefuseRight(HttpContext context, AccessToken token, AccessAction action, string? cameraId)
    {
        TokenRights needed = TokenRightRules.NeededFor(action);
        string right = TokenRightRules.WireName(needed);
        context.RequestServices.GetRequiredService<RefusedRights>().Note(token.Id, needed);
        return RefuseToken(context, token, $"it may not {RightWords.Of(needed)}", cameraId, Problems.Of(
            StatusCodes.Status403Forbidden,
            Problems.TokenRightMissing,
            "This token lacks a right",
            $"The token was not given the right {right}. A token's rights never change: an administrator can make a new one that has it.",
            extensions: new Dictionary<string, object?> { ["right"] = right }));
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
    private static IResult RefuseToken(HttpContext context, AccessToken token, string why, string? cameraId, IResult answer) =>
        Refuse(context, ProgramCaller.Of(token), why, cameraId, answer);

    /// <summary>The same for an added module.</summary>
    private static IResult RefuseModule(HttpContext context, ModuleCaller module, string why, string? cameraId, IResult answer) =>
        Refuse(context, ProgramCaller.Of(module), why, cameraId, answer);

    private static IResult Refuse(HttpContext context, ProgramCaller who, string why, string? cameraId, IResult answer)
    {
        IPAddress? source = ClientAddress.Of(context);
        string method = context.Request.Method;
        string route = RouteOf(context);
        if (Guard(context).FirstInWindow(why, who.Id))
        {
            if (who.Module is null)
            {
                ControlLog.TokenDenied(Logger(context), who.Id, source, method, route, why);
            }
            else
            {
                ControlLog.ModuleDenied(Logger(context), who.Id, source, method, route, why);
            }
        }

        context.RequestServices.GetRequiredService<ApiMeasurements>().Refused(Measured);
        string? camera = CameraIds.IsCanonical(cameraId) ? cameraId : null;
        context.Record(context.AuditAs(who, AuditActions.AccessRefused, $"{who.Name} was refused {method} {route}: {why}.", camera, "refused") with
        {
            FoldKey = string.Join('|', "token", who.Id, SignInThrottle.BucketOf(source), method, route, camera, why),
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

    private static IResult RefusedModule(string detail) =>
        Problems.Of(StatusCodes.Status401Unauthorized, Problems.TokenRefused, "This module may not do this", detail);

    /// <summary>The route as it is mapped, never the path that was sent.</summary>
    private static string RouteOf(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint endpoint && endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null
            ? endpoint.RoutePattern.RawText?.TrimStart('/') ?? "a route"
            : "a route that does not exist";

    private static TokenGuard Guard(HttpContext context) => context.RequestServices.GetRequiredService<TokenGuard>();

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);

    private static LetInProgram? LetInOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items[LetInKey] as LetInProgram;
    }

    private static LetInProgram Who(HttpContext context) => LetInOf(context) ?? throw new InvalidOperationException("The request brought no key.");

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

    /// <summary>A route for programs, with the action the program needs the right to; null when any live token may call it.</summary>
    public sealed record TokenRouteMetadata(AccessAction? Action);

    /// <summary>A route for added modules alone (<see cref="ForModules"/>).</summary>
    public sealed record ModuleRouteMetadata(AccessAction? Action, bool Always);

    /// <summary>The program a request came from, and who to decide on. Its key is kept for the watch of a stream alone, and is never written anywhere.</summary>
    private sealed class LetInProgram(ProgramCaller program, Principal principal, string key)
    {
        public ProgramCaller Program { get; } = program;

        public Principal Principal { get; } = principal;

        public string Key { get; } = key;
    }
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
    private readonly Dictionary<string, (long At, int LeftOut)> _logged = new(StringComparer.Ordinal);

    /// <summary>Wrong keys, per source.</summary>
    public SignInThrottle Throttle { get; } = new(time);

    /// <summary>True for the first refusal of <paramref name="kind"/> for <paramref name="bucket"/>, a source or a token's id, in a window: the one to log.</summary>
    public bool FirstInWindow(string kind, string bucket) => FirstInWindow(kind, bucket, out _);

    /// <inheritdoc cref="FirstInWindow(string, string)"/>
    /// <param name="leftOut">How many were not logged since the last one that was, for the line to say.</param>
    public bool FirstInWindow(string kind, string bucket, out int leftOut)
    {
        string key = kind + "|" + bucket;
        long now = time.GetTimestamp();
        lock (_gate)
        {
            bool isKnown = _logged.TryGetValue(key, out (long At, int LeftOut) last);
            leftOut = last.LeftOut;
            if (isKnown && time.GetElapsedTime(last.At, now) < LogWindow)
            {
                _logged[key] = (last.At, ++leftOut);
                return false;
            }

            if (_logged.Count >= MaxSources)
            {
                foreach (string old in _logged.Where(entry => time.GetElapsedTime(entry.Value.At, now) >= LogWindow).Select(entry => entry.Key).ToList())
                {
                    _logged.Remove(old);
                }

                if (_logged.Count >= MaxSources)
                {
                    _logged.Clear();
                }
            }

            _logged[key] = (now, 0);
            return true;
        }
    }
}
