using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.HomeAway;

/// <summary>A mode token as it is listed: never its secret, never its hash.</summary>
/// <param name="CreatedBy">The id of the admin who made it.</param>
/// <param name="LastUsed">When it last read or switched the mode; null before it ever did.</param>
public sealed record ModeToken(string Id, string Name, string CreatedBy, DateTimeOffset Created, DateTimeOffset? LastUsed);

/// <summary>A token just made, with its secret: the one time the secret is known outside the caller that holds it.</summary>
public sealed record NewModeToken(ModeToken Token, string Secret);

/// <summary>
/// Home Assistant mode tokens (modes plan, Task 6), in <c>mode_tokens</c>. A token is a named secret that may only read the mode and switch
/// it (<see cref="Api.ModeTokenGate"/>). The secret is 32 random bytes in base64url (43 characters); only its SHA-256 is stored, and a
/// presented secret is compared with every stored hash in constant time. Nothing is cached: a revoked token is refused at the next request.
/// </summary>
public sealed class ModeTokens(ControlDatabase database, TimeProvider time)
{
    /// <summary>The longest name, in characters.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The length of a secret in characters.</summary>
    public const int SecretLength = 43;

    private const int SecretBytes = 32;
    private const int HashBytes = 32;

    /// <summary>Every token, oldest first.</summary>
    public IReadOnlyList<ModeToken> List()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_by, created, last_used FROM mode_tokens ORDER BY created, id;";
        using SqliteDataReader reader = command.ExecuteReader();
        var tokens = new List<ModeToken>();
        while (reader.Read())
        {
            tokens.Add(Read(reader));
        }

        return tokens;
    }

    /// <summary>Makes a token named <paramref name="name"/> (trimmed, checked by the caller); null when a token of that name exists, whatever its case.</summary>
    public NewModeToken? Create(string name, string createdBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdBy);
        string secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretBytes));
        var token = new ModeToken(Guid.NewGuid().ToString("N"), name, createdBy, time.GetUtcNow(), null);
        bool made = database.Write((connection, transaction) =>
        {
            using (SqliteCommand taken = connection.CreateCommand())
            {
                taken.Transaction = transaction;
                taken.CommandText = "SELECT name FROM mode_tokens;";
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
                INSERT INTO mode_tokens (id, name, hash, created_by, created, last_used)
                VALUES ($id, $name, $hash, $by, $created, NULL);
                """;
            insert.Parameters.AddWithValue("$id", token.Id);
            insert.Parameters.AddWithValue("$name", token.Name);
            insert.Parameters.AddWithValue("$hash", Convert.ToHexStringLower(Hash(secret)));
            insert.Parameters.AddWithValue("$by", token.CreatedBy);
            insert.Parameters.AddWithValue("$created", token.Created.ToString("O", CultureInfo.InvariantCulture));
            return insert.ExecuteNonQuery() == 1;
        });
        return made ? new NewModeToken(token, secret) : null;
    }

    /// <summary>Deletes the token and answers what it was; null when there is none of that id. A request with it is refused from the next one on.</summary>
    public ModeToken? Revoke(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM mode_tokens WHERE id = $id RETURNING id, name, created_by, created, last_used;";
            command.Parameters.AddWithValue("$id", id);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        });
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
            command.CommandText = "SELECT id, name, created_by, created, last_used, hash FROM mode_tokens;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                stored.Clear();
                bool parsed = Convert.FromHexString(reader.GetString(5), stored, out _, out int written) == System.Buffers.OperationStatus.Done && written == HashBytes;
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
            command.CommandText = "UPDATE mode_tokens SET last_used = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$id", found.Id);
            return command.ExecuteNonQuery();
        });

        // Revoked between the read and the stamp: refused.
        return stamped == 1 ? found with { LastUsed = now } : null;
    }

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    private static ModeToken Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
}
