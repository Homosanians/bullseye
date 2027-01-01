using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules.Added;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A user as the control plane keeps it: who, what they may do and on which cameras. It holds neither
/// the password nor its hash. <see cref="Permissions"/> is what the user holds now: a stored empty set
/// (every row from before permissions existed) reads as what their role held then (<see cref="PermissionRules.DefaultFor"/>).
/// </summary>
public sealed record UserRecord(string Id, string Name, Role Role)
{
    public Permissions Permissions { get; init; }

    public CameraScope ViewScope { get; init; } = CameraScope.All;

    public CameraScope EditScope { get; init; } = CameraScope.None;

    public string? Email { get; init; }

    public UserStatus Status { get; init; } = UserStatus.Active;

    public bool MustChangePassword { get; init; }

    public DateTimeOffset? LastActiveUtc { get; init; }

    /// <summary>
    /// The feature levels chosen for the user (permissions layer 1), by feature id; a feature not in it follows the preset
    /// (<see cref="FeatureRules.DefaultFor"/>). Kept for an admin too, though an admin manages every feature.
    /// </summary>
    public FeatureLevelDictionary Features { get; init; } = FeatureLevelDictionary.None;

    public AccessLevel Level => PermissionRules.LevelOf(Role, Permissions);

    /// <summary>The user as access control decides on them. An admin holds every permission whatever is stored.</summary>
    public User ToAccessUser() => new(Id, Role, ViewScope, EditScope) { Permissions = Role == Role.Admin ? Permissions.All : Permissions, Features = Features };

    /// <summary>The user's level of each feature: the one chosen, else the preset's default; manage for an admin.</summary>
    public FeatureLevel LevelOf(UserFeature feature) => FeatureRules.LevelOf(ToAccessUser(), feature);
}

/// <summary>Whether a user can sign in: <c>Active</c>; <c>Invited</c> (no password yet); or <c>Disabled</c> by an admin.</summary>
public enum UserStatus
{
    Active,
    Invited,
    Disabled,
}

/// <summary>A user to make. A null <paramref name="Password"/> makes an invited user, who chooses it from an invite.</summary>
public sealed record NewUser(string Name, string? Email, Role Role, Permissions Permissions, CameraScope ViewScope, CameraScope EditScope, string? Password)
{
    /// <summary>The feature levels chosen (permissions layer 1); a feature left out follows the preset.</summary>
    public IReadOnlyDictionary<string, FeatureLevel>? Features { get; init; }

    /// <summary>Without the password: a record prints every member.</summary>
    public override string ToString() => nameof(NewUser);
}

/// <summary>What to change about a user; a null member is left as it is.</summary>
public sealed record UserChange(
    string? Name = null,
    string? Email = null,
    bool ClearEmail = false,
    Role? Role = null,
    Permissions? Permissions = null,
    CameraScope? ViewScope = null,
    CameraScope? EditScope = null,
    bool? Disabled = null,
    IReadOnlyDictionary<string, FeatureLevel?>? Features = null);

/// <summary>An invite that can still be used: whose it is and until when.</summary>
public sealed record InviteRecord(string UserId, string UserName, DateTimeOffset ExpiresUtc);

/// <summary>A user's name or e-mail address is another user's. <see cref="Field"/> is <c>name</c> or <c>email</c>; the message repeats nothing.</summary>
public sealed class AccountConflictException(string field) : Exception($"This {field} is used by another user.")
{
    public string Field { get; } = field;
}

/// <summary>The change would leave the box without an active admin.</summary>
public sealed class LastAdminException() : Exception("The last active admin cannot be demoted, disabled or deleted.");

/// <summary>
/// The two tokens a sign-in gives the browser. Not a record, so that no <c>ToString</c> prints them.
/// </summary>
public sealed class SessionTokens
{
    internal SessionTokens(string sessionToken, string browserToken)
    {
        SessionToken = sessionToken;
        BrowserToken = browserToken;
    }

    /// <summary>The value of the session cookie.</summary>
    public string SessionToken { get; }

    /// <summary>
    /// The value of the known-browser cookie: the one that was presented when it was this user's
    /// and still good, otherwise a new one. It signs nobody in; see <see cref="AccountStore"/>.
    /// </summary>
    public string BrowserToken { get; }
}

/// <summary>
/// Users, their sessions and the browsers they have signed in from.
/// <para>
/// Names. A user has the name as it was typed (shown) and its comparison form
/// (<see cref="AccountRules.NameKey"/>), which is unique and is what a sign-in is looked up by.
/// </para>
/// <para>
/// Passwords are stored as <see cref="PasswordHasher"/> writes them. A sign-in with the right
/// password whose stored hash is below this release's cost stores a new hash at that cost
/// (<see cref="Verify"/>). A name that does not exist, and a user whose stored hash cannot be
/// read, is verified against a hash nobody's password matches, made at the same cost, so that the
/// time an answer takes does not say which names exist. Every verification adds the iterations it
/// ran to a counter, which is how the tests hold that to be so.
/// </para>
/// <para>
/// A session is a random 256-bit token, given to the browser once and stored here only as its
/// SHA-256, so a copy of the database signs nobody in. It ends when it is closed, when it was not
/// used for the idle limit, the longest session's time after it was opened (<see cref="Limits"/>, the settings)
/// however much it is used, when its user's password changes (every session but the one that
/// changed it), or when its user opens more than <see cref="MaxSessionsPerUser"/> (the one used
/// longest ago ends first). A session dated more than a day ahead of the clock is refused: it was
/// opened while the clock was wrong and would otherwise outlive its lifetime.
/// </para>
/// <para>
/// A known browser is a second random 256-bit token, given at a sign-in that succeeded
/// (<see cref="OpenSessionFromBrowser"/>) and stored the same way. It gives no access to anything.
/// It only says "the right password for this user was once typed in this browser", which lets the
/// sign-in throttle count that browser's attempts apart from the address it shares with others
/// (<see cref="KnownBrowserKey"/>). It is kept across sign-out, lasts
/// <see cref="KnownBrowserLifetime"/> from the last sign-in with it, and a user has at most
/// <see cref="MaxKnownBrowsersPerUser"/> (the one used longest ago goes first). A password change
/// forgets every one but that of the browser that made the change: the change is what a user does
/// when someone else may know the password, and whoever that is has a known browser too.
/// </para>
/// <para>
/// Writes. Every commit of the control database waits for the disk, so the time of last use is
/// written at most once per <see cref="TouchInterval"/> and session, never per request, and a read
/// writes nothing else: a session that has ended by time is refused by the read and its row is
/// removed by the next write that happens anyway (a session opened, used, or closed, a password
/// changed). Every write is one transaction under the database's writer lock; a password is
/// hashed before that lock is taken, never under it.
/// </para>
/// <para>
/// Threads: any. Nothing here logs, and no exception message holds a password, a hash or a token.
/// </para>
/// </summary>
public sealed class AccountStore
{
    /// <summary>
    /// The built-in "sign out after inactivity": a session that was not used for this long has ended. The box's own value is
    /// the setting <c>sessions.idle_limit</c> (<see cref="Limits"/>).
    /// </summary>
    public static readonly TimeSpan SessionIdleLimit = TimeSpan.FromDays(30);

    /// <summary>
    /// The built-in "longest session": a session ends this long after it was opened, used or not. The box's own value is the
    /// setting <c>sessions.longest</c> (<see cref="Limits"/>).
    /// </summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(90);

    /// <summary>The time of last use is written at most this often, so a busy session is not a write per request.</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    /// <summary>A session dated further ahead of the clock than this is refused.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromDays(1);

    /// <summary>A known browser is forgotten this long after the last sign-in from it.</summary>
    public static readonly TimeSpan KnownBrowserLifetime = TimeSpan.FromDays(365);

    /// <summary>The live sessions one user can have. Opening one more ends the one used longest ago.</summary>
    public const int MaxSessionsPerUser = 16;

    /// <summary>The known browsers one user can have. One more forgets the one used longest ago.</summary>
    public const int MaxKnownBrowsersPerUser = 32;

