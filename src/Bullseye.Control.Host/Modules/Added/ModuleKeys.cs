using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>What is known of a module's key, which is stored as a hash alone.</summary>
/// <param name="MakerId">The administrator who made it, and with whom it goes.</param>
/// <param name="FirstUsed">When it was first used; null while it never was.</param>
/// <param name="EndedWhy">One of <see cref="ModuleKeys"/>'s reasons; null while it has not ended.</param>
public sealed record ModuleKeyFacts(string MakerId, string MakerName, DateTimeOffset MadeAt, DateTimeOffset? FirstUsed, string? EndedWhy);

/// <summary>
/// The keys of the added modules, in the rows of <c>added_modules</c>: one each, SHA-256 alone (<see cref="Tokens.TokenKey"/>). A key has no
/// expiry, but one that no one has used within a day of being made has gone astray, and stops.
/// </summary>
public static class ModuleKeys
{
    public const string MakerDeleted = "maker_deleted";
    public const string MakerDemoted = "maker_demoted";
    public const string Unused = "unused";

    private static readonly TimeSpan ToBeUsedWithin = TimeSpan.FromHours(24);

    /// <summary>A hash as it is stored.</summary>
    internal static string Stored(byte[] hash) => Convert.ToHexStringLower(hash);

    /// <summary>True for a key whose day has passed without a use, whether or not that was written down yet.</summary>
    internal static bool IsAstray(DateTimeOffset madeAt, DateTimeOffset? firstUsed, DateTimeOffset now) => firstUsed is null && now - madeAt >= ToBeUsedWithin;

    /// <summary>The number of the module whose key has this hash, ended or not. Every stored hash is compared, each in constant time.</summary>
    internal static long? NumberOf(SqliteConnection connection, byte[] hash)
    {
        Span<byte> stored = stackalloc byte[SHA256.HashSizeInBytes];
        long? number = null;
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT number, key_hash FROM added_modules WHERE key_hash IS NOT NULL;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            stored.Clear();
            bool parsed = Convert.FromHexString(reader.GetString(1), stored, out _, out int written) == System.Buffers.OperationStatus.Done && written == stored.Length;
            if (CryptographicOperations.FixedTimeEquals(stored, hash) && parsed)
            {
                number = reader.GetInt64(0);
            }
        }

        return number;
    }
}
