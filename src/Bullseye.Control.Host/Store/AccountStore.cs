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
/// Users and their sessions.
/// <para>
/// Passwords are stored as <see cref="PasswordHasher"/> writes them. A sign-in with the right
/// password whose stored hash is below this release's cost stores a new hash at that cost
/// (<see cref="Verify"/>). A name that does not exist is verified against a hash nobody's password
/// matches, made at the same cost, so that the time an answer takes does not say which names exist.
/// </para>
/// <para>
/// A session is a random 256-bit token, given to the browser once and stored here only as its
/// SHA-256, so a copy of the database signs nobody in. It ends when it is closed, when it was not
/// used for <see cref="SessionIdleLimit"/>, <see cref="SessionLifetime"/> after it was opened
/// however much it is used, when its user's password changes (every session but the one that
/// changed it), or when its user opens more than <see cref="MaxSessionsPerUser"/> (the one used
/// longest ago ends first).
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

    /// <summary>The live sessions one user can have. Opening one more ends the one used longest ago.</summary>
    public const int MaxSessionsPerUser = 16;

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
    private readonly Counter<long> _rehashes;
    private readonly Counter<long> _opened;
    private readonly Counter<long> _ended;
    private readonly Counter<long> _touchFailures;

    /// <param name="database">The control database.</param>
    /// <param name="time">The clock sessions are timed by.</param>
    /// <param name="meter">The process's <c>Bullseye.Control</c> meter, owned by the host; the store adds its counters to it.</param>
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
        _database = database;
        _time = time;
        _iterations = iterations;

        // Made once, here, so that the first sign-in with an unknown name costs what every other does.
        _noSuchUser = PasswordHasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)), iterations);
        _passwordChecks = meter.CreateCounter<long>(
            "bullseye.control.accounts.password_checks",
            "{check}",
            "Passwords put through the hash to verify them, whatever came of it. Each costs a fifth of a second of one processor.");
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
    public UserRecord? CreateFirstAdmin(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        if (AccountRules.Check(name, password) is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join(' ', problems.Select(problem => problem.Message)));
        }

        var user = new UserRecord(Guid.NewGuid().ToString("N"), name.Trim(), Role.Admin);
        string hash = PasswordHasher.Hash(password, _iterations);
        long now = Now();
        return _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO users (id, name, password_hash, role, created_ms)
                SELECT $id, $name, $hash, $role, $now WHERE NOT EXISTS (SELECT 1 FROM users);
                """;
            command.Parameters.AddWithValue("$id", user.Id);
            command.Parameters.AddWithValue("$name", user.Name);
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$role", user.Role.ToString());
            command.Parameters.AddWithValue("$now", now);
            return command.ExecuteNonQuery() == 1 ? user : null;
        });
    }

    /// <summary>
    /// The user of this name when the password is theirs. A name that does not exist, and a name or
    /// a password too long to be anyone's, takes as long to refuse as a wrong password. Every call
    /// runs the hash once: the caller keeps guesses away from it (the sign-in throttle).
    /// </summary>
    public UserRecord? Verify(string name, string password)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);
        _passwordChecks.Add(1);
        UserRecord? user = null;
        string hash = _noSuchUser;
        string trimmed = name.Trim();
        if (trimmed.Length is > 0 and <= AccountRules.MaxNameLength)
        {
            using SqliteConnection connection = _database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT id, name, role, password_hash FROM users WHERE name = $name;";
            command.Parameters.AddWithValue("$name", trimmed);
            using SqliteDataReader reader = command.ExecuteReader();
            if (reader.Read() && ReadUser(reader) is { } found)
            {
                user = found;
                hash = reader.GetString(3);
            }
        }

        if (!PasswordHasher.Verify(password, hash) || user is null)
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
    /// Gives a user a new password and ends every session of theirs but the one named, so that
    /// whoever else was signed in with the old password is out. This does not ask for the old
    /// password: the caller verifies it first, through the same throttle as a sign-in.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="newPassword">The new password.</param>
    /// <param name="keepSessionToken">The token of the session that makes the change, which stays; null to end them all.</param>
    /// <returns>False when there is no such user; nothing was changed.</returns>
    /// <exception cref="ArgumentException">The password is outside <see cref="AccountRules"/>.</exception>
    public bool ChangePassword(string userId, string newPassword, string? keepSessionToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(newPassword);
        if (AccountRules.CheckPassword(newPassword) is { } problem)
        {
            throw new ArgumentException(problem.Message);
        }

        string hash = PasswordHasher.Hash(newPassword, _iterations);
        byte[] keep = IsToken(keepSessionToken) ? HashOf(keepSessionToken!) : [];
        long now = Now();
        (bool changed, int expired, int ended) = _database.Write((connection, transaction) =>
        {
            int swept = Sweep(connection, transaction, now);
            if (Execute(connection, transaction, "UPDATE users SET password_hash = $hash WHERE id = $user;", ("$hash", hash), ("$user", userId)) == 0)
            {
                return (false, swept, 0);
            }

            int others = Execute(connection, transaction, "DELETE FROM sessions WHERE user_id = $user AND token_hash <> $keep;", ("$user", userId), ("$keep", keep));
            return (true, swept, others);
        });
        Count(expired, EndedByTime);
        Count(ended, EndedByPasswordChange);
        return changed;
    }

    /// <summary>Opens a session for a user that exists.</summary>
    /// <returns>The token to give the browser. It is not stored and cannot be read back.</returns>
    public string OpenSession(string userId)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        byte[] hash = HashOf(token);
        long now = Now();
        (int expired, int overLimit) = _database.Write((connection, transaction) =>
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
                ("$hash", hash),
                ("$user", userId),
                ("$now", now));
            return (swept, pushedOut);
        });
        _opened.Add(1);
        Count(expired, EndedByTime);
        Count(overLimit, EndedByLimit);
        return token;
    }

    /// <summary>
    /// The user a session token belongs to, or null when there is no such session or it has ended.
    /// Reads only, but for the time of last use once per <see cref="TouchInterval"/>.
    /// </summary>
    public UserRecord? FindSession(string? token)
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

        if (now - lastSeen >= Milliseconds(SessionIdleLimit) || now - created >= Milliseconds(SessionLifetime))
        {
            return null;
        }

        if (now - lastSeen >= Milliseconds(TouchInterval))
        {
            Touch(hash, now);
        }

        return user;
    }

    /// <summary>Ends a session: its row is deleted. A token that names no session is ignored.</summary>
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
    }

    private static bool IsToken(string? token) => token is { Length: > 0 and <= MaxTokenLength };

    private static byte[] HashOf(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static long Milliseconds(TimeSpan span) => (long)span.TotalMilliseconds;

    /// <summary>The user in the first three columns, or null when the stored role is none this release knows: such a user is nobody.</summary>
    private static UserRecord? ReadUser(SqliteDataReader reader) =>
        Enum.TryParse(reader.GetString(2), out Role role) && Enum.IsDefined(role)
            ? new UserRecord(reader.GetString(0), reader.GetString(1), role)
            : null;

    /// <summary>Removes every session that has ended by time. Run inside a write that happens anyway.</summary>
    private static int Sweep(SqliteConnection connection, SqliteTransaction transaction, long now) =>
        Execute(
            connection,
            transaction,
            "DELETE FROM sessions WHERE last_seen_ms <= $idle OR created_ms <= $oldest;",
            ("$idle", now - Milliseconds(SessionIdleLimit)),
            ("$oldest", now - Milliseconds(SessionLifetime)));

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

    /// <summary>
    /// Stores the password again at this release's cost. Only while the stored hash is still the one
    /// that was verified, so a password changed in the meantime is not put back. A failure to write
    /// is left for the next sign-in.
    /// </summary>
    private void Rehash(string userId, string password, string verified)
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
}
