using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.HomeAway;

/// <summary>A mode token as it is listed: never its secret, never its hash.</summary>
/// <param name="CreatedBy">The id of the admin who made it.</param>
/// <param name="CreatedByName">That admin's name when they made it.</param>
/// <param name="LastUsed">When it last read or switched the mode; null before it ever did.</param>
public sealed record ModeToken(string Id, string Name, string CreatedBy, string CreatedByName, DateTimeOffset Created, DateTimeOffset? LastUsed);

/// <summary>A token just made, with its secret: the one time the secret is known outside the caller that holds it.</summary>
public sealed record NewModeToken(ModeToken Token, string Secret);

/// <summary>
/// Mode tokens, for home automation or any outside system, in <c>mode_tokens</c>. A token is a named secret that may only read the mode and switch
/// it (<see cref="Api.ModeTokenGate"/>). The secret is 32 random bytes in base64url (43 characters); only its SHA-256 is stored, and a
/// presented secret is compared with every stored hash in constant time. Nothing is cached: a revoked token is refused at the next request.
/// A revoked token keeps its row (<c>revoked</c> set), for the audit; it is never listed, matched or counted against a new name again.
/// </summary>
public sealed class ModeTokens(ControlDatabase database, TimeProvider time)
{
    /// <summary>The longest name, in characters.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The length of a secret in characters.</summary>
    public const int SecretLength = 43;

    private const int SecretBytes = 32;
    private const int HashBytes = 32;

    /// <summary>Every live token, oldest first.</summary>
    public IReadOnlyList<ModeToken> List()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM mode_tokens WHERE revoked IS NULL ORDER BY created, id;";
        using SqliteDataReader reader = command.ExecuteReader();
        var tokens = new List<ModeToken>();
        while (reader.Read())
        {
            tokens.Add(Read(reader));
        }

        return tokens;
    }

    /// <summary>
    /// Makes a token named <paramref name="name"/> (trimmed, checked by the caller) for the admin <paramref name="createdBy"/>; null when a live
    /// token of that name exists, whatever its case.
    /// </summary>
    public NewModeToken? Create(string name, string createdBy, string createdByName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdBy);
        ArgumentNullException.ThrowIfNull(createdByName);
        string secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretBytes));
        var token = new ModeToken(Guid.NewGuid().ToString("N"), name, createdBy, createdByName, time.GetUtcNow(), null);
        bool made = database.Write((connection, transaction) =>
        {
            using (SqliteCommand taken = connection.CreateCommand())
            {
                taken.Transaction = transaction;
                taken.CommandText = "SELECT name FROM mode_tokens WHERE revoked IS NULL;";
                using SqliteDataReader reader = taken.ExecuteReader();
                while (reader.Read())
                {
                    if (string.Equals(reader.GetString(0), name, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO mode_tokens (id, name, hash, created_by, created_by_name, created, last_used, revoked)
                VALUES ($id, $name, $hash, $by, $byName, $created, NULL, NULL);
                """;
            insert.Parameters.AddWithValue("$id", token.Id);
            insert.Parameters.AddWithValue("$name", token.Name);
            insert.Parameters.AddWithValue("$hash", Convert.ToHexStringLower(Hash(secret)));
            insert.Parameters.AddWithValue("$by", token.CreatedBy);
            insert.Parameters.AddWithValue("$byName", token.CreatedByName);
            insert.Parameters.AddWithValue("$created", token.Created.ToString("O", CultureInfo.InvariantCulture));
            return insert.ExecuteNonQuery() == 1;
        });
        return made ? new NewModeToken(token, secret) : null;
    }

    /// <summary>
    /// Revokes the live token of that id and answers what it was; null when there is none. Its row stays, marked revoked. A request with it
    /// is refused from the next one on.
    /// </summary>
    public ModeToken? Revoke(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return RevokeWhere("id = $key", id).FirstOrDefault();
    }

    /// <summary>
    /// Revokes every live token the user <paramref name="userId"/> made, in the caller's transaction (the account store's, as it deletes
    /// the user or takes their admin rights away, so the two are one change), and answers their names.
    /// </summary>
    internal static IReadOnlyList<string> RevokeMadeBy(SqliteConnection connection, SqliteTransaction transaction, string userId, DateTimeOffset now) =>
        [.. RevokeWhere(connection, transaction, "created_by = $key", userId, now).Select(token => token.Name)];

    private List<ModeToken> RevokeWhere(string condition, string key) =>
        database.Write((connection, transaction) => RevokeWhere(connection, transaction, condition, key, time.GetUtcNow()));

    private static List<ModeToken> RevokeWhere(SqliteConnection connection, SqliteTransaction transaction, string condition, string key, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"UPDATE mode_tokens SET revoked = $now WHERE {condition} AND revoked IS NULL RETURNING {Columns};";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
        using SqliteDataReader reader = command.ExecuteReader();
        var revoked = new List<ModeToken>();
        while (reader.Read())
        {
            revoked.Add(Read(reader));
        }

        return revoked;
    }

    /// <summary>
    /// The token whose secret is <paramref name="presented"/>, with its last use stamped now; null for none. The presented secret's hash is
    /// compared with every stored hash in constant time, and every one is compared, so the time taken says nothing of which nor how close.
    /// </summary>
    public ModeToken? Verify(string? presented)
    {
        if (presented is not { Length: SecretLength })
        {
            return null;
        }

        byte[] hash = Hash(presented);
        Span<byte> stored = stackalloc byte[HashBytes];
        ModeToken? found = null;
        using (SqliteConnection connection = database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {Columns}, hash FROM mode_tokens WHERE revoked IS NULL;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                stored.Clear();
                bool parsed = Convert.FromHexString(reader.GetString(6), stored, out _, out int written) == System.Buffers.OperationStatus.Done && written == HashBytes;
                if (CryptographicOperations.FixedTimeEquals(stored, hash) && parsed && found is null)
                {
                    found = Read(reader);
                }
            }
        }

        if (found is null)
        {
            return null;
        }

        DateTimeOffset now = time.GetUtcNow();
        int stamped = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE mode_tokens SET last_used = $now WHERE id = $id AND revoked IS NULL;";
            command.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$id", found.Id);
            return command.ExecuteNonQuery();
        });

        // Revoked between the read and the stamp: refused.
        return stamped == 1 ? found with { LastUsed = now } : null;
    }

    private const string Columns = "id, name, created_by, created_by_name, created, last_used";

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    private static ModeToken Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        reader.IsDBNull(5) ? null : DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
}
