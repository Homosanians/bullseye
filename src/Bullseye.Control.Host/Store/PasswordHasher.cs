using System.Globalization;
using System.Security.Cryptography;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Password hashes: PBKDF2 with HMAC-SHA256, a random 16-byte salt for every hash and a 32-byte
/// key, stored as one text, <c>pbkdf2-sha256$iterations$salt$key</c>, with the salt and the key in
/// base64. The text says how it was made, so the cost can be raised in a later release without
/// making the stored hashes useless: an old one still verifies, <see cref="NeedsRehash"/> says it
/// is below the cost wanted now, and the account store hashes the password again at the next
/// sign-in that succeeds.
/// <para>
/// A password has <see cref="MinPasswordLength"/> to <see cref="MaxPasswordLength"/> characters
/// (UTF-16 code units, what <see cref="string.Length"/> counts); no kind of character is asked
/// for. The minimum is checked where an account is made (<see cref="AccountRules"/>), not here.
/// The maximum is checked here: a longer password is not hashed, and never verifies, at the cost
/// of an ordinary verification.
/// </para>
/// <para>
/// Nothing here writes a password or a hash into an exception message.
/// </para>
/// </summary>
public static class PasswordHasher
{
    /// <summary>The cost of a hash made by this release.</summary>
    public const int Iterations = 600_000;

    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 256;

    private const string Scheme = "pbkdf2-sha256";
    private const int SaltLength = 16;
    private const int MaxSaltLength = 64;
    private const int KeyLength = 32;

    // A stored text that asks for more than this is not a hash of ours, and is not worth minutes of processor time.
    private const int MaxIterations = 10_000_000;

    /// <exception cref="ArgumentException">The password is longer than <see cref="MaxPasswordLength"/>.</exception>
    public static string Hash(string password) => Hash(password, Iterations);

    /// <summary>A hash at another cost: for the tests, which cannot afford the real one hundreds of times.</summary>
    internal static string Hash(string password, int iterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(iterations, MaxIterations);
        if (password.Length > MaxPasswordLength)
        {
            throw new ArgumentException($"A password has at most {MaxPasswordLength} characters.", nameof(password));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        return string.Create(CultureInfo.InvariantCulture, $"{Scheme}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}");
    }

    /// <summary>
    /// True when <paramref name="hash"/> is a hash of <paramref name="password"/>. Never throws,
    /// whatever is stored. The keys are compared in constant time.
    /// </summary>
    public static bool Verify(string password, string? hash)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (!TryRead(hash, out int iterations, out byte[] salt, out byte[] expected))
        {
            return false;
        }

        // A password too long to be anyone's is still paid for like any other, and then refused.
        bool tooLong = password.Length > MaxPasswordLength;
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(tooLong ? string.Empty : password, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        bool same = CryptographicOperations.FixedTimeEquals(actual, expected);
        CryptographicOperations.ZeroMemory(actual);
        return same && !tooLong;
    }

    /// <summary>True when <paramref name="hash"/> is a hash of ours made at a lower cost than <paramref name="iterations"/>.</summary>
    internal static bool NeedsRehash(string? hash, int iterations) =>
        TryRead(hash, out int stored, out _, out _) && stored < iterations;

    private static bool TryRead(string? hash, out int iterations, out byte[] salt, out byte[] key)
    {
        iterations = 0;
        salt = [];
        key = [];
        string[] parts = (hash ?? string.Empty).Split('$');
        if (parts.Length != 4
            || parts[0] != Scheme
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            || iterations is < 1 or > MaxIterations)
        {
            return false;
        }

        byte[] saltBuffer = new byte[MaxSaltLength];
        byte[] keyBuffer = new byte[KeyLength];
        if (!Convert.TryFromBase64String(parts[2], saltBuffer, out int saltLength)
            || saltLength < SaltLength
            || !Convert.TryFromBase64String(parts[3], keyBuffer, out int keyLength)
            || keyLength != KeyLength)
        {
            return false;
        }

        salt = saltBuffer[..saltLength];
        key = keyBuffer;
        return true;
    }
}
