using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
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

    /// <summary>The field of <c>POST setup</c> that holds the setup code, as a refusal names it.</summary>
    public const string SetupCodeField = "setupCode";

    /// <summary>The box's <c>playback.event_lead_in</c>, which every user's session carries.</summary>
    private static TimeSpan EventLeadIn(HttpContext context) =>
        context.RequestServices.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.EventLeadIn;

    /// <summary>The features users are given a level of (permissions layer 1): the core's and the modules'.</summary>
    private static IReadOnlyList<UserFeature> Features(HttpContext context) =>
        context.RequestServices.GetRequiredService<ModuleRegistry>().Features;

    /// <summary>The user's own theme (Preferences › Account), for the first paint after sign-in.</summary>
    private static string? Theme(HttpContext context, string userId) =>
        context.RequestServices.GetRequiredService<UserPreferencesStore>().Of(userId).Theme;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder session = api.MapGroup(string.Empty).WithTags("Session");

        session.MapGet("session", (HttpContext context, AccountStore accounts) =>
            context.SignedInUser() is { } user ? SessionModel.SignedIn(user, EventLeadIn(context), Features(context), Theme(context, user.Id))
            : accounts.AnyUser() ? SessionModel.SignedOut
            : SessionModel.Setup)
            .AllowWithoutSession()
            .WithName("GetSession");

        session.MapPost("setup", SetUpAsync)
            .AllowWithoutSession()
            .WithName("SetUp")
            .TakesJson<SetupModel>()
            .Produces<SessionModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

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

        // Any signed-in user may sign out and change their own password: UseApp is the action for "open the app at all".
        session.MapPut("session/password", ChangePasswordAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("ChangePassword")
            .TakesJson<ChangePasswordRequest>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        session.MapDelete("session", (HttpContext context, AccountStore accounts, Bullseye.Control.Host.Ptz.IPtzSessionEnds ptz, ILoggerFactory loggers) =>
        {
            accounts.CloseSession(SessionMiddleware.SessionToken(context));
            SessionMiddleware.DeleteSessionCookie(context);
            UserRecord user = context.SignedInUser()!;

            // A person who signs out must not leave a camera moving. The hook returns at once, and nothing it does can fail the sign-out.
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            try
            {
                ptz.SessionEnded(user.Id);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                string kind = error.GetType().Name;
                ControlLog.PtzStopFailed(logger, "-", kind);
            }

            ControlLog.SignedOut(logger, user.Name);
            context.Record(AuditActions.SignOut, $"{user.Name} signed out.");
            return Results.NoContent();
        })
        .RequireAccess(AccessAction.UseApp)
        .WithName("SignOut")
        .Produces(StatusCodes.Status204NoContent);
    }

    /// <summary>
    /// The name the sign-in throttle counts setup codes under: no account can have it (a name holds no control character), so a
    /// source's wrong codes and its wrong passwords are counted apart, with the same numbers and waits.
    /// </summary>
    internal const string SetupThrottleName = "\u0000setup-code";

    /// <remarks>
    /// A page whose name was rebound to this box must not claim it: that is the Host allow-list's
    /// work, which every request meets before any session or body work (<see cref="ListenSetup"/>).
    /// <para>
    /// The setup code (<see cref="SetupCode"/>) is checked before anything else of the body, through the sign-in throttle: a wrong
    /// one counts as a wrong password does, and a source that has guessed too often is turned away with 429 unchecked. The code is
    /// never repeated in the answer or the log.
    /// </para>
    /// </remarks>
    private static async Task<IResult> SetUpAsync(HttpContext context, AccountStore accounts, SetupCode code, SignInThrottle throttle, ILoggerFactory loggers)
    {
        JsonBody.Read<SetupModel> body = await JsonBody.ReadAsync<SetupModel>(context, MaxCredentialsBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (accounts.AnyUser())
        {
            return SetupDone();
        }

        SetupModel request = body.Value!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        IPAddress? source = ClientAddress.Of(context);
        SignInAdmission admission = throttle.Begin(source, SetupThrottleName);
        if (!admission.Allowed)
        {
            ControlLog.SetupTurnedAway(logger, source, admission.RetryAfterSeconds);
            context.Response.Headers.RetryAfter = admission.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts to set up", "Wait as long as Retry-After says and try again.");
        }

        if (!code.Matches(request.SetupCode))
        {
            if (accounts.AnyUser())
            {
                // Another browser made the account meanwhile, and the code went with it: that is the answer, not a wrong code.
                throttle.Withdraw(source, SetupThrottleName);
                return SetupDone();
            }

            ControlLog.SetupCodeRefused(logger, source);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.SetupCodeRefused,
                "The setup code is missing or wrong",
                "Bullseye prints its setup code to its log when it starts (docker logs <container>).",
                errors: [new FieldError(SetupCodeField, "This is not the setup code Bullseye printed to its log.")]);
        }

        throttle.Succeeded(source, SetupThrottleName);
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

        code.Retire();
        ControlLog.FirstAdmin(logger, user.Name, "on the first-run screen");
        context.Record(context.AuditAs(user, AuditActions.SignIn, $"{user.Name} signed in."));
        SessionTokens tokens = accounts.OpenSessionFromBrowser(user.Id, browserToken: null);
        SessionMiddleware.SetCookies(context, tokens.SessionToken, tokens.BrowserToken);
        return Results.Ok(SessionModel.SignedIn(user, EventLeadIn(context), Features(context), Theme(context, user.Id)));
    }

    private static async Task<IResult> ChangePasswordAsync(HttpContext context, AccountStore accounts, SignInService signIn, ILoggerFactory loggers)
    {
        JsonBody.Read<ChangePasswordRequest> body = await JsonBody.ReadAsync<ChangePasswordRequest>(context, MaxCredentialsBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        UserRecord user = context.SignedInUser()!;
        IPAddress? source = ClientAddress.Of(context);
        ChangePasswordRequest request = body.Value!;

        // The current password goes through the sign-in throttle, so this route is no way to guess passwords unthrottled.
        PasswordCheck check;
        try
        {
            check = await signIn.CheckPasswordAsync(user.Name, request.CurrentPassword, source, SessionMiddleware.BrowserToken(context), context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }

        if (check.Outcome == SignInOutcome.TooManyAttempts)
        {
            ControlLog.SignInTurnedAway(logger, source, check.RetryAfterSeconds);
            context.Response.Headers.RetryAfter = check.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyAttempts, "Too many attempts to sign in", "Wait as long as Retry-After says and try again.");
        }

        if (check.Outcome == SignInOutcome.Refused)
        {
            ControlLog.PasswordChangeRefused(logger, source);
            return Problems.Of(
                StatusCodes.Status422UnprocessableEntity,
                Problems.SignInRefused,
                "The current password is wrong",
                errors: [new FieldError("currentPassword", "This is not your current password.")]);
        }

        if (AccountRules.CheckPassword(request.NewPassword, user.Name) is { } problem)
        {
            return Problems.Invalid(new FieldError("newPassword", problem.Message));
        }

        try
        {
            // This session and this browser stay; every other session and known browser of the user ends.
            accounts.ChangePassword(user.Id, request.NewPassword!, SessionMiddleware.SessionToken(context), SessionMiddleware.BrowserToken(context));
        }
        catch (ArgumentException)
        {
            return Problems.Invalid(new FieldError("newPassword", "This password cannot be used."));
        }

        ControlLog.PasswordChanged(logger, user.Name, source);
        context.Record(AuditActions.PasswordChanged, $"{user.Name} changed their password.");
        return Results.NoContent();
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
            context.Record(context.AuditAs(result.User, AuditActions.SignIn, $"{result.User.Name} signed in."));
            SessionMiddleware.SetCookies(context, result.SessionToken!, result.BrowserToken!);
            return Results.Ok(SessionModel.SignedIn(result.User, EventLeadIn(context), Features(context), Theme(context, result.User.Id)));
        }

        if (previous is not null)
        {
            SessionMiddleware.DeleteSessionCookie(context);
        }

        // Refusals of one address within a minute are one row with a count, so a guessing run does not fill the log. The typed name is never
        // recorded: people type passwords into that field.
        if (context.RequestServices.GetService<RefusedSignInFold>() is { } refusals)
        {
            context.Record(refusals.Entry(source?.ToString(), context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()));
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
