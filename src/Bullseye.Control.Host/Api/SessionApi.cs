using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Who is signed in, the first-run setup, signing in and out. The three routes that need no
/// session are here. Signing in goes through <see cref="SignInService"/> only: it holds the
/// throttle, the password check and the session in the one right order.
/// </summary>
public static class SessionApi
{
    /// <summary>
    /// The largest body <c>POST session</c> and <c>POST setup</c> read. A name of
    /// <see cref="AccountRules.MaxNameLength"/> and a password of <see cref="PasswordHasher.MaxPasswordLength"/>
    /// characters, every one written as a six-byte escape, fit in a quarter of it.
    /// </summary>
    public const int MaxCredentialsBytes = 4 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder session = api.MapGroup(string.Empty).WithTags("Session");

        session.MapGet("session", (HttpContext context, AccountStore accounts) =>
            context.SignedInUser() is { } user ? SessionModel.SignedIn(user.Name)
            : accounts.AnyUser() ? SessionModel.SignedOut
            : SessionModel.Setup)
            .AllowWithoutSession()
            .WithName("GetSession");

        session.MapPost("setup", SetUpAsync)
            .AllowWithoutSession()
            .WithName("SetUp")
            .TakesJson<CredentialsModel>()
            .Produces<SessionModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        session.MapPost("session", SignInAsync)
            .AllowWithoutSession()
            .WithName("SignIn")
            .TakesJson<CredentialsModel>()
            .Produces<SessionModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Sign-out is checked with AddCamera only because the Phase 1 action list has no "any
        // signed-in user" action and the one user is an admin. When Phase 5 adds viewers, sign-out
        // states no action and relies on the session gate alone (Access.UseSessionGate).
        session.MapDelete("session", (HttpContext context, AccountStore accounts, ILoggerFactory loggers) =>
        {
            accounts.CloseSession(SessionMiddleware.SessionToken(context));
            SessionMiddleware.DeleteSessionCookie(context);
            UserRecord user = context.SignedInUser()!;
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.SignedOut(logger, user.Name);
            return Results.NoContent();
        })
        .RequireAccess(AccessAction.AddCamera)
        .WithName("SignOut")
        .Produces(StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> SetUpAsync(HttpContext context, AccountStore accounts, ControlOptions options, ILoggerFactory loggers)
    {
        // Before anything else, the body included: a page whose name was rebound to this box must not claim it.
        if (!HostNames.MaySetUp(context.Request.Host, options.Hostnames))
        {
            ILogger refusedLogger = loggers.CreateLogger(ControlLog.ApiCategory);
            IPAddress? from = ClientAddress.Of(context);
            ControlLog.SetupAddressRefused(refusedLogger, from);
            return Problems.Of(
                StatusCodes.Status403Forbidden,
                Problems.SetupAddress,
                "The first account can only be made through the box's own address",
                $"Open this page by the box's IP address to make the first account, or list the name you use in {HostNames.Variable}, or set {FirstAdminFromEnvironment.UserVariable} and {FirstAdminFromEnvironment.PasswordVariable}.");
        }

        JsonBody.Read<CredentialsModel> body = await JsonBody.ReadAsync<CredentialsModel>(context, MaxCredentialsBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (accounts.AnyUser())
        {
            return SetupDone();
        }

        CredentialsModel request = body.Value!;
        IReadOnlyList<AccountProblem> problems = AccountRules.Check(request.Username, request.Password);
        if (problems.Count > 0)
        {
            return Problems.Invalid([.. problems.Select(problem => new FieldError(problem.Path, problem.Message))]);
        }

        UserRecord? user;
        try
        {
            user = accounts.CreateFirstAdmin(request.Username!, request.Password!);
        }
        catch (ArgumentException)
        {
            // The rules above refuse everything the store refuses; this is only a second line.
            return Problems.Invalid(new FieldError(AccountRules.NameField, "This user name or password cannot be used."));
        }

        if (user is null)
        {
            // Another browser made the account between the look above and the insert.
            return SetupDone();
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.FirstAdmin(logger, user.Name, "on the first-run screen");
        SessionTokens tokens = accounts.OpenSessionFromBrowser(user.Id, browserToken: null);
        SessionMiddleware.SetCookies(context, tokens.SessionToken, tokens.BrowserToken);
        return Results.Ok(SessionModel.SignedIn(user.Name));
    }

    private static async Task<IResult> SignInAsync(HttpContext context, AccountStore accounts, SignInService signIn, ILoggerFactory loggers)
    {
        JsonBody.Read<CredentialsModel> body = await JsonBody.ReadAsync<CredentialsModel>(context, MaxCredentialsBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        // A sign-in that brings a session ends it first, whatever comes of the sign-in.
        string? previous = SessionMiddleware.SessionToken(context);
        if (previous is not null)
        {
            accounts.CloseSession(previous);
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        IPAddress? source = ClientAddress.Of(context);
        CredentialsModel request = body.Value!;
        SignInResult result;
        try
        {
            result = await signIn.SignInAsync(request.Username, request.Password, source, SessionMiddleware.BrowserToken(context), context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away while the attempt waited; it was taken back uncounted.
            return Results.Empty;
        }

        if (result.Outcome == SignInOutcome.SignedIn)
        {
            ControlLog.SignedIn(logger, result.User!.Name, source);
            SessionMiddleware.SetCookies(context, result.SessionToken!, result.BrowserToken!);
            return Results.Ok(SessionModel.SignedIn(result.User.Name));
        }

        if (previous is not null)
        {
            SessionMiddleware.DeleteSessionCookie(context);
        }

        if (result.Outcome == SignInOutcome.TooManyAttempts)
        {
            ControlLog.SignInTurnedAway(logger, source, result.RetryAfterSeconds);
            context.Response.Headers.RetryAfter = result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts to sign in", "Wait as long as Retry-After says and try again.");
        }

        // The typed name is not logged: people type passwords into that field.
        ControlLog.SignInRefused(logger, source);
        return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.SignInRefused, "The user name or password is wrong");
    }

    private static IResult SetupDone() =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.SetupDone, "The first account exists already", "Sign in with it.");
}
