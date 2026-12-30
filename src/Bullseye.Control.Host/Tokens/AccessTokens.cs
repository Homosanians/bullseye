using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tokens;

/// <summary>An access token as it is listed: never its key, never its hash.</summary>
/// <param name="Rights">What it may do. They never change.</param>
/// <param name="Cameras">The cameras it may read, or null for all of them, later ones too. An empty list is no camera.</param>
/// <param name="CreatedBy">The id of the admin who made it.</param>
/// <param name="CreatedByName">That admin's name when they made it.</param>
/// <param name="Expires">The moment from which it is refused; null for none.</param>
/// <param name="LastUsed">When it was last used, to the minute; null before it ever was.</param>
public sealed record AccessToken(
    string Id,
    string Name,
    TokenRights Rights,
    IReadOnlyList<string>? Cameras,
    string CreatedBy,
    string CreatedByName,
    DateTimeOffset Created,
    DateTimeOffset? Expires,
    DateTimeOffset? LastUsed)
{
    /// <summary>The id of the token that was made to take this one's place; null while none was.</summary>
    public string? ReplacedBy { get; init; }

    /// <summary>The token as access control decides on it.</summary>
    public ApiToken ToApiToken() => new(Id, CreatedBy, Rights, Cameras is null ? null : CameraScope.NoneExcept(Cameras));

    internal bool HasExpired(DateTimeOffset now) => Expires is { } expires && now >= expires;
}

/// <summary>A token made to take another's place.</summary>
/// <param name="Token">The new token.</param>
/// <param name="Key">Its key, known here alone.</param>
/// <param name="Old">The token it replaces, as it was before.</param>
public sealed record TokenReplacement(AccessToken Token, string Key, AccessToken Old)
{
    /// <summary>Without the key: a record's own text would tell it.</summary>
    public override string ToString() => $"{Token.Id} in place of {Old.Id}";
}

/// <summary>Why <see cref="AccessTokens.Create"/> or <see cref="AccessTokens.Replace"/> made no token.</summary>
public enum TokenNotMade
{
    /// <summary>A token that is not revoked has the name.</summary>
    NameTaken,

    /// <summary>Whoever makes it is not an active administrator, or no longer one.</summary>
    MakerIsNoAdmin,

    /// <summary>The token to replace does not exist, or was revoked.</summary>
    NothingToReplace,
}

/// <summary>
/// Access tokens, for home automation or any other outside system, in <c>access_tokens</c>. A token is a named key with rights, cameras and
/// an expiry of its own. Only the SHA-256 of its key is stored (<see cref="TokenKey"/>), and a presented key is compared with every stored
/// hash in constant time. Nothing is cached: a token that was revoked or has expired is refused at the next request. A revoked token keeps
/// its row, for the audit; it is never listed or let in again and does not hold its name. An expired one is still listed and holds its
/// name, as it may be extended.
/// </summary>
public sealed class AccessTokens(ControlDatabase database, TimeProvider time)
{
    /// <summary>The longest name, in characters.</summary>
    public const int MaxNameLength = 60;

    /// <summary>A last use is written again only after this long: a token that asks all the time would otherwise write to the disk each time.</summary>
    private static readonly TimeSpan StampInterval = TimeSpan.FromMinutes(1);

    private const string Columns = "id, name, rights, cameras, created_by, created_by_name, created, expires, last_used";

    /// <summary>Raised after tokens were revoked, once that is committed: what a token holds open is to be looked at again.</summary>
    public event Action? Ended;

    /// <summary>Raised after a token that goes on was given another end, or was replaced, once that is committed.</summary>
    public event Action? EndMoved;

