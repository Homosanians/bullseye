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
/// <summary>
/// What <see cref="SignInService.CheckPasswordAsync"/> found: <see cref="SignInOutcome.SignedIn"/> means the password is right
/// (no session was opened), <see cref="SignInOutcome.Refused"/> that it is wrong, <see cref="SignInOutcome.TooManyAttempts"/> that
/// the attempt was turned away unchecked.
/// </summary>
public readonly record struct PasswordCheck(SignInOutcome Outcome, int RetryAfterSeconds);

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
    /// <returns>What the attempt came to. Nothing typed makes this throw.</returns>
    /// <remarks>
    /// This waits for a free password check on the calling thread, up to <see cref="QueueWait"/>. It
    /// is for callers that have a thread to spend (the tests, a command line). A request handler
    /// calls <see cref="SignInAsync"/>.
    /// </remarks>
    public SignInResult SignIn(string? name, string? password, IPAddress? source, string? browserToken = null)
    {
        if (Enter(name, source, browserToken, out string? knownBrowser) is { } refused)
        {
            return refused;
        }

        if (knownBrowser is null && !_checks.Wait(_queueWait))
        {
            return Busy(name, source);
        }

        return Check(name, password, source, browserToken, knownBrowser);
    }

    /// <summary>
    /// The same as <see cref="SignIn"/>, for a request handler: an attempt that waits for a free
    /// password check holds no thread while it waits, so a flood of attempts cannot use up the
    /// thread pool that also carries the video relay.
    /// <para>
    /// The check itself (the hash, a fifth of a second of processor or more) then runs where the
    /// wait resumed, on a thread of the pool, and is not handed to another thread: a request is on
    /// a pool thread already, a hand-over would free none, and threads of its own would let the
    /// hashes take more processors from the recorder than the cap allows. How many pool threads
    /// hash at once is what <see cref="MaxConcurrentChecks"/> bounds (known browsers beside it,
    /// each bounded by its own lane of the throttle). When a check is free at once there is no
    /// wait, and the hash runs before this method first returns to its caller, as it would in the
    /// handler itself.
    /// </para>
    /// </summary>
    /// <param name="name">As for <see cref="SignIn"/>.</param>
    /// <param name="password">As for <see cref="SignIn"/>.</param>
    /// <param name="source">As for <see cref="SignIn"/>.</param>
    /// <param name="browserToken">As for <see cref="SignIn"/>.</param>
    /// <param name="cancellation">The request's. An attempt cancelled while it waits is taken back uncounted, and the cancellation is thrown on.</param>
    public async Task<SignInResult> SignInAsync(
        string? name,
        string? password,
        IPAddress? source,
        string? browserToken = null,
        CancellationToken cancellation = default)
    {
        if (Enter(name, source, browserToken, out string? knownBrowser) is { } refused)
        {
            return refused;
        }

        if (knownBrowser is null)
        {
            bool free;
            try
            {
                free = await _checks.WaitAsync(_queueWait, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The client went away while it waited: it was let in and never checked.
                _throttle.Withdraw(source, name, knownBrowser);
                throw;
            }

            if (!free)
            {
                return Busy(name, source);
            }
        }

        return Check(name, password, source, browserToken, knownBrowser);
    }

    public void Dispose() => _checks.Dispose();

    /// <summary>Takes one password check and keeps it, or says there is none free. For the tests, to make the checks busy.</summary>
    internal bool TryOccupyCheck() => _checks.Wait(TimeSpan.Zero);

    /// <summary>Gives back a check taken with <see cref="TryOccupyCheck"/>.</summary>
    internal void ReleaseCheck() => _checks.Release();

    /// <summary>The check of an attempt that holds a check already, with nothing before it. For the tests, to end a check on a disposed service.</summary>
    internal SignInResult FinishCheck(string? name, string? password, IPAddress? source) => Check(name, password, source, null, null);

    /// <summary>The throttle's word on the attempt: null when it is let in, otherwise the answer to give.</summary>
    private SignInResult? Enter(string? name, IPAddress? source, string? browserToken, out string? knownBrowser)
    {
        knownBrowser = _accounts.KnownBrowserKey(browserToken, name);
        SignInAdmission admission = _throttle.Begin(source, name, knownBrowser);
        if (admission.Allowed)
        {
            return null;
        }

        Count("throttled");
        return SignInResult.TooManyAttempts(admission.RetryAfterSeconds);
    }

    /// <summary>Every check was busy for the whole wait: the attempt is taken back uncounted and told to come again in a second.</summary>
    private SignInResult Busy(string? name, IPAddress? source)
    {
        _throttle.Withdraw(source, name);
        Count("busy");
        return SignInResult.TooManyAttempts(1);
    }

    /// <summary>The password check and what follows it. An attempt that is not from a known browser holds a check, which is given back here.</summary>
    private SignInResult Check(string? name, string? password, IPAddress? source, string? browserToken, string? knownBrowser)
    {
        // Read before the password is verified: a password changed after this point refuses the session below.
        long epoch = _accounts.PasswordEpoch;
        if (Confirm(name, password, source, knownBrowser) is not { } user)
        {
            Count("refused");
            return SignInResult.Refused();
        }

        SessionTokens? tokens = _accounts.TryOpenSessionFromBrowser(user.Id, browserToken, epoch);
        if (tokens is null)
        {
            // The password changed (or the user was disabled) between the check and the session: as good as a wrong password.
            Count("refused");
            return SignInResult.Refused();
        }

        Count("signed_in");
        return SignInResult.SignedIn(user, tokens);
    }

    /// <summary>
    /// Whether the current password of a signed-in user is right, through the same throttle as a sign-in
    /// (a wrong one counts against the user's name and the address or known browser) and without opening a
    /// session. For the password change, which must not be a way to guess passwords unthrottled.
    /// </summary>
    public async Task<PasswordCheck> CheckPasswordAsync(string userName, string? password, IPAddress? source, string? browserToken = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(userName);
        if (Enter(userName, source, browserToken, out string? knownBrowser) is { } refused)
        {
            return new PasswordCheck(refused.Outcome, refused.RetryAfterSeconds);
        }

        if (knownBrowser is null)
        {
            bool free;
            try
            {
                free = await _checks.WaitAsync(_queueWait, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _throttle.Withdraw(source, userName, knownBrowser);
                throw;
            }

            if (!free)
            {
                Busy(userName, source);
                return new PasswordCheck(SignInOutcome.TooManyAttempts, 1);
            }
        }

        bool right = Confirm(userName, password, source, knownBrowser) is not null;
        Count(right ? "password_confirmed" : "refused");
        return new PasswordCheck(right ? SignInOutcome.SignedIn : SignInOutcome.Refused, 0);
    }

    /// <summary>Verifies the password and gives back the check; a right password clears the throttle's count for it.</summary>
    private UserRecord? Confirm(string? name, string? password, IPAddress? source, string? knownBrowser)
    {
        UserRecord? user;
        try
        {
            user = _accounts.Verify(name ?? string.Empty, password ?? string.Empty);
        }
        finally
        {
            if (knownBrowser is null)
            {
                try
                {
                    _checks.Release();
                }
                catch (ObjectDisposedException)
                {
                    // The host is shutting down and has disposed this service under a request that outlived the drain.
                }
            }
        }

        if (user is not null)
        {
            _throttle.Succeeded(source, name, knownBrowser);
        }

        return user;
    }

    private void Count(string outcome) => _attempts.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