    // A token of ours is 43 characters; anything much longer is not worth hashing.
    private const int MaxTokenLength = 128;

    private const string EndedBySignOut = "signed_out";
    private const string EndedByTime = "expired";
    private const string EndedByLimit = "limit";
    private const string EndedByPasswordChange = "password_changed";
    private const string EndedByUserChange = "user_changed";
    private const string EndedByDeletion = "user_deleted";

    /// <summary>How long an invite can be used.</summary>
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromHours(72);

    // The stored "hash" of a user who has no password yet. It is no hash of ours, so no password matches it.
    private const string NoPassword = "!";

    // The meta key that says the one-time grant of Talk has run (GrantTalkOnce).
    private const string TalkGrantedKey = "talk_granted";

    // The meta key that says the one-time grant of Ptz has run (GrantPtzOnce).
    private const string PtzGrantedKey = "ptz_granted";

    private const string UserColumns =
        "users.id, users.name, users.role, users.permissions, users.view_scope, users.edit_scope, users.email, users.status, users.must_change_password, users.last_active_ms, users.features";

    private readonly ControlDatabase _database;
    private readonly ILogger? _logger;
    private long _passwordEpoch;
    private readonly TimeProvider _time;
    private readonly int _iterations;
    private readonly string _noSuchUser;
    private readonly Counter<long> _passwordChecks;
    private readonly Counter<long> _hashIterations;
    private readonly Histogram<double> _checkDuration;
    private readonly Counter<long> _rehashes;
    private readonly Counter<long> _opened;
    private readonly Counter<long> _ended;
    private readonly Counter<long> _touchFailures;
    private readonly Counter<long> _refused;
    private readonly Func<SessionLimits> _limits;
    private readonly Lock _limitsGate = new();
    private SessionLimits _applied;

    /// <param name="database">The control database.</param>
    /// <param name="time">The clock sessions are timed by.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host; the store adds its instruments to it.</param>
    /// <param name="logger">Where a stored value that cannot be read is said (a damaged camera scope); none is fine.</param>
    /// <param name="limits">
    /// How long sessions last, asked at every look-up and sweep, so a change applies to open sessions at their next request.
    /// Cheap: the host hands a value it keeps and renews when the settings change. None is the built-in limits.
    /// </param>
    public AccountStore(ControlDatabase database, TimeProvider time, Meter meter, ILogger? logger = null, Func<SessionLimits>? limits = null)
        : this(database, time, meter, PasswordHasher.Iterations, logger, limits)
    {
    }