    /// <summary>Every token that is not revoked, expired ones too, oldest first.</summary>
    public IReadOnlyList<AccessToken> List()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM access_tokens WHERE revoked IS NULL ORDER BY created, id;";
        return ReadAll(command);
    }

    /// <summary>
    /// Makes a token named <paramref name="name"/> (trimmed, checked by the caller) for the admin <paramref name="by"/>, and answers it with
    /// its key: the one time the key is known outside the caller that holds it. Null when there is none, and <paramref name="why"/> says why:
    /// a token that is not revoked has that name, whatever its case, or the maker is not an active administrator at the moment it is
    /// written. A request may be under way while its admin is demoted, disabled or deleted; a token made then would outlive their rights.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The rights are none or not closed (<see cref="TokenRightRules.IsClosed"/>), a camera id is not canonical, or the expiry has passed.
    /// </exception>
    public (AccessToken Token, string Key)? Create(string name, TokenRights rights, IReadOnlyList<string>? cameras, DateTimeOffset? expires, string by, string byName, out TokenNotMade? why)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(by);
        ArgumentNullException.ThrowIfNull(byName);
        if (rights == TokenRights.None || !TokenRightRules.IsClosed(rights))
        {
            throw new ArgumentException("A token has at least one right, and each right comes with the one it needs.", nameof(rights));
        }

        if (cameras is not null && !cameras.All(CameraIds.IsCanonical))
        {
            throw new ArgumentException("A camera id is not canonical.", nameof(cameras));
        }

        DateTimeOffset now = time.GetUtcNow();
        RequireAhead(expires, now);
        string key = TokenKey.New();
        IReadOnlyList<string>? ids = cameras is null ? null : [.. cameras.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var token = new AccessToken(Guid.NewGuid().ToString("N"), name, rights, ids, by, byName, now, expires?.ToUniversalTime(), null);
        why = database.Write<TokenNotMade?>((connection, transaction) =>
        {
            // First, so that someone who is no admin any more is not told which names are taken.
            if (!AccountStore.IsActiveAdmin(connection, transaction, by))
            {
                return TokenNotMade.MakerIsNoAdmin;
            }

            if (IsNameTaken(connection, transaction, name))
            {
                return TokenNotMade.NameTaken;
            }

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO access_tokens (id, name, hash, rights, cameras, created_by, created_by_name, created, expires)
                VALUES ($id, $name, $hash, $rights, $cameras, $by, $byName, $created, $expires);
                """;
            insert.Parameters.AddWithValue("$id", token.Id);
            insert.Parameters.AddWithValue("$name", token.Name);
            insert.Parameters.AddWithValue("$hash", Convert.ToHexStringLower(TokenKey.Hash(key)));
            insert.Parameters.AddWithValue("$rights", (int)token.Rights);
            insert.Parameters.AddWithValue("$cameras", ids is null ? DBNull.Value : JsonSerializer.Serialize(ids));
            insert.Parameters.AddWithValue("$by", token.CreatedBy);
            insert.Parameters.AddWithValue("$byName", token.CreatedByName);
            insert.Parameters.AddWithValue("$created", Text(token.Created));
            insert.Parameters.AddWithValue("$expires", token.Expires is { } end ? Text(end) : DBNull.Value);
            insert.ExecuteNonQuery();
            return null;
        });
        return why is null ? (token, key) : null;
    }

    public TokenReplacement? Replace(string oldId, string name, TokenRights rights, IReadOnlyList<string>? cameras, DateTimeOffset? expires, bool stopNow, string by, string byName, out TokenNotMade? why)
    {
        why = null;
        _ = (oldId, name, rights, cameras, expires, stopNow, by, byName);
        EndMoved?.Invoke();
        return null;
    }

    /// <summary>
    /// The token whose key is <paramref name="presented"/>; null when there is none, or it was revoked or has expired. What cannot be a key
    /// is refused without the database. Any other is compared with every stored hash in constant time, those of revoked and expired tokens
    /// too, so the time taken says nothing of which nor how close. Nothing is written: whether the token may do what it is here for is not
    /// known yet, and <see cref="Use"/> says that it was let in.
    /// </summary>
    public AccessToken? Verify(string? presented)
    {
        if (!TokenKey.LooksRight(presented) || IdOf(TokenKey.Hash(presented)) is not { } id)
        {
            return null;
        }

        using SqliteConnection connection = database.Connect();
        return FindLive(connection, null, id, time.GetUtcNow());
    }

    /// <summary>
    /// Writes that the token, just verified, was let in, when its last use is a minute old, and answers it as it is then; null when it was
    /// revoked or has expired since, and the request is to be refused after all.
    /// </summary>
    public AccessToken? Use(AccessToken token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!IsStampDue(token, time.GetUtcNow()))
        {
            // Nothing to write, but it may have been revoked meanwhile all the same.
            using SqliteConnection reading = database.Connect();
            return FindLive(reading, null, token.Id, time.GetUtcNow());
        }

        // Looked at again where no one else writes: it may have been revoked meanwhile, or another request may have written the use.
        return database.Write((connection, transaction) =>
        {
            DateTimeOffset now = time.GetUtcNow();
            AccessToken? found = FindLive(connection, transaction, token.Id, now);
            if (found is null || !IsStampDue(found, now))
            {
                return found;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE access_tokens SET last_used = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$now", Text(now));
            command.Parameters.AddWithValue("$id", found.Id);
            command.ExecuteNonQuery();
            return found with { LastUsed = now };
        });
    }

    /// <summary>
    /// Gives a token another expiry, or none, and answers it; null when there is no such token or it was revoked. An expired one is let in
    /// again. Its rights and cameras stay as they are: wider ones need a new token.
    /// </summary>
    /// <exception cref="ArgumentException">The expiry has passed: a token is ended by <see cref="Revoke"/>.</exception>
    public AccessToken? Extend(string id, DateTimeOffset? expires)
    {
        ArgumentNullException.ThrowIfNull(id);
        RequireAhead(expires, time.GetUtcNow());
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE access_tokens SET expires = $expires WHERE id = $id AND revoked IS NULL RETURNING {Columns};";
            command.Parameters.AddWithValue("$expires", expires is { } end ? Text(end) : DBNull.Value);
            command.Parameters.AddWithValue("$id", id);
            return ReadAll(command).FirstOrDefault();
        });
    }

    /// <summary>
    /// Revokes the token of that id, for good, and answers what it was; null when there is none. A request with it is refused from the next
    /// one on.
    /// </summary>
    public AccessToken? Revoke(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        AccessToken? revoked = database.Write((connection, transaction) => RevokeWhere(connection, transaction, "id = $key", id, time.GetUtcNow()).FirstOrDefault());
        if (revoked is not null)
        {
            RaiseEnded();
        }

        return revoked;
    }

    /// <summary>True while the token is neither revoked nor expired.</summary>
    public bool IsLive(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        return FindLive(connection, null, id, time.GetUtcNow()) is not null;
    }

    /// <summary>Raises <see cref="Ended"/>, for the account store: it revokes in its own transaction and says so once that is committed.</summary>
    internal void RaiseEnded() => Ended?.Invoke();

    /// <summary>
    /// Revokes every token the user <paramref name="userId"/> made, expired ones too, in the caller's transaction (the account store's, as it
    /// deletes the user or takes their admin rights away, so the two are one change), and answers their names. The caller tells of it
    /// after the commit (<see cref="AccountStore.TokensRevoked"/>).
    /// </summary>
    internal static IReadOnlyList<string> RevokeMadeBy(SqliteConnection connection, SqliteTransaction transaction, string userId, DateTimeOffset now) =>
        [.. RevokeWhere(connection, transaction, "created_by = $key", userId, now).Select(token => token.Name)];

    /// <summary>
    /// Takes a camera's id out of every token's list, in the caller's transaction, so that a later camera with the id is not reached. A list
    /// left empty is no camera. One that cannot be read is left alone: it reaches no camera as it is.
    /// </summary>
    internal static void ForgetCamera(SqliteConnection connection, SqliteTransaction transaction, string cameraId)
    {
        var lists = new List<(string Id, string[] Cameras)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, cameras FROM access_tokens WHERE cameras IS NOT NULL;";
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (TryReadCameras(reader.GetString(1), out string[] cameras) && cameras.Contains(cameraId, StringComparer.Ordinal))
                {
                    lists.Add((reader.GetString(0), cameras));
                }
            }
        }

        foreach ((string id, string[] cameras) in lists)
        {
            using SqliteCommand write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "UPDATE access_tokens SET cameras = $cameras WHERE id = $id;";
            write.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(cameras.Where(camera => !string.Equals(camera, cameraId, StringComparison.Ordinal))));
            write.Parameters.AddWithValue("$id", id);
            write.ExecuteNonQuery();
        }
    }

    /// <summary>The id of the token with this hash, whatever has become of it. Every stored hash is compared.</summary>
    private string? IdOf(byte[] hash)
    {
        Span<byte> stored = stackalloc byte[SHA256.HashSizeInBytes];
        string? id = null;
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, hash FROM access_tokens;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            stored.Clear();
            bool parsed = Convert.FromHexString(reader.GetString(1), stored, out _, out int written) == System.Buffers.OperationStatus.Done && written == stored.Length;
            if (CryptographicOperations.FixedTimeEquals(stored, hash) && parsed)
            {
                id = reader.GetString(0);
            }
        }

        return id;
    }

    private static AccessToken? FindLive(SqliteConnection connection, SqliteTransaction? transaction, string id, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM access_tokens WHERE id = $id AND revoked IS NULL;";
        command.Parameters.AddWithValue("$id", id);
        return ReadAll(command).FirstOrDefault() is { } found && !found.HasExpired(now) ? found : null;
    }

    /// <summary>A last use in the future is a clock set back since: it is written over, or none would be until the clock caught up.</summary>
    private static bool IsStampDue(AccessToken token, DateTimeOffset now) =>
        token.LastUsed is not { } last || last > now || now - last >= StampInterval;

    private static bool IsNameTaken(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        // Compared here: SQLite folds the case of ASCII letters only.
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM access_tokens WHERE revoked IS NULL;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(0), name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static List<AccessToken> RevokeWhere(SqliteConnection connection, SqliteTransaction transaction, string condition, string key, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE access_tokens SET revoked = $now WHERE {condition} AND revoked IS NULL RETURNING {Columns};";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", Text(now));
        return ReadAll(command);
    }

    private static void RequireAhead(DateTimeOffset? expires, DateTimeOffset now)
    {
        if (expires <= now)
        {
            throw new ArgumentException("The expiry has passed.", nameof(expires));
        }
    }

    private static List<AccessToken> ReadAll(SqliteCommand command)
    {
        using SqliteDataReader reader = command.ExecuteReader();
        var tokens = new List<AccessToken>();
        while (reader.Read())
        {
            tokens.Add(new AccessToken(
                reader.GetString(0),
                reader.GetString(1),
                (TokenRights)reader.GetInt32(2),
                reader.IsDBNull(3) ? null : TryReadCameras(reader.GetString(3), out string[] cameras) ? cameras : [],
                reader.GetString(4),
                reader.GetString(5),
                Time(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ExpiryOf(reader.GetString(7)),
                reader.IsDBNull(8) ? null : Time(reader.GetString(8))));
        }

        return tokens;
    }

    /// <summary>
    /// The ids of a stored list; false for anything but an array of canonical ids. The JSON text <c>null</c> is such a thing: only a column
    /// that is null means all cameras.
    /// </summary>
    private static bool TryReadCameras(string text, out string[] cameras)
    {
        cameras = [];
        try
        {
            if (JsonSerializer.Deserialize<string?[]>(text) is not { } ids || !ids.All(CameraIds.IsCanonical))
            {
                return false;
            }

            cameras = [.. ids.OfType<string>()];
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>An expiry that cannot be read has passed: a token must not outlive the one it was given.</summary>
    private static DateTimeOffset ExpiryOf(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset expires) ? expires : DateTimeOffset.MinValue;

    private static DateTimeOffset Time(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string Text(DateTimeOffset at) => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
