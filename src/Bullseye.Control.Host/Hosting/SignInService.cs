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

    /// <summary>
    /// The password was not looked at: the source (or the browser) has failed too often and must
    /// wait, or every password check was busy. Either way <see cref="SignInResult.RetryAfterSeconds"/> says how long.
    /// </summary>
    TooManyAttempts,
}

/// <summary>
/// What an attempt to sign in came to. Not a record, so that no <c>ToString</c> prints a token.
/// </summary>
public sealed class SignInResult
{
    private SignInResult(SignInOutcome outcome, UserRecord? user, SessionTokens? tokens, int retryAfterSeconds)
    {
        Outcome = outcome;
        User = user;
        SessionToken = tokens?.SessionToken;
        BrowserToken = tokens?.BrowserToken;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public SignInOutcome Outcome { get; }

    /// <summary>The user, when signed in.</summary>
    public UserRecord? User { get; }

    /// <summary>The value of the session cookie, when signed in. It exists nowhere else: only its hash is stored.</summary>
    public string? SessionToken { get; }

    /// <summary>
    /// The value of the known-browser cookie, when signed in: the token that was presented when it
    /// was good, otherwise a new one. Set it every time (it renews the cookie's life) and keep it
    /// when the user signs out. Only its hash is stored.
    /// </summary>
    public string? BrowserToken { get; }

    /// <summary>For <see cref="SignInOutcome.TooManyAttempts"/>: the value of <c>Retry-After</c>, whole seconds of at least 1. Otherwise 0.</summary>
    public int RetryAfterSeconds { get; }

    internal static SignInResult SignedIn(UserRecord user, SessionTokens tokens) => new(SignInOutcome.SignedIn, user, tokens, 0);

    internal static SignInResult Refused() => new(SignInOutcome.Refused, null, null, 0);

    internal static SignInResult TooManyAttempts(int retryAfterSeconds) => new(SignInOutcome.TooManyAttempts, null, null, retryAfterSeconds);
}

/// <summary>
/// Signing in: the throttle first, then the password, then a session, in the one order that is
/// right. An attempt the throttle refuses never reaches the password hash, so a guesser cannot
/// spend the processor either.
/// <para>
/// Password checks are the expensive part, and the recorder shares the machine. At most
/// <see cref="MaxConcurrentChecks"/> run at once for attempts that come by their source. One that
/// finds them all busy waits up to <see cref="QueueWait"/> and is then turned away with
/// <see cref="SignInOutcome.TooManyAttempts"/> and a wait of one second, uncounted and unchecked.
/// An attempt from a known browser does not queue: a flood from many sources cannot crowd out
/// someone who has signed in from that browser before.
/// </para>
/// <para>
/// For the task that adds a password-change route: it needs a check of the current password that
/// goes through the throttle and opens no session, a method here beside <see cref="SignIn"/>; and
/// it must close the gap described on <c>AccountStore.ChangePassword</c> (a sign-in that verified
/// the old password opening its session after the change).
/// </para>
/// <para>
/// Threads: any. Nothing here logs. Attempts are counted by outcome only; no measurement carries a
/// user name or an address.
/// </para>
/// </summary>
public sealed class SignInService : IDisposable
{
    /// <summary>How long an attempt waits for a free password check before it is turned away.</summary>
    public static readonly TimeSpan QueueWait = TimeSpan.FromMilliseconds(500);

    private readonly AccountStore _accounts;
    private readonly SignInThrottle _throttle;
    private readonly SemaphoreSlim _checks;
    private readonly TimeSpan _queueWait;
    private readonly Counter<long> _attempts;

    /// <param name="accounts">The users and sessions.</param>
    /// <param name="throttle">The process's one throttle.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host.</param>
    public SignInService(AccountStore accounts, SignInThrottle throttle, Meter meter)
        : this(accounts, throttle, meter, MaxConcurrentChecks, QueueWait)
    {
    }

    /// <summary>A service with another number of checks at once and another wait: for the tests.</summary>
    internal SignInService(AccountStore accounts, SignInThrottle throttle, Meter meter, int concurrentChecks, TimeSpan queueWait)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(meter);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrentChecks, 1);
        _accounts = accounts;
        _throttle = throttle;
        _checks = new SemaphoreSlim(concurrentChecks, concurrentChecks);
        _queueWait = queueWait;
        _attempts = meter.CreateCounter<long>(
            "bullseye.control.sign_in.attempts",
            "{attempt}",
            "Attempts to sign in, by outcome: signed_in, refused (wrong name or password), throttled (made to wait, password not checked) or busy (every password check was taken, password not checked).");
    }

    /// <summary>The password checks that run at once for attempts that are not from a known browser: half the processors, at least one.</summary>
    public static int MaxConcurrentChecks => Math.Max(1, Environment.ProcessorCount / 2);

    /// <param name="name">The user name as typed; null is no name.</param>
    /// <param name="password">The password as typed; null is none.</param>
    /// <param name="source">
    /// The client's address: the connection's remote address, or, only when proxy mode is on and the
    /// connection comes from a listed proxy, the address in the forwarded header. Null when unknown;
    /// all such attempts then share one count.
    /// </param>
    /// <param name="browserToken">
    /// The value of the known-browser cookie the request carried, or null. Pass it as it came: one
    /// that is invented, lapsed or another user's counts as none.
    /// </param>
    public SignInResult SignIn(string? name, string? password, IPAddress? source, string? browserToken = null)
    {
        string? knownBrowser = _accounts.KnownBrowserKey(browserToken, name);
        SignInAdmission admission = _throttle.Begin(source, name, knownBrowser);
        if (!admission.Allowed)
        {
            Count("throttled");
            return SignInResult.TooManyAttempts(admission.RetryAfterSeconds);
        }

        bool queued = knownBrowser is null;
        if (queued && !_checks.Wait(_queueWait))
        {
            _throttle.Withdraw(source, name, knownBrowser);
            Count("busy");
            return SignInResult.TooManyAttempts(1);
        }

        UserRecord? user;
        try
        {
            user = _accounts.Verify(name ?? string.Empty, password ?? string.Empty);
        }
        finally
        {
            if (queued)
            {
                _checks.Release();
            }
        }

        if (user is null)
        {
            Count("refused");
            return SignInResult.Refused();
        }

        _throttle.Succeeded(source, name, knownBrowser);
        SessionTokens tokens = _accounts.OpenSessionFromBrowser(user.Id, browserToken);
        Count("signed_in");
        return SignInResult.SignedIn(user, tokens);
    }

    public void Dispose() => _checks.Dispose();

    /// <summary>Takes one password check and keeps it, or says there is none free. For the tests, to make the checks busy.</summary>
    internal bool TryOccupyCheck() => _checks.Wait(TimeSpan.Zero);

    private void Count(string outcome) => _attempts.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
