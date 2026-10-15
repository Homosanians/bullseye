using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Access;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A user as the control plane keeps it. Scopes come with Phase 5; the one user of Phase 1 is an
/// admin, who has every camera. It holds neither the password nor its hash.
/// </summary>
public sealed record UserRecord(string Id, string Name, Role Role);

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
/// used for <see cref="SessionIdleLimit"/>, <see cref="SessionLifetime"/> after it was opened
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
    /// <summary>A session that was not used for this long has ended.</summary>
    public static readonly TimeSpan SessionIdleLimit = TimeSpan.FromDays(30);

    /// <summary>A session ends this long after it was opened, used or not.</summary>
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

    private readonly ControlDatabase _database;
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

    /// <param name="database">The control database.</param>
    /// <param name="time">The clock sessions are timed by.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host; the store adds its instruments to it.</param>
    public AccountStore(ControlDatabase database, TimeProvider time, Meter meter)
        : this(database, time, meter, PasswordHasher.Iterations)
    {
    }

    /// <summary>A store that hashes at another cost: for the tests, which cannot afford the real one hundreds of times.</summary>
    internal AccountStore(ControlDatabase database, TimeProvider time, Meter meter, int iterations)
    {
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
            "Sessions ended, by reason: signed_out, expired (idle or past its lifetime), limit (its user opened too many) or password_changed.");
        _touchFailures = meter.CreateCounter<long>(
            "bullseye.control.sessions.touch_failures",
            "{failure}",
            "Times the last use of a session could not be written. The request went on; a session that is never written ends as idle.");
    }

    public bool AnyUser()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM users LIMIT 1;";
        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Makes the first account, an admin, when there is none. Null when an account exists: the
    /// check and the insert are one transaction under the writer lock, so of any number of callers
    /// at once exactly one wins.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The name or the password is outside <see cref="AccountRules"/>. Check first with
    /// <see cref="AccountRules.Check"/> to tell the user what is wrong; this is the last line.
    /// </exception>
    /// <summary>
    /// Raised after sessions were ended on purpose: a sign-out, or a password change that ended the user's other
    /// sessions. Whoever holds something open for a session (a live socket) asks <see cref="FindSession"/> again.
    /// Sessions that lapse by time raise nothing; holders look again from time to time. Raised outside any lock or
    /// transaction; a handler must not throw and should not block.
    /// </summary>
    public event Action? SessionsEnded;

    public UserRecord? CreateFirstAdmin(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        if (AccountRules.Check(name, password) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(' ', problems.Select(problem => problem.Message)));
        }

        var user = new UserRecord(Guid.NewGuid().ToString("N"), name.Trim(), Role.Admin);
        string nameKey = AccountRules.NameKey(name)!;
        string hash = PasswordHasher.Hash(password, _iterations);
        long now = Now();
        return _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms)
                SELECT $id, $name, $key, $hash, $role, $now WHERE NOT EXISTS (SELECT 1 FROM users);
                """;
            command.Parameters.AddWithValue("$id", user.Id);
            command.Parameters.AddWithValue("$name", user.Name);
            command.Parameters.AddWithValue("$key", nameKey);
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$role", user.Role.ToString());
            command.Parameters.AddWithValue("$now", now);
            return command.ExecuteNonQuery() == 1 ? user : null;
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
            command.CommandText = "SELECT id, name, role, password_hash FROM users WHERE name_key = $key;";
            command.Parameters.AddWithValue("$key", nameKey);
            using SqliteDataReader reader = command.ExecuteReader();
            if (reader.Read() && ReadUser(reader) is { } found && PasswordHasher.IsReadable(reader.GetString(3)))
            {
                user = found;
                hash = reader.GetString(3);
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
    /// For the task that adds a route to this (none exists in Phase 1). First: this does not ask
    /// for the old password. The route must verify it through the sign-in throttle without opening
    /// a session; that needs a method on <c>SignInService</c> beside <c>SignIn</c> (Begin, Verify,
    /// Succeeded), which is not written yet. Second: a sign-in that verified the OLD password just
    /// before this change can still open its session just after it, because verifying and opening
    /// are two steps. Close that in the same change: open the session in the write that checks the
    /// stored hash is still the one verified, or keep the time of the change on the user and
    /// refuse sessions older than it other than the kept one.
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
            if (Execute(connection, transaction, "UPDATE users SET password_hash = $hash WHERE id = $user;", ("$hash", hash), ("$user", userId)) == 0)
            {
                return (false, swept, 0);
            }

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
    public string OpenSession(string userId) => Open(userId, browserToken: null, remember: false).SessionToken;

    /// <summary>
    /// Opens a session after the right password was typed, and makes the browser a known one, in one
    /// write. For a sign-in and for the first-run setup.
    /// </summary>
    /// <param name="userId">A user that exists.</param>
    /// <param name="browserToken">The known-browser token the browser presented, or null. When it is this user's and still good it is kept (and its time renewed); otherwise a new one is made.</param>
    /// <returns>Both tokens to give the browser. Neither is stored and neither can be read back.</returns>
    public SessionTokens OpenSessionFromBrowser(string userId, string? browserToken) => Open(userId, browserToken, remember: true);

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
    public UserRecord? FindSession(string? token, bool touch)
    {
        if (!IsToken(token))
        {
            return null;
        }

        byte[] hash = HashOf(token!);
        long now = Now();
        UserRecord? user;
        long created;
        long lastSeen;
        using (SqliteConnection connection = _database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT users.id, users.name, users.role, sessions.created_ms, sessions.last_seen_ms
                FROM sessions JOIN users ON users.id = sessions.user_id WHERE sessions.token_hash = $hash;
                """;
            command.Parameters.AddWithValue("$hash", hash);
            using SqliteDataReader reader = command.ExecuteReader();
            if (!reader.Read() || ReadUser(reader) is not { } found)
            {
                return null;
            }

            user = found;
            created = reader.GetInt64(3);
            lastSeen = reader.GetInt64(4);
        }

        if (now - lastSeen >= Milliseconds(SessionIdleLimit)
            || now - created >= Milliseconds(SessionLifetime)
            || created - now > Milliseconds(ClockTolerance))
        {
            return null;
        }

        if (touch && now - lastSeen >= Milliseconds(TouchInterval))
        {
            Touch(hash, now);
        }

        return user;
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

    /// <summary>The user in the first three columns, or null when the stored role is none this release knows: such a user is nobody.</summary>
    private static UserRecord? ReadUser(SqliteDataReader reader) =>
        Enum.TryParse(reader.GetString(2), out Role role) && Enum.IsDefined(role)
            ? new UserRecord(reader.GetString(0), reader.GetString(1), role)
            : null;

    /// <summary>
    /// Removes every session that has ended by time and every known browser that has lapsed. Run
    /// inside a write that happens anyway.
    /// </summary>
    /// <returns>The sessions removed.</returns>
    private static int Sweep(SqliteConnection connection, SqliteTransaction transaction, long now)
    {
        Execute(
            connection,
            transaction,
            "DELETE FROM known_browsers WHERE last_seen_ms <= $oldest;",
            ("$oldest", now - Milliseconds(KnownBrowserLifetime)));
        return Execute(
            connection,
            transaction,
            "DELETE FROM sessions WHERE last_seen_ms <= $idle OR created_ms <= $oldest;",
            ("$idle", now - Milliseconds(SessionIdleLimit)),
            ("$oldest", now - Milliseconds(SessionLifetime)));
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

    private SessionTokens Open(string userId, string? browserToken, bool remember)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string sessionToken = NewToken();
        byte[] sessionHash = HashOf(sessionToken);
        byte[]? presented = remember && IsToken(browserToken) ? HashOf(browserToken!) : null;
        string freshBrowser = NewToken();
        long now = Now();
        (int expired, int overLimit, bool kept) = _database.Write((connection, transaction) =>
        {
            int swept = Sweep(connection, transaction, now);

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
                return (swept, pushedOut, false);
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

            return (swept, pushedOut, known);
        });
        _opened.Add(1);
        Count(expired, EndedByTime);
        Count(overLimit, EndedByLimit);
        return new SessionTokens(sessionToken, kept ? browserToken! : remember ? freshBrowser : string.Empty);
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
                Execute(
                    connection,
                    transaction,
                    "UPDATE sessions SET last_seen_ms = $now WHERE token_hash = $hash AND last_seen_ms <= $due;",
                    ("$now", now),
                    ("$hash", hash),
                    ("$due", now - Milliseconds(TouchInterval)));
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
