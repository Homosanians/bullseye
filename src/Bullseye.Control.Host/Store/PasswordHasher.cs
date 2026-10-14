using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Password hashes: PBKDF2 with HMAC-SHA256, a random 16-byte salt for every hash and a 32-byte
/// key, stored as one text, <c>pbkdf2-sha256$iterations$salt$key</c>, with the salt and the key in
/// base64. The text says how it was made, so the cost can be raised in a later release without
/// making the stored hashes useless: an old one still verifies, <see cref="NeedsRehash"/> says it
/// is below the cost wanted now, and the account store hashes the password again at the next
/// sign-in that succeeds.
/// <para>
/// A password is brought to Unicode normalisation form KC before anything else
/// (<see cref="TryPrepare"/>), so that the same password typed on a keyboard that sends an
/// accented letter as one character and on one that sends it as two is the same password. That
/// form is part of the stored format: changing it would strand every stored hash of such a password.
/// </para>
/// <para>
/// A password has <see cref="MinPasswordLength"/> to <see cref="MaxPasswordLength"/> characters in
/// that form (UTF-16 code units, what <see cref="string.Length"/> counts); no kind of character is
/// asked for. The minimum is checked where an account is made (<see cref="AccountRules"/>), not
/// here. The maximum is checked here, and so is that the text is well-formed UTF-16 (no half of a
/// surrogate pair on its own): a password that is neither is not hashed, and never verifies, at
/// the cost of an ordinary verification.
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

    // Normalising can shorten a text (a letter and its accents become one character), never to a
    // quarter. A text longer than this is too long whatever it normalises to, and is not normalised.
    private const int MaxRawLength = MaxPasswordLength * 4;

    private const string Scheme = "pbkdf2-sha256";
    private const int SaltLength = 16;
    private const int MaxSaltLength = 64;
    private const int KeyLength = 32;

    // A stored text that asks for more than this is not a hash of ours, and is not worth minutes of processor time.
    private const int MaxIterations = 10_000_000;

    /// <exception cref="ArgumentException">The password is longer than <see cref="MaxPasswordLength"/> or is not well-formed text.</exception>
    /// <exception cref="InvalidOperationException">This process does not normalise text (invariant globalization, no ICU).</exception>
    public static string Hash(string password) => Hash(password, Iterations);

    /// <summary>A hash at another cost: for the tests, which cannot afford the real one hundreds of times.</summary>
    internal static string Hash(string password, int iterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(iterations, MaxIterations);

        // A hash made where text is not normalised would be of another text than everywhere else: make none.
        AccountRules.RequireNormalisation();
        if (!TryPrepare(password, out string prepared))
        {
            throw new ArgumentException($"A password has at most {MaxPasswordLength} characters and is well-formed text.", nameof(password));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(prepared, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        return string.Create(CultureInfo.InvariantCulture, $"{Scheme}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}");
    }

    /// <summary>
    /// True when <paramref name="hash"/> is a hash of <paramref name="password"/>. Never throws,
    /// whatever is stored and whatever is typed. The keys are compared in constant time.
    /// </summary>
    public static bool Verify(string password, string? hash) => Verify(password, hash, out _);

    /// <summary>The same, and says how many iterations were run: those the stored text asks for, or none when it is not a hash of ours.</summary>
    internal static bool Verify(string password, string? hash, out int iterationsRun)
    {
        ArgumentNullException.ThrowIfNull(password);
        iterationsRun = 0;
        if (!TryRead(hash, out int iterations, out byte[] salt, out byte[] expected))
        {
            return false;
        }

        // A password that cannot be anyone's (too long, not well-formed) is still paid for like any other, and then refused.
        bool usable = TryPrepare(password, out string prepared);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(usable ? prepared : string.Empty, salt, iterations, HashAlgorithmName.SHA256, KeyLength);
        iterationsRun = iterations;
        bool same = CryptographicOperations.FixedTimeEquals(actual, expected);
        CryptographicOperations.ZeroMemory(actual);
        return same && usable;
    }

    /// <summary>
    /// The form of a password that is hashed: normalisation form KC. False, with an empty text, when
    /// the password is not well-formed UTF-16 or is longer than <see cref="MaxPasswordLength"/> in
    /// that form. Never throws.
    /// </summary>
    internal static bool TryPrepare(string? password, out string prepared)
    {
        prepared = string.Empty;
        if (password is null || password.Length > MaxRawLength || !AccountRules.IsWellFormed(password))
        {
            return false;
        }

        try
        {
            string normalized = password.Normalize(NormalizationForm.FormKC);
            if (normalized.Length > MaxPasswordLength)
            {
                return false;
            }

            prepared = normalized;
            return true;
        }
        catch (ArgumentException)
        {
            // Normalize refuses a few code points the surrogate check lets by; such a text is nobody's password.
            return false;
        }
    }

    /// <summary>True when the text is a hash this release can verify against.</summary>
    internal static bool IsReadable(string? hash) => TryRead(hash, out _, out _, out _);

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
