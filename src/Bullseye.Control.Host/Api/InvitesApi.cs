using System.Globalization;
using System.Net;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Opening an invite: the two routes that answer without a session, because the person has no account to sign in
/// with yet. The token is a 256-bit secret; it travels in the request body only (the link carries it in a URL
/// fragment, which a browser never sends), and no answer, log line or problem repeats it.
/// <para>
/// Guessing is throttled with the sign-in throttle, counted under one name of its own (<c>#invite</c>) per address. A
/// token that is unknown, used or expired gets the same answer, so the answer says nothing of which.
/// </para>
/// </summary>
public static class InvitesApi
{
    /// <summary>The name the throttle counts invite attempts under. No user name starts with a hash sign by accident that matters: it is only a counter key.</summary>
    internal const string ThrottleName = "#invite";

    /// <summary>A token (43 characters) and a password (at most 256), every character written as a six-byte escape, fit in this.</summary>
    public const int MaxBodyBytes = 4 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder invites = api.MapGroup(string.Empty).WithTags("Invites");

        // Open: the person has no account yet. Guessing is throttled like a sign-in.
        invites.MapPost("invites/inspect", InspectAsync)
            .AllowWithoutSession()
            .WithName("InspectInvite")
            .TakesJson<InviteInspectRequest>()
            .Produces<InviteInspectModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        invites.MapPost("invites/accept", AcceptAsync)
            .AllowWithoutSession()
            .WithName("AcceptInvite")
            .TakesJson<InviteAcceptRequest>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static async Task<IResult> InspectAsync(HttpContext context, AccountStore accounts, SignInThrottle throttle, ILoggerFactory loggers)
    {
        JsonBody.Read<InviteInspectRequest> body = await JsonBody.ReadAsync<InviteInspectRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        IPAddress? source = ClientAddress.Of(context);
        if (Admit(context, throttle, logger, source) is { } turnedAway)
        {
            return turnedAway;
        }

        if (accounts.InspectInvite(body.Value!.Token) is not { } invite)
        {
            ControlLog.InviteRefused(logger, source);
            return NotValid();
        }

        throttle.Succeeded(source, ThrottleName);
        return Results.Ok(new InviteInspectModel(invite.UserName, invite.ExpiresUtc));
    }

    private static async Task<IResult> AcceptAsync(HttpContext context, AccountStore accounts, SignInThrottle throttle, ILoggerFactory loggers)
    {
        JsonBody.Read<InviteAcceptRequest> body = await JsonBody.ReadAsync<InviteAcceptRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        IPAddress? source = ClientAddress.Of(context);
        if (Admit(context, throttle, logger, source) is { } turnedAway)
        {
            return turnedAway;
        }

        InviteAcceptRequest request = body.Value!;
        if (accounts.InspectInvite(request.Token) is not { } invite)
        {
            ControlLog.InviteRefused(logger, source);
            return NotValid();
        }

        // The token is right from here on: a password the rules refuse is no guess at a token.
        throttle.Succeeded(source, ThrottleName);
        if (AccountRules.CheckPassword(request.Password, invite.UserName) is { } problem)
        {
            return Problems.Invalid(new FieldError("password", problem.Message));
        }

        UserRecord? user;
        try
        {
            user = accounts.AcceptInvite(request.Token, request.Password!);
        }
        catch (ArgumentException)
        {
            return Problems.Invalid(new FieldError("password", "This password cannot be used."));
        }

        if (user is null)
        {
            // Used by someone else between the look and the use.
            ControlLog.InviteRefused(logger, source);
            return NotValid();
        }

        SessionTokens tokens = accounts.OpenSessionFromBrowser(user.Id, SessionMiddleware.BrowserToken(context));
        SessionMiddleware.SetCookies(context, tokens.SessionToken, tokens.BrowserToken);
        ControlLog.InviteAccepted(logger, user.Name, source);
        context.Record(context.AuditAs(user, AuditActions.InviteAccepted, $"{user.Name} accepted their invite."));
        context.Record(context.AuditAs(user, AuditActions.SignIn, $"{user.Name} signed in."));
        return Results.NoContent();
    }

    /// <summary>Counts the attempt; the answer to give when the address has made too many, otherwise null. A right token takes the count back.</summary>
    private static IResult? Admit(HttpContext context, SignInThrottle throttle, ILogger logger, IPAddress? source)
    {
        SignInAdmission admission = throttle.Begin(source, ThrottleName);
        if (admission.Allowed)
        {
            return null;
        }

        ControlLog.InviteTurnedAway(logger, source, admission.RetryAfterSeconds);
        context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts", "Wait as long as Retry-After says and try again.");
    }

    private static IResult NotValid() =>
        Problems.Of(StatusCodes.Status404NotFound, Problems.InviteNotValid, "This invite is not valid", "It may have been used or may have expired. Ask for a new one.");
}
