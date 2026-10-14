using System.Diagnostics.Metrics;
using System.Net;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>How an attempt to sign in ended.</summary>
public enum SignInOutcome
{
    /// <summary>The name and password were right; a session is open.</summary>
    SignedIn,

    /// <summary>The name or the password is wrong. Which of the two is not said, and must not be.</summary>
    Refused,

    /// <summary>The source has failed too often and must wait; the password was not looked at.</summary>
    TooManyAttempts,
}

/// <summary>
/// What an attempt to sign in came to. Not a record, so that no <c>ToString</c> prints the token.
/// </summary>
public sealed class SignInResult
{
    private SignInResult(SignInOutcome outcome, UserRecord? user, string? sessionToken, int retryAfterSeconds)
    {
        Outcome = outcome;
        User = user;
        SessionToken = sessionToken;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public SignInOutcome Outcome { get; }

    /// <summary>The user, when signed in.</summary>
    public UserRecord? User { get; }

    /// <summary>The value of the session cookie, when signed in. It exists nowhere else: only its hash is stored.</summary>
    public string? SessionToken { get; }

    /// <summary>For <see cref="SignInOutcome.TooManyAttempts"/>: the value of <c>Retry-After</c>, whole seconds of at least 1. Otherwise 0.</summary>
    public int RetryAfterSeconds { get; }

    internal static SignInResult SignedIn(UserRecord user, string sessionToken) => new(SignInOutcome.SignedIn, user, sessionToken, 0);

    internal static SignInResult Refused() => new(SignInOutcome.Refused, null, null, 0);

    internal static SignInResult TooManyAttempts(int retryAfterSeconds) => new(SignInOutcome.TooManyAttempts, null, null, retryAfterSeconds);
}

/// <summary>
/// Signing in: the throttle first, then the password, then a session, in the one order that is
/// right. An attempt the throttle refuses never reaches the password hash, so a guesser cannot
/// spend the processor either.
/// <para>
/// Threads: any. Nothing here logs. Attempts are counted by outcome only; no measurement carries a
/// user name or an address.
/// </para>
/// </summary>
public sealed class SignInService
{
    private readonly AccountStore _accounts;
    private readonly SignInThrottle _throttle;
    private readonly Counter<long> _attempts;

    /// <param name="accounts">The users and sessions.</param>
    /// <param name="throttle">The process's one throttle.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host.</param>
    public SignInService(AccountStore accounts, SignInThrottle throttle, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(meter);
        _accounts = accounts;
        _throttle = throttle;
        _attempts = meter.CreateCounter<long>(
            "bullseye.control.sign_in.attempts",
            "{attempt}",
            "Attempts to sign in, by outcome: signed_in, refused (wrong name or password) or throttled (made to wait, password not checked).");
    }

    /// <param name="name">The user name as typed; null is no name.</param>
    /// <param name="password">The password as typed; null is none.</param>
    /// <param name="source">
    /// The client's address: the connection's remote address, or, only when proxy mode is on and the
    /// connection comes from a listed proxy, the address in the forwarded header. Null when unknown;
    /// all such attempts then share one count.
    /// </param>
    public SignInResult SignIn(string? name, string? password, IPAddress? source)
    {
        SignInAdmission admission = _throttle.Begin(source, name);
        if (!admission.Allowed)
        {
            Count("throttled");
            return SignInResult.TooManyAttempts(admission.RetryAfterSeconds);
        }

        if (_accounts.Verify(name ?? string.Empty, password ?? string.Empty) is not { } user)
        {
            Count("refused");
            return SignInResult.Refused();
        }

        _throttle.Succeeded(source, name);
        string token = _accounts.OpenSession(user.Id);
        Count("signed_in");
        return SignInResult.SignedIn(user, token);
    }

    private void Count(string outcome) => _attempts.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