    /// <summary>A store that hashes at another cost: for the tests, which cannot afford the real one hundreds of times.</summary>
    internal AccountStore(ControlDatabase database, TimeProvider time, Meter meter, int iterations, ILogger? logger = null, Func<SessionLimits>? limits = null)
    {
        _logger = logger;
        _limits = limits ?? (() => SessionLimits.Default);
        _applied = _limits();
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(meter);

        // Before anything is stored or compared: without normalisation the stored forms would be other ones.
        AccountRules.RequireNormalisation();
        _database = database;
        _time = time;
        _iterations = iterations;

        // Made once, here, so that the first sign-in with an unknown name costs what every other does.
        _noSuchUser = PasswordHasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)), iterations);
        _passwordChecks = meter.CreateCounter<long>(
            "bullseye.control.accounts.password_checks",
            "{check}",
            "Passwords put through the hash to verify them, whatever came of it.");
        _hashIterations = meter.CreateCounter<long>(
            "bullseye.control.accounts.password_hash_iterations",
            "{iteration}",
            "PBKDF2 iterations run to verify passwords. Every check runs the cost of a stored hash, also for a name that does not exist.");
        _checkDuration = meter.CreateHistogram<double>(
            "bullseye.control.accounts.password_check.duration",
            "s",
            "How long one password check took, hash included. It says what a sign-in costs on this machine.");
        _rehashes = meter.CreateCounter<long>(
            "bullseye.control.accounts.password_rehashes",
            "{hash}",
            "Stored password hashes replaced at a sign-in because they were below this release's cost.");
        _opened = meter.CreateCounter<long>("bullseye.control.sessions.opened", "{session}", "Sessions opened.");
        _ended = meter.CreateCounter<long>(
            "bullseye.control.sessions.ended",
            "{session}",
            "Sessions ended, by reason: signed_out, expired (idle or past its lifetime), limit (its user opened too many), password_changed, user_changed (level, permissions, scopes or status changed) or user_deleted.");
        _touchFailures = meter.CreateCounter<long>(
            "bullseye.control.sessions.touch_failures",
            "{failure}",
            "Times the last use of a session could not be written. The request went on; a session that is never written ends as idle.");
        _refused = meter.CreateCounter<long>(
            "bullseye.control.sessions.refused",
            "{request}",
            "Requests that came with no live session, by reason: no_cookie (a request answered 401 that carried no session cookie), unknown_token (no such session: never one, or ended and removed), idle, lifetime (past the longest session), user_not_active (disabled or not yet active) or clock_ahead (dated ahead of the clock).");
    }

    /// <summary>How long sessions last now: the settings' values, or the built-in ones.</summary>
    public SessionLimits Limits => _limits();

    /// <summary>
    /// The settings' limits, once every session that had ended by the limits it was judged by before is removed: a limit raised
    /// later never brings back a session that was already past it (it may not have been swept yet, as reads write nothing).
    /// </summary>
    private SessionLimits CurrentLimits()
    {
        SessionLimits now = _limits();
        if (now == Volatile.Read(ref _applied))
        {
            return now;
        }

        lock (_limitsGate)
        {
            SessionLimits before = _applied;
            if (now != before)
            {
                long at = Now();
                int swept = _database.Write((connection, transaction) => Execute(
                    connection,
                    transaction,
                    "DELETE FROM sessions WHERE last_seen_ms <= $idle OR created_ms <= $oldest;",
                    ("$idle", at - Milliseconds(before.Idle)),
                    ("$oldest", at - Milliseconds(before.Lifetime))));
                Count(swept, EndedByTime);
                Volatile.Write(ref _applied, now);
            }
        }

        return now;
    }

    private static TimeSpan Min(TimeSpan one, TimeSpan other) => one < other ? one : other;
    /// <summary>Counts one request that had no live session, by its reason. <see cref="SessionRefusal.None"/> counts nothing.</summary>
    public void CountRefusal(SessionRefusal reason)
    {
        if (reason != SessionRefusal.None)
        {
            _refused.Add(1, new KeyValuePair<string, object?>("reason", SessionRefusals.Name(reason)));
        }
    }

    public bool AnyUser()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM users LIMIT 1;";
        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Raised after sessions were ended on purpose: a sign-out, or a password change that ended the user's other
    /// sessions. Whoever holds something open for a session (a live socket) asks <see cref="FindSession"/> again.
    /// Sessions that lapse by time raise nothing; holders look again from time to time. Raised outside any lock or
    /// transaction; a handler must not throw and should not block.
    /// </summary>
    public event Action? SessionsEnded;

    /// <summary>
    /// Makes the first account, an admin, when there is none. Null when an account exists: the
    /// check and the insert are one transaction under the writer lock, so of any number of callers
    /// at once exactly one wins.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The name or the password is outside <see cref="AccountRules"/>. Check first with
    /// <see cref="AccountRules.Check"/> to tell the user what is wrong; this is the last line.
    /// </exception>
    public UserRecord? CreateFirstAdmin(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        if (AccountRules.Check(name, password) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(' ', problems.Select(problem => problem.Message)));
        }

        var user = new UserRecord(Guid.NewGuid().ToString("N"), name.Trim(), Role.Admin)
        {
            Permissions = Permissions.All,
            ViewScope = CameraScope.All,
            EditScope = CameraScope.None,
        };
        string nameKey = AccountRules.NameKey(name)!;
        string hash = PasswordHasher.Hash(password, _iterations);
        long now = Now();
        return _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms, permissions)
                SELECT $id, $name, $key, $hash, $role, $now, $permissions WHERE NOT EXISTS (SELECT 1 FROM users);
                """;
            command.Parameters.AddWithValue("$permissions", WriteNames(Permissions.All));
            command.Parameters.AddWithValue("$id", user.Id);
            command.Parameters.AddWithValue("$name", user.Name);
            command.Parameters.AddWithValue("$key", nameKey);
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$role", user.Role.ToString());
            command.Parameters.AddWithValue("$now", now);
            if (command.ExecuteNonQuery() != 1)
            {
                return null;
            }

            Subscribe(connection, transaction, user.Id);
            return user;
        });
    }

    /// <summary>
    /// The user of this name when the password is theirs. Every other case takes as long to refuse
    /// as a wrong password: a name that does not exist, a name or a password that cannot be
    /// anyone's (too long, not well-formed text), a user whose stored hash or role cannot be read.
    /// Never throws for what was typed. Every call runs the hash once: the caller keeps guesses
    /// away from it (the sign-in throttle).
    /// </summary>
    public UserRecord? Verify(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        long started = _time.GetTimestamp();
        UserRecord? user = null;
        string hash = _noSuchUser;
        if (AccountRules.NameKey(name) is { } nameKey)
        {
            using SqliteConnection connection = _database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT {UserColumns}, users.password_hash FROM users WHERE users.name_key = $key;";
            command.Parameters.AddWithValue("$key", nameKey);
            using SqliteDataReader reader = command.ExecuteReader();

            // A user who is not active (invited, disabled) is checked against the hash nobody's password matches, like a name that does not exist.
            if (reader.Read() && ReadUser(reader) is { Status: UserStatus.Active } found && PasswordHasher.IsReadable(reader.GetString(11)))
            {
                user = found;
                hash = reader.GetString(11);
            }
        }

        bool right = PasswordHasher.Verify(password, hash, out int iterationsRun);
        _passwordChecks.Add(1);
        _hashIterations.Add(iterationsRun);
        _checkDuration.Record(_time.GetElapsedTime(started).TotalSeconds);
        if (!right || user is null)
        {
            return null;
        }

        if (PasswordHasher.NeedsRehash(hash, _iterations))
        {
            Rehash(user.Id, password, hash);
        }

        return user;
    }

    /// <summary>
    /// Gives a user a new password, ends every session of theirs but the one named, and forgets
    /// every known browser of theirs but the one named, so that whoever else was signed in with the
    /// old password is out.
    /// <para>
    /// This does not ask for the old password: the route verifies it through the sign-in throttle without
    /// opening a session (<c>SignInService.CheckPasswordAsync</c>). A sign-in that verified the OLD password
    /// just before this change cannot open its session just after it: every change of a password counts up
    /// <see cref="PasswordEpoch"/> inside the write, and a session is opened only while the count is the one
    /// the sign-in read before it verified (<see cref="TryOpenSessionFromBrowser"/>). The change also clears
    /// the user's "must change the password" mark.
    /// </para>
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="newPassword">The new password.</param>
    /// <param name="keepSessionToken">The token of the session that makes the change, which stays; null to end them all.</param>
    /// <param name="keepBrowserToken">The known-browser token of the browser that makes the change, which stays; null to forget them all.</param>
    /// <returns>False when there is no such user; nothing was changed.</returns>
    /// <exception cref="ArgumentException">The password is outside <see cref="AccountRules"/>.</exception>
    public bool ChangePassword(string userId, string newPassword, string? keepSessionToken, string? keepBrowserToken = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(newPassword);
        string? name = NameOf(userId);
        if (AccountRules.CheckPassword(newPassword, name) is { } problem)
        {
            throw new ArgumentException(problem.Message);
        }

        string hash = PasswordHasher.Hash(newPassword, _iterations);
        byte[] keepSession = IsToken(keepSessionToken) ? HashOf(keepSessionToken!) : [];
        byte[] keepBrowser = IsToken(keepBrowserToken) ? HashOf(keepBrowserToken!) : [];
        long now = Now();
        (bool changed, int expired, int ended) = _database.Write((connection, transaction) =>
        {
            int swept = Sweep(connection, transaction, now);
            if (Execute(connection, transaction, "UPDATE users SET password_hash = $hash, must_change_password = 0 WHERE id = $user;", ("$hash", hash), ("$user", userId)) == 0)
            {
                return (false, swept, 0);
            }

            Interlocked.Increment(ref _passwordEpoch);
            int others = Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user AND token_hash <> $keep;", ("$user", userId), ("$keep", keepSession));
            Execute(connection, transaction, "DELETE FROM known_browsers WHERE user_id = $user AND token_hash <> $keep;", ("$user", userId), ("$keep", keepBrowser));
            return (true, swept, others);
        });
        Count(expired, EndedByTime);
        Count(ended, EndedByPasswordChange);
        if (ended > 0)
        {
            SessionsEnded?.Invoke();
        }

        return changed;
    }

    /// <summary>Opens a session for a user that exists, without a known-browser token.</summary>
    /// <returns>The token to give the browser. It is not stored and cannot be read back.</returns>
    public string OpenSession(string userId) => Open(userId, browserToken: null, remember: false, verifiedEpoch: null)!.SessionToken;

    /// <summary>
    /// The number of password changes this store has made (and invites accepted, and passwords set by an admin).
    /// A sign-in reads it before it verifies a password and opens its session only if it is still the same
    /// (<see cref="TryOpenSessionFromBrowser"/>).
    /// </summary>
    public long PasswordEpoch => Interlocked.Read(ref _passwordEpoch);

    /// <summary>
    /// <see cref="OpenSessionFromBrowser"/> for a sign-in, in the same write checking that no password changed
    /// since <paramref name="verifiedEpoch"/> was read and that the user is still active.
    /// </summary>
    /// <returns>The tokens, or null when a password changed meanwhile or the user was disabled: the sign-in is refused.</returns>
    public SessionTokens? TryOpenSessionFromBrowser(string userId, string? browserToken, long verifiedEpoch) =>
        Open(userId, browserToken, remember: true, verifiedEpoch);

    /// <summary>
    /// Opens a session after the right password was typed, and makes the browser a known one, in one
    /// write. For a sign-in and for the first-run setup.
    /// </summary>
    /// <param name="userId">A user that exists.</param>
    /// <param name="browserToken">The known-browser token the browser presented, or null. When it is this user's and still good it is kept (and its time renewed); otherwise a new one is made.</param>
    /// <returns>Both tokens to give the browser. Neither is stored and neither can be read back.</returns>
    public SessionTokens OpenSessionFromBrowser(string userId, string? browserToken) => Open(userId, browserToken, remember: true, verifiedEpoch: null)!;

    /// <summary>
    /// What the sign-in throttle counts a browser's attempts under, when the token is a known
    /// browser of the user of this name; null when it is not (no token, an invented one, one that
    /// has lapsed, one of another user). One read, no hash of a password and no write.
    /// </summary>
    public string? KnownBrowserKey(string? browserToken, string? name)
    {
        if (!IsToken(browserToken) || AccountRules.NameKey(name) is not { } nameKey)
        {
            return null;
        }

        byte[] hash = HashOf(browserToken!);
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM known_browsers JOIN users ON users.id = known_browsers.user_id
            WHERE known_browsers.token_hash = $hash AND users.name_key = $key AND known_browsers.last_seen_ms > $oldest;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$key", nameKey);
        command.Parameters.AddWithValue("$oldest", Now() - Milliseconds(KnownBrowserLifetime));
        return command.ExecuteScalar() is null ? null : Convert.ToHexString(hash);
    }

    /// <summary>
    /// The user a session token belongs to, or null when there is no such session or it has ended.
    /// Reads only, but for the time of last use once per <see cref="TouchInterval"/>.
    /// </summary>
    public UserRecord? FindSession(string? token) => FindSession(token, touch: true);

    /// <summary>
    /// <see cref="FindSession(string?)"/> without counting as a use when <paramref name="touch"/> is false: for
    /// whoever only checks that a session still opens (a live socket's watch), so that holding a socket open
    /// does not keep a session from lapsing.
    /// </summary>
    public UserRecord? FindSession(string? token, bool touch) => LookUp(token, touch).User;

    /// <summary>
    /// <see cref="FindSession(string?)"/> for a request: the user, or why there is none, so the request can be logged and counted
    /// (<see cref="CountRefusal"/>). Counts nothing itself: a socket's watch looks sessions up too, and is no request.
    /// </summary>
    public SessionLookup LookUpSession(string? token) => LookUp(token, touch: true);

    private SessionLookup LookUp(string? token, bool touch)
    {
        if (!IsToken(token))
        {
            return SessionLookup.Refused(SessionRefusal.UnknownToken);
        }

        // First, so a session that ended by the limits before a raise is gone before it is read.
        SessionLimits limits = CurrentLimits();
        byte[] hash = HashOf(token!);
        long now = Now();
        UserRecord user;
        long created;
        long lastSeen;
        using (SqliteConnection connection = _database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT {UserColumns}, sessions.created_ms, sessions.last_seen_ms, sessions.user_id
                FROM sessions JOIN users ON users.id = sessions.user_id WHERE sessions.token_hash = $hash;
                """;
            command.Parameters.AddWithValue("$hash", hash);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return SessionLookup.Refused(SessionRefusal.UnknownToken);
            }

            created = reader.GetInt64(11);
            lastSeen = reader.GetInt64(12);
            if (ReadUser(reader) is not { Status: UserStatus.Active } found)
            {
                return SessionLookup.Refused(SessionRefusal.UserNotActive, reader.GetString(13), now - lastSeen, now - created, created);
            }

            user = found;
        }

        SessionRefusal refusal = created - now > Milliseconds(ClockTolerance) ? SessionRefusal.ClockAhead
            : now - created >= Milliseconds(limits.Lifetime) ? SessionRefusal.Lifetime
            : now - lastSeen >= Milliseconds(limits.Idle) ? SessionRefusal.Idle
            : SessionRefusal.None;
        if (refusal != SessionRefusal.None)
        {
            return SessionLookup.Refused(refusal, user.Id, now - lastSeen, now - created, created);
        }

        if (touch && now - lastSeen >= Milliseconds(TouchInterval))
        {
            Touch(hash, now);
        }

        return new SessionLookup(user, SessionRefusal.None, user.Id, null, null);
    }

    /// <summary>Ends a session: its row is deleted. A token that names no session is ignored. The known browser stays.</summary>
    public void CloseSession(string? token)
    {
        if (!IsToken(token))
        {
            return;
        }

        byte[] hash = HashOf(token!);
        long now = Now();
        (int expired, int closed) = _database.Write((connection, transaction) =>
        {
            int swept = Sweep(connection, transaction, now);
            return (swept, Execute(connection, transaction, "DELETE FROM sessions WHERE token_hash = $hash;", ("$hash", hash)));
        });
        Count(expired, EndedByTime);
        Count(closed, EndedBySignOut);
        if (closed > 0)
        {
            SessionsEnded?.Invoke();
        }
    }

    /// <summary>Every user, by name.</summary>
    public IReadOnlyList<UserRecord> ListUsers()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {UserColumns} FROM users ORDER BY users.name_key;";
        using SqliteDataReader reader = command.ExecuteReader();
        var users = new List<UserRecord>();
        while (reader.Read())
        {
            if (ReadUser(reader) is { } user)
            {
                users.Add(user);
            }
        }

        return users;
    }

    /// <summary>
    /// The one-time grant of <see cref="Permissions.Talk"/>. A stored set equal to every permission there was
    /// before Talk (<see cref="PermissionRules.AllBeforeTalk"/>), or to the editor's default then
    /// (<see cref="PermissionRules.EditorBeforeTalk"/>), gains Talk; an empty stored set (a row from before permissions existed) counts as its
    /// role's default then. Every other set is left alone. It runs once per database: a <c>meta</c> key, written in the same
    /// transaction, says it has, so a set an admin later makes equal to an old one on purpose keeps what the admin chose.
    /// </summary>
    /// <returns>The users who gained Talk, as they are now; empty when the grant had already run.</returns>
    public IReadOnlyList<UserRecord> GrantTalkOnce()
    {
        IReadOnlyList<string> granted = _database.Write((connection, transaction) =>
        {
            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
                done.Parameters.AddWithValue("$key", TalkGrantedKey);
                if (done.ExecuteScalar() is not null)
                {
                    return (IReadOnlyList<string>)[];
                }
            }

            var changes = new List<(string Id, Permissions Set)>();
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT id, role, permissions FROM users ORDER BY name_key;";
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    if (!Enum.TryParse(reader.GetString(1), out Role role) || !Enum.IsDefined(role))
                    {
                        continue;
                    }

                    string stored = reader.GetString(2);
                    Permissions before = stored.Length == 0
                        ? role switch
                        {
                            Role.Admin => PermissionRules.AllBeforeTalk,
                            Role.Editor => PermissionRules.EditorBeforeTalk,
                            _ => Permissions.None,
                        }
                        : ReadPermissions(stored, role);
                    if (before is PermissionRules.AllBeforeTalk or PermissionRules.EditorBeforeTalk)
                    {
                        changes.Add((reader.GetString(0), before | Permissions.Talk));
                    }
                }
            }

            foreach ((string id, Permissions set) in changes)
            {
                using SqliteCommand update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE users SET permissions = $permissions WHERE id = $id;";
                update.Parameters.AddWithValue("$permissions", WriteNames(set));
                update.Parameters.AddWithValue("$id", id);
                update.ExecuteNonQuery();
            }

            using (SqliteCommand mark = connection.CreateCommand())
            {
                mark.Transaction = transaction;
                mark.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1');";
                mark.Parameters.AddWithValue("$key", TalkGrantedKey);
                mark.ExecuteNonQuery();
            }

            return (IReadOnlyList<string>)[.. changes.Select(change => change.Id)];
        });

        return [.. granted.Select(FindUser).OfType<UserRecord>()];
    }

    /// <summary>
    /// The one-time grant of <see cref="Permissions.Ptz"/>: moving a camera needed editing it before, so nobody
    /// who could move one loses it. Every admin and every stored set that holds <see cref="Permissions.EditDeviceSettings"/> gains
    /// Ptz; an empty stored set (a row from before permissions existed) is its role's default, which holds Ptz already for those roles, and is
    /// left as it is. It runs once per database, after <see cref="GrantTalkOnce"/>, which matches stored sets exactly: a <c>meta</c>
    /// key, written in the same transaction, says it has, so a Ptz an admin later clears stays cleared.
    /// </summary>
    /// <returns>The users who gained Ptz, as they are now; empty when the grant had already run.</returns>
    public IReadOnlyList<UserRecord> GrantPtzOnce()
    {
        IReadOnlyList<string> granted = _database.Write((connection, transaction) =>
        {
            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
                done.Parameters.AddWithValue("$key", PtzGrantedKey);
                if (done.ExecuteScalar() is not null)
                {
                    return (IReadOnlyList<string>)[];
                }
            }

            var changes = new List<(string Id, Permissions Set)>();
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT id, role, permissions FROM users ORDER BY name_key;";
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    if (!Enum.TryParse(reader.GetString(1), out Role role) || !Enum.IsDefined(role))
                    {
                        continue;
                    }

                    string stored = reader.GetString(2);
                    if (stored.Length == 0)
                    {
                        continue;
                    }

                    Permissions before = ReadPermissions(stored, role);
                    bool moved = role == Role.Admin || before.HasFlag(Permissions.EditDeviceSettings);
                    if (moved && !before.HasFlag(Permissions.Ptz))
                    {
                        // An admin's stored set is what Full was before Ptz, plus Ptz: the grant adds Ptz and nothing that came later.
                        changes.Add((reader.GetString(0), (role == Role.Admin ? PermissionRules.AllBeforePtz : before) | Permissions.Ptz));
                    }
                }
            }

            foreach ((string id, Permissions set) in changes)
            {
                using SqliteCommand update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = "UPDATE users SET permissions = $permissions WHERE id = $id;";
                update.Parameters.AddWithValue("$permissions", WriteNames(set));
                update.Parameters.AddWithValue("$id", id);
                update.ExecuteNonQuery();
            }

            using (SqliteCommand mark = connection.CreateCommand())
            {
                mark.Transaction = transaction;
                mark.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1');";
                mark.Parameters.AddWithValue("$key", PtzGrantedKey);
                mark.ExecuteNonQuery();
            }

            return (IReadOnlyList<string>)[.. changes.Select(change => change.Id)];
        });

        return [.. granted.Select(FindUser).OfType<UserRecord>()];
    }

    /// <summary>The user of this id, or null.</summary>
    public UserRecord? FindUser(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = _database.Connect();
        return ReadOne(connection, null, userId);
    }

    /// <summary>
    /// Once the box has switched to subscriptions, a user made or given another role gets the subscriptions their matrix in effect
    /// sends by (the role's defaults), in the same write.
    /// </summary>
    private void Subscribe(SqliteConnection connection, SqliteTransaction transaction, string userId)
    {
        if (Notifications.SubscriptionSync.Switched(connection, transaction))
        {
            Notifications.SubscriptionSync.User(connection, transaction, userId, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
            // The filters an admin set to notify everyone include the users made later.
            SubscriptionStore.JoinEveryone(connection, transaction, userId, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
        }

        // Our detector's kept-footage filter carries a rule only, which only an administrator writes: shown to them alone.
        using SqliteCommand role = connection.CreateCommand();
        role.Transaction = transaction;
        role.CommandText = "SELECT role FROM users WHERE id = $id;";
        role.Parameters.AddWithValue("$id", userId);
        bool admin = string.Equals(role.ExecuteScalar() as string, nameof(Role.Admin), StringComparison.OrdinalIgnoreCase);
        Alerts.CameraAlarmsMigration.PlaceFootageFor(connection, transaction, userId, admin);
    }

    /// <summary>
    /// Makes a user. With a password the user is active and must change it at the first sign-in; without one
    /// the user is invited and chooses it from an invite (<see cref="IssueInvite"/>). Every kind of user other
    /// than an admin keeps the permissions and scopes given; an admin holds every permission.
    /// </summary>
    /// <exception cref="AccountConflictException">The name, or the e-mail address, is another user's (whatever its case).</exception>
    /// <exception cref="ArgumentException">The name, e-mail address or password is outside <see cref="AccountRules"/>.</exception>
    public UserRecord CreateUser(NewUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        RequireRules(user.Name, user.Email, user.Password);
        string nameKey = AccountRules.NameKey(user.Name)!;
        string? email = EmailOf(user.Email);
        string? emailKey = AccountRules.EmailKey(email);
        string hash = user.Password is null ? NoPassword : PasswordHasher.Hash(user.Password, _iterations);
        Permissions permissions = user.Role == Role.Admin ? Permissions.All : user.Permissions;
        var record = new UserRecord(Guid.NewGuid().ToString("N"), user.Name.Trim(), user.Role)
        {
            Permissions = permissions,
            ViewScope = user.ViewScope,
            // An edit scope means something only with EditDeviceSettings; without it none is kept.
            EditScope = permissions.HasFlag(Permissions.EditDeviceSettings) ? user.EditScope : CameraScope.None,
            Email = email,
            Status = user.Password is null ? UserStatus.Invited : UserStatus.Active,
            MustChangePassword = user.Password is not null,
            Features = new FeatureLevelDictionary(user.Features),
        };
        long now = Now();
        _database.Write((connection, transaction) =>
        {
            RequireUnused(connection, transaction, nameKey, emailKey, exceptUserId: null);
            Execute(
                connection,
                transaction,
                """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms, permissions, view_scope, edit_scope, email, email_key, status, must_change_password, features)
                VALUES ($id, $name, $key, $hash, $role, $now, $permissions, $view, $edit, $email, $emailKey, $status, $must, $features);
                """,
                ("$id", record.Id),
                ("$name", record.Name),
                ("$key", nameKey),
                ("$hash", hash),
                ("$role", record.Role.ToString()),
                ("$now", now),
                ("$permissions", WriteNames(permissions)),
                ("$view", CameraScopeJson.Write(record.ViewScope)),
                ("$edit", CameraScopeJson.Write(record.EditScope)),
                ("$email", (object?)email ?? DBNull.Value),
                ("$emailKey", (object?)emailKey ?? DBNull.Value),
                ("$status", StatusText(record.Status)),
                ("$must", record.MustChangePassword ? 1 : 0),
                ("$features", WriteFeatures(record.Features)));
            Subscribe(connection, transaction, record.Id);
            return 0;
        });
        return record;
    }

    /// <summary>
    /// Changes a user. When the level, the permissions, the scopes or the status change, the user's sessions end in
    /// the same transaction (a narrowing must not wait for a session to lapse); a new name or e-mail address keeps them.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such user.</exception>
    /// <exception cref="AccountConflictException">The name, or the e-mail address, is another user's.</exception>
    /// <exception cref="LastAdminException">The change would leave no active admin.</exception>
    /// <exception cref="ArgumentException">The name or e-mail address is outside <see cref="AccountRules"/>.</exception>
    public UserRecord UpdateUser(string userId, UserChange change) => UpdateUser(userId, change, out _);

    /// <summary>
    /// <see cref="UpdateUser(string, UserChange)"/>; a user who stops being an admin loses the access tokens they made, revoked in
    /// the same transaction, which <paramref name="revokedTokens"/> gives.
    /// </summary>
    public UserRecord UpdateUser(string userId, UserChange change, out IReadOnlyList<Tokens.AccessToken> revokedTokens)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(change);
        RequireRules(change.Name ?? "x", change.ClearEmail ? null : change.Email, password: null);
        IReadOnlyList<Tokens.AccessToken> revoked = [];
        IReadOnlyList<long> endedKeys = [];
        (UserRecord updated, int ended) = _database.Write((connection, transaction) =>
        {
            (UserRecord current, string hash) = ReadWithHash(connection, transaction, userId) ?? throw new KeyNotFoundException("There is no such user.");
            string name = change.Name is null ? current.Name : change.Name.Trim();
            string? email = change.ClearEmail ? null : change.Email is null ? current.Email : EmailOf(change.Email);
            Role role = change.Role ?? current.Role;
            Permissions permissions = role == Role.Admin ? Permissions.All : change.Permissions ?? current.Permissions;
            CameraScope view = change.ViewScope ?? current.ViewScope;
            // A user who loses EditDeviceSettings loses the edit scope with it, so a later grant does not bring the old one back.
            CameraScope edit = permissions.HasFlag(Permissions.EditDeviceSettings) ? change.EditScope ?? current.EditScope : CameraScope.None;
            UserStatus status = change.Disabled switch
            {
                true => UserStatus.Disabled,
                false when current.Status == UserStatus.Disabled => hash == NoPassword ? UserStatus.Invited : UserStatus.Active,
                _ => current.Status,
            };

            // A level given replaces the one stored; a null one clears it, so the feature follows the preset again.
            var features = new Dictionary<string, FeatureLevel>(current.Features, StringComparer.Ordinal);
            foreach ((string feature, FeatureLevel? level) in change.Features ?? new Dictionary<string, FeatureLevel?>())
            {
                if (level is { } chosen)
                {
                    features[feature] = chosen;
                }
                else
                {
                    features.Remove(feature);
                }
            }

            string? emailKey = AccountRules.EmailKey(email);
            RequireUnused(connection, transaction, AccountRules.NameKey(name)!, emailKey, userId);
            bool wasActiveAdmin = current is { Role: Role.Admin, Status: UserStatus.Active };
            bool willBeActiveAdmin = role == Role.Admin && status == UserStatus.Active;
            if (wasActiveAdmin && !willBeActiveAdmin && ActiveAdmins(connection, transaction) <= 1)
            {
                throw new LastAdminException();
            }

            Execute(
                connection,
                transaction,
                """
                UPDATE users SET name = $name, name_key = $key, email = $email, email_key = $emailKey, role = $role,
                    permissions = $permissions, view_scope = $view, edit_scope = $edit, status = $status, features = $features
                WHERE id = $id;
                """,
                ("$name", name),
                ("$key", AccountRules.NameKey(name)!),
                ("$email", (object?)email ?? DBNull.Value),
                ("$emailKey", (object?)emailKey ?? DBNull.Value),
                ("$role", role.ToString()),
                ("$permissions", WriteNames(permissions)),
                ("$view", CameraScopeJson.Write(view)),
                ("$edit", CameraScopeJson.Write(edit)),
                ("$status", StatusText(status)),
                ("$features", WriteFeatures(new FeatureLevelDictionary(features))),
                ("$id", userId));
            bool narrowed = role != current.Role
                || !new FeatureLevelDictionary(features).Equals(current.Features)
                || permissions != current.Permissions
                || !view.Equals(current.ViewScope)
                || !edit.Equals(current.EditScope)
                || status != current.Status;
            int sessions = narrowed ? Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user;", ("$user", userId)) : 0;
            if (current.Role == Role.Admin && role != Role.Admin)
            {
                endedKeys = AddedModuleStore.EndKeysOf(connection, transaction, userId, ModuleKeys.MakerDemoted);
                revoked = Tokens.AccessTokens.RevokeMadeBy(connection, transaction, userId, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
            }

            if (role != current.Role && Notifications.SubscriptionSync.Switched(connection, transaction))
            {
                // Only the rows whose default the new role changes.
                IReadOnlyList<Domain.Notifications.RuleSetting> was = NotificationStore.Rules(connection, transaction, userId, current.Role == Role.Admin);
                Notifications.SubscriptionSync.Changed(connection, transaction, userId, was, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
            }

            return (current with
            {
                Name = name,
                Email = email,
                Role = role,
                Permissions = permissions,
                ViewScope = view,
                EditScope = edit,
                Status = status,
                Features = new FeatureLevelDictionary(features),
            }, sessions);
        });
        revokedTokens = revoked;

        // As for a deleted user: a listener that fails on the sessions never keeps the end of the tokens from being told.
        try
        {
            EndedOnPurpose(ended, EndedByUserChange);
        }
        finally
        {
            TellOfKeys(revoked, endedKeys, ModuleKeys.MakerDemoted);
        }

        return updated;
    }

    /// <summary>Deletes a user with their sessions, invites, notification settings and devices for push (all cascade).</summary>
    /// <returns>False when there is no such user.</returns>
    /// <exception cref="LastAdminException">The user is the last active admin.</exception>
    public bool DeleteUser(string userId) => DeleteUser(userId, out _);

    /// <summary>
    /// <see cref="DeleteUser(string)"/>, revoking the access tokens the user made in the same transaction (their rows stay, for
    /// the audit); <paramref name="revokedTokens"/> gives them.
    /// </summary>
    public bool DeleteUser(string userId, out IReadOnlyList<Tokens.AccessToken> revokedTokens)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        IReadOnlyList<Tokens.AccessToken> revoked = [];
        IReadOnlyList<long> endedKeys = [];
        (bool deleted, int ended) = _database.Write((connection, transaction) =>
        {
            if (ReadOne(connection, transaction, userId) is not { } current)
            {
                return (false, 0);
            }

            if (current is { Role: Role.Admin, Status: UserStatus.Active } && ActiveAdmins(connection, transaction) <= 1)
            {
                throw new LastAdminException();
            }

            int sessions = Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user;", ("$user", userId));
            Execute(connection, transaction, "DELETE FROM users WHERE id = $user;", ("$user", userId));
            endedKeys = AddedModuleStore.EndKeysOf(connection, transaction, userId, ModuleKeys.MakerDeleted);
            revoked = Tokens.AccessTokens.RevokeMadeBy(connection, transaction, userId, DateTimeOffset.FromUnixTimeMilliseconds(Now()));
            return (true, sessions);
        });
        revokedTokens = revoked;

        // Each is told, whichever listener fails: one that cannot close what a session or a token held open, or cannot forget the user, never
        // keeps the others from it.
        try
        {
            EndedOnPurpose(ended, EndedByDeletion);
        }
        finally
        {
            try
            {
                if (deleted)
                {
                    UserDeleted?.Invoke(userId);
                }
            }
            finally
            {
                TellOfKeys(revoked, endedKeys, ModuleKeys.MakerDeleted);
            }
        }

        return deleted;
    }

    /// <summary>
    /// Raised after a user is deleted, with their id: what another database keeps of them goes too (their reviewed marks;
    /// their wrong-detection marks stay, the dataset being the box's).
    /// </summary>
    public event Action<string>? UserDeleted;

    /// <summary>
    /// Raised after a change that revoked a user's access tokens is committed; it becomes <see cref="Tokens.AccessTokens.Ended"/>.
    /// </summary>
    public event Action? TokensRevoked;

    /// <summary>
    /// Raised after a change that ended the keys a user made for added modules is committed, with the modules' numbers and why; it becomes
    /// <see cref="AddedModuleStore.Changed"/>.
    /// </summary>
    public event Action<IReadOnlyList<long>, string>? ModuleKeysEnded;

    private void TellOfKeys(IReadOnlyList<Tokens.AccessToken> revoked, IReadOnlyList<long> endedKeys, string why)
    {
        try
        {
            if (revoked.Count > 0)
            {
                TokensRevoked?.Invoke();
            }
        }
        finally
        {
            if (endedKeys.Count > 0)
            {
                ModuleKeysEnded?.Invoke(endedKeys, why);
            }
        }
    }

    /// <summary>
    /// Makes an invite for a user: a random 256-bit token, stored only as its SHA-256, good for
    /// <see cref="InviteLifetime"/> and for one use. Any earlier invite of the user stops working.
    /// </summary>
    /// <returns>The token. It is not stored and cannot be read back.</returns>
    /// <exception cref="KeyNotFoundException">There is no such user.</exception>
    /// <exception cref="InvalidOperationException">The user is disabled.</exception>
    public string IssueInvite(string userId) => IssueInviteExpiring(userId).Token;

    /// <summary>As <see cref="IssueInvite"/>, with the expiry that was stored, so an answer can state the same instant.</summary>
    /// <exception cref="KeyNotFoundException">There is no such user.</exception>
    /// <exception cref="InvalidOperationException">The user is disabled.</exception>
    public (string Token, DateTimeOffset ExpiresUtc) IssueInviteExpiring(string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string token = NewToken();
        byte[] hash = HashOf(token);
        long now = Now();
        long expiresMs = now + Milliseconds(InviteLifetime);
        _database.Write((connection, transaction) =>
        {
            UserRecord user = ReadOne(connection, transaction, userId) ?? throw new KeyNotFoundException("There is no such user.");
            if (user.Status == UserStatus.Disabled)
            {
                throw new InvalidOperationException("A disabled user cannot be invited.");
            }

            Execute(connection, transaction, "DELETE FROM invites WHERE user_id = $user OR expires_ms <= $now;", ("$user", userId), ("$now", now));
            Execute(
                connection,
                transaction,
                "INSERT INTO invites (token_hash, user_id, created_ms, expires_ms) VALUES ($hash, $user, $now, $expires);",
                ("$hash", hash),
                ("$user", userId),
                ("$now", now),
                ("$expires", expiresMs));
            return 0;
        });
        return (token, DateTimeOffset.FromUnixTimeMilliseconds(expiresMs));
    }

    /// <summary>Whose invite this is, when the token is a live one: made by us, not used, not expired, its user not disabled. Null otherwise, whatever the reason.</summary>
    public InviteRecord? InspectInvite(string? token)
    {
        if (!IsToken(token))
        {
            return null;
        }

        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT users.id, users.name, invites.expires_ms FROM invites JOIN users ON users.id = invites.user_id
            WHERE invites.token_hash = $hash AND invites.expires_ms > $now AND users.status <> 'disabled';
            """;
        command.Parameters.AddWithValue("$hash", HashOf(token!));
        command.Parameters.AddWithValue("$now", Now());
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new InviteRecord(reader.GetString(0), reader.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)))
            : null;
    }

    /// <summary>
    /// Uses an invite: the user gets the password, is active, and the invite is gone, all in one write, so of any
    /// number of callers with the token exactly one wins. The user's other sessions and known browsers end, as at
    /// any password change.
    /// </summary>
    /// <returns>The user, or null when the token is not a live invite (including one used a moment ago).</returns>
    /// <exception cref="ArgumentException">The password is outside <see cref="AccountRules"/>; the invite is not used.</exception>
    public UserRecord? AcceptInvite(string? token, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (InspectInvite(token) is not { } invite)
        {
            return null;
        }

        if (AccountRules.CheckPassword(password, invite.UserName) is { } problem)
        {
            throw new ArgumentException(problem.Message);
        }

        string hash = PasswordHasher.Hash(password, _iterations);
        byte[] tokenHash = HashOf(token!);
        long now = Now();
        (bool used, int ended) = _database.Write((connection, transaction) =>
        {
            // Delete first: the row is what is used, and it can be deleted once.
            int taken = Execute(
                connection,
                transaction,
                "DELETE FROM invites WHERE token_hash = $hash AND expires_ms > $now AND user_id IN (SELECT id FROM users WHERE status <> 'disabled');",
                ("$hash", tokenHash),
                ("$now", now));
            if (taken == 0)
            {
                return (false, 0);
            }

            Execute(
                connection,
                transaction,
                "UPDATE users SET password_hash = $hash, status = 'active', must_change_password = 0 WHERE id = $user;",
                ("$hash", hash),
                ("$user", invite.UserId));
            Interlocked.Increment(ref _passwordEpoch);
            Execute(connection, transaction, "DELETE FROM known_browsers WHERE user_id = $user;", ("$user", invite.UserId));
            return (true, Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user;", ("$user", invite.UserId)));
        });
        EndedOnPurpose(ended, EndedByPasswordChange);
        return used ? FindUser(invite.UserId) : null;
    }

    /// <summary>
    /// Sets a user's password without the old one (an admin does this). Every session and known browser of the
    /// user ends, a user who was only invited becomes active, and the user must change the password at the next
    /// sign-in when <paramref name="mustChange"/> is true.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such user.</exception>
    /// <exception cref="ArgumentException">The password is outside <see cref="AccountRules"/>.</exception>
    public void SetPassword(string userId, string password, bool mustChange)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(password);
        string name = NameOf(userId) ?? throw new KeyNotFoundException("There is no such user.");
        if (AccountRules.CheckPassword(password, name) is { } problem)
        {
            throw new ArgumentException(problem.Message);
        }

        string hash = PasswordHasher.Hash(password, _iterations);
        int ended = _database.Write((connection, transaction) =>
        {
            if (Execute(
                connection,
                transaction,
                "UPDATE users SET password_hash = $hash, must_change_password = $must, status = CASE status WHEN 'invited' THEN 'active' ELSE status END WHERE id = $user;",
                ("$hash", hash),
                ("$must", mustChange ? 1 : 0),
                ("$user", userId)) == 0)
            {
                throw new KeyNotFoundException("There is no such user.");
            }

            Interlocked.Increment(ref _passwordEpoch);
            Execute(connection, transaction, "DELETE FROM invites WHERE user_id = $user;", ("$user", userId));
            Execute(connection, transaction, "DELETE FROM known_browsers WHERE user_id = $user;", ("$user", userId));
            return Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user;", ("$user", userId));
        });
        EndedOnPurpose(ended, EndedByPasswordChange);
    }

    /// <summary>Ends every session of a user (raising <see cref="SessionsEnded"/>).</summary>
    public void EndSessions(string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        int ended = _database.Write((connection, transaction) =>
            Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user;", ("$user", userId)));
        EndedOnPurpose(ended, EndedByUserChange);
    }

    /// <summary>How many admins are active: the number the last-admin rule counts.</summary>
    public int ActiveAdminCount()
    {
        using SqliteConnection connection = _database.Connect();
        return ActiveAdmins(connection, null);
    }

    private static int ActiveAdmins(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM users WHERE role = 'Admin' AND status = 'active';";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// True when the user exists, is an admin and is active, as the caller's transaction sees them: for a store that writes what only an
    /// admin may, so that the check and the write are one.
    /// </summary>
    internal static bool IsActiveAdmin(SqliteConnection connection, SqliteTransaction transaction, string userId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM users WHERE id = $id AND role = 'Admin' AND status = 'active';";
        command.Parameters.AddWithValue("$id", userId);
        return command.ExecuteScalar() is not null;
    }

    private UserRecord? ReadOne(SqliteConnection connection, SqliteTransaction? transaction, string userId) =>
        ReadWithHash(connection, transaction, userId)?.User;

    private (UserRecord User, string Hash)? ReadWithHash(SqliteConnection connection, SqliteTransaction? transaction, string userId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {UserColumns}, users.password_hash FROM users WHERE users.id = $id;";
        command.Parameters.AddWithValue("$id", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() && ReadUser(reader) is { } user ? (user, reader.GetString(11)) : null;
    }

    private static void RequireUnused(SqliteConnection connection, SqliteTransaction transaction, string nameKey, string? emailKey, string? exceptUserId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM users WHERE name_key = $key AND id <> $except;";
        command.Parameters.AddWithValue("$key", nameKey);
        command.Parameters.AddWithValue("$except", exceptUserId ?? string.Empty);
        if (command.ExecuteScalar() is not null)
        {
            throw new AccountConflictException("name");
        }

        if (emailKey is null)
        {
            return;
        }

        command.CommandText = "SELECT 1 FROM users WHERE email_key = $key AND id <> $except;";
        command.Parameters["$key"].Value = emailKey;
        if (command.ExecuteScalar() is not null)
        {
            throw new AccountConflictException("email");
        }
    }

    private static void RequireRules(string name, string? email, string? password)
    {
        ArgumentNullException.ThrowIfNull(name);
        AccountProblem? problem = AccountRules.CheckName(name)
            ?? AccountRules.CheckEmail(email)
            ?? (password is null ? null : AccountRules.CheckPassword(password, name));
        if (problem is not null)
        {
            throw new ArgumentException(problem.Message);
        }
    }

    private static string? EmailOf(string? email) => string.IsNullOrWhiteSpace(email) ? null : email.Trim();

    private static string StatusText(UserStatus status) => status switch
    {
        UserStatus.Active => "active",
        UserStatus.Invited => "invited",
        _ => "disabled",
    };

    private void EndedOnPurpose(int sessions, string reason)
    {
        Count(sessions, reason);
        if (sessions > 0)
        {
            SessionsEnded?.Invoke();
        }
    }

    /// <summary>
    /// Stores the password again at this release's cost. Only while the stored hash is still the one
    /// that was verified, so a password changed in the meantime is not put back. A failure to write
    /// is left for the next sign-in.
    /// </summary>
    internal void Rehash(string userId, string password, string verified)
    {
        string renewed = PasswordHasher.Hash(password, _iterations);
        try
        {
            int replaced = _database.Write((connection, transaction) => Execute(
                connection,
                transaction,
                "UPDATE users SET password_hash = $renewed WHERE id = $user AND password_hash = $verified;",
                ("$renewed", renewed),
                ("$user", userId),
                ("$verified", verified)));
            _rehashes.Add(replaced);
        }
        catch (SqliteException)
        {
            // The sign-in stands; the old hash still verifies and is replaced at the next one.
        }
    }

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsToken(string? token) => token is { Length: > 0 and <= MaxTokenLength };

    private static byte[] HashOf(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static long Milliseconds(TimeSpan span) => (long)span.TotalMilliseconds;

    /// <summary>
    /// The user in the first eleven columns (<see cref="UserColumns"/>), or null when the stored role is none this
    /// release knows: such a user is nobody. Whatever else cannot be read fails closed: a damaged scope is no
    /// cameras (and is logged), a damaged permission set is none, a status this release does not know is disabled.
    /// </summary>
    private UserRecord? ReadUser(SqliteDataReader reader)
    {
        if (!Enum.TryParse(reader.GetString(2), out Role role) || !Enum.IsDefined(role))
        {
            return null;
        }

        string id = reader.GetString(0);
        return new UserRecord(id, reader.GetString(1), role)
        {
            Permissions = ReadPermissions(reader.GetString(3), role),
            ViewScope = ReadScope(reader.GetString(4), id, "view"),
            EditScope = ReadScope(reader.GetString(5), id, "edit"),
            Email = reader.IsDBNull(6) ? null : reader.GetString(6),
            Status = reader.GetString(7) switch
            {
                "active" => UserStatus.Active,
                "invited" => UserStatus.Invited,
                _ => UserStatus.Disabled,
            },
            MustChangePassword = reader.GetInt64(8) != 0,
            LastActiveUtc = reader.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)),
            Features = ReadFeatures(reader.GetString(10)),
        };
    }

    /// <summary>
    /// The stored feature levels, <c>cases=manage,plates=view</c>. An entry that cannot be read is left out, so that feature follows the
    /// user's preset: a damaged entry never grants more than the preset, and the preset is what everyone had before levels.
    /// </summary>
    internal static FeatureLevelDictionary ReadFeatures(string stored)
    {
        var levels = new Dictionary<string, FeatureLevel>(StringComparer.Ordinal);
        foreach (string entry in stored.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && FeatureRules.TryParse(entry[(equals + 1)..], out FeatureLevel level))
            {
                levels[entry[..equals]] = level;
            }
        }

        return new FeatureLevelDictionary(levels);
    }

    /// <summary>The feature levels as stored, by feature id in ordinal order.</summary>
    internal static string WriteFeatures(FeatureLevelDictionary levels) => levels.ToString();

    /// <summary>The stored wire names; empty (a row from before permissions existed) is what the role held then; a name nobody knows is no permission at all.</summary>
    private static Permissions ReadPermissions(string stored, Role role)
    {
        if (stored.Length == 0)
        {
            return PermissionRules.DefaultFor(role);
        }

        Permissions set = Permissions.None;
        foreach (string name in stored.Split(','))
        {
            if (!PermissionRules.TryParse(name, out Permissions each))
            {
                return Permissions.None;
            }

            set |= each;
        }

        return set;
    }

    private static string WriteNames(Permissions set) => string.Join(',', PermissionRules.WireNames(set));

    private CameraScope ReadScope(string stored, string userId, string which)
    {
        if (CameraScopeJson.TryRead(stored, out CameraScope scope))
        {
            return scope;
        }

        if (_logger is not null)
        {
            ControlLog.DamagedScope(_logger, userId, which);
        }

        return CameraScope.None;
    }

    /// <summary>
    /// Removes every session that has ended by time and every known browser that has lapsed. Run
    /// inside a write that happens anyway.
    /// </summary>
    /// <returns>The sessions removed.</returns>
    private int Sweep(SqliteConnection connection, SqliteTransaction transaction, long now)
    {
        Execute(
            connection,
            transaction,
            "DELETE FROM known_browsers WHERE last_seen_ms <= $oldest;",
            ("$oldest", now - Milliseconds(KnownBrowserLifetime)));
        // The stricter of the limits sessions were last judged by and the settings' now: a raise not yet taken in by a look-up
        // (CurrentLimits) must not keep a session that had already ended.
        SessionLimits current = _limits();
        SessionLimits applied = Volatile.Read(ref _applied);
        var limits = new SessionLimits(Min(current.Idle, applied.Idle), Min(current.Lifetime, applied.Lifetime));
        return Execute(
            connection,
            transaction,
            "DELETE FROM sessions WHERE last_seen_ms <= $idle OR created_ms <= $oldest;",
            ("$idle", now - Milliseconds(limits.Idle)),
            ("$oldest", now - Milliseconds(limits.Lifetime)));
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command.ExecuteNonQuery();
    }

    private SessionTokens? Open(string userId, string? browserToken, bool remember, long? verifiedEpoch)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string sessionToken = NewToken();
        byte[] sessionHash = HashOf(sessionToken);
        byte[]? presented = remember && IsToken(browserToken) ? HashOf(browserToken!) : null;
        string freshBrowser = NewToken();
        long now = Now();
        (int expired, int overLimit, bool kept, bool refused) = _database.Write((connection, transaction) =>
        {
            int swept = Sweep(connection, transaction, now);

            // A password changed since the sign-in verified one, or the user was disabled meanwhile: no session.
            if (verifiedEpoch is { } epoch && (PasswordEpoch != epoch || !IsActive(connection, transaction, userId)))
            {
                return (swept, 0, false, true);
            }

            // Room is made before the new row is there, so the new session is never the one that goes.
            int pushedOut = Execute(
                connection,
                transaction,
                """
                DELETE FROM sessions WHERE token_hash IN (
                    SELECT token_hash FROM sessions WHERE user_id = $user
                    ORDER BY last_seen_ms DESC, created_ms DESC LIMIT -1 OFFSET $keep);
                """,
                ("$user", userId),
                ("$keep", MaxSessionsPerUser - 1));
            Execute(
                connection,
                transaction,
                "INSERT INTO sessions (token_hash, user_id, created_ms, last_seen_ms) VALUES ($hash, $user, $now, $now);",
                ("$hash", sessionHash),
                ("$user", userId),
                ("$now", now));
            if (!remember)
            {
                return (swept, pushedOut, false, false);
            }

            // The sweep above has removed a lapsed one, so a row that is still there is good.
            bool known = presented is not null && Execute(
                connection,
                transaction,
                "UPDATE known_browsers SET last_seen_ms = $now WHERE token_hash = $hash AND user_id = $user;",
                ("$now", now),
                ("$hash", presented),
                ("$user", userId)) == 1;
            if (!known)
            {
                Execute(
                    connection,
                    transaction,
                    """
                    DELETE FROM known_browsers WHERE token_hash IN (
                        SELECT token_hash FROM known_browsers WHERE user_id = $user
                        ORDER BY last_seen_ms DESC, created_ms DESC LIMIT -1 OFFSET $keep);
                    """,
                    ("$user", userId),
                    ("$keep", MaxKnownBrowsersPerUser - 1));
                Execute(
                    connection,
                    transaction,
                    "INSERT INTO known_browsers (token_hash, user_id, created_ms, last_seen_ms) VALUES ($hash, $user, $now, $now);",
                    ("$hash", HashOf(freshBrowser)),
                    ("$user", userId),
                    ("$now", now));
            }

            return (swept, pushedOut, known, false);
        });
        Count(expired, EndedByTime);
        if (refused)
        {
            return null;
        }

        _opened.Add(1);
        Count(overLimit, EndedByLimit);
        return new SessionTokens(sessionToken, kept ? browserToken! : remember ? freshBrowser : string.Empty);
    }

    private static bool IsActive(SqliteConnection connection, SqliteTransaction transaction, string userId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT status FROM users WHERE id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() is "active";
    }

    private string? NameOf(string userId)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM users WHERE id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() as string;
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private void Count(int sessions, string reason)
    {
        if (sessions > 0)
        {
            _ended.Add(sessions, new KeyValuePair<string, object?>("reason", reason));
        }
    }

    /// <summary>
    /// Writes the time of last use, unless another request has just done so. A failure to write is
    /// counted and does not fail the request: the session was valid when it was read.
    /// </summary>
    private void Touch(byte[] hash, long now)
    {
        try
        {
            int expired = _database.Write((connection, transaction) =>
            {
                int touched = Execute(
                    connection,
                    transaction,
                    "UPDATE sessions SET last_seen_ms = $now WHERE token_hash = $hash AND last_seen_ms <= $due;",
                    ("$now", now),
                    ("$hash", hash),
                    ("$due", now - Milliseconds(TouchInterval)));
                if (touched > 0)
                {
                    Execute(
                        connection,
                        transaction,
                        "UPDATE users SET last_active_ms = $now WHERE id = (SELECT user_id FROM sessions WHERE token_hash = $hash);",
                        ("$now", now),
                        ("$hash", hash));
                }

                return Sweep(connection, transaction, now);
            });
            Count(expired, EndedByTime);
        }
        catch (SqliteException)
        {
            _touchFailures.Add(1);
        }
    }
}
