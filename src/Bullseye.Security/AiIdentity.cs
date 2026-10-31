using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Bullseye.Security;

/// <summary>
/// The AI host's own identity: a 32-byte key in <c>&lt;keys&gt;/ai-host.key</c>, made once, that the AI host
/// sends as a bearer token when it calls the media core's analysis feed. The media core accepts this token only on that
/// call and compares it with <see cref="IsAiHost"/>. With one user in the container the gain is least privilege against
/// mistakes, and a layout that moves cleanly to separate containers or machines.
/// </summary>
public sealed class AiIdentity
{
    /// <summary>The key's file name in the key directory.</summary>
    public const string FileName = "ai-host.key";

    private readonly byte[] _digest;

    private AiIdentity(string token)
    {
        Token = token;
        _digest = SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    /// <summary>The token to present: the key as text. Treat it as a secret; never log it.</summary>
    public string Token { get; }

    /// <summary>The identity in the key directory, made first when there is none.</summary>
    /// <exception cref="InvalidDataException">The key file does not hold 32 bytes.</exception>
    public static AiIdentity LoadOrCreate(string keyDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        byte[] key = KeyFile.LoadOrCreate(Path.Combine(keyDirectory, FileName));
        try
        {
            return new AiIdentity(Convert.ToBase64String(key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// The identity in the key directory as it is now, never made and never waited for: for a process that only checks the
    /// token (the media core), whose start must not hang on a lock or fail on the AI host's file. False with
    /// <paramref name="problem"/> null when there is no file yet (the AI host has not started once); false with the reason
    /// when the file is there and cannot be used.
    /// </summary>
    public static bool TryLoad(string keyDirectory, out AiIdentity? identity, out string? problem)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        identity = null;
        problem = null;
        string path = Path.Combine(keyDirectory, FileName);
        byte[] key;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            key = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = $"the AI host's key {path} cannot be read ({error.GetType().Name})";
            return false;
        }

        try
        {
            if (key.Length != KeyLength)
            {
                problem = $"the AI host's key {path} holds {key.Length} bytes, not {KeyLength}; remove it and the AI host makes a new one at its next start";
                return false;
            }

            identity = new AiIdentity(Convert.ToBase64String(key));
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>The length of the key in bytes.</summary>
    public const int KeyLength = 32;

    /// <summary>The AI host's own certificate with its private key, in its key directory (D21): what it presents over mutual TLS.</summary>
    public const string CertificateFileName = "ai-host.pfx";

    /// <summary>
    /// The public part of <see cref="CertificateFileName"/>, written beside it: the file the control host pins the AI host by. On one box
    /// the two share the key directory; a remote AI box's copy is put in the control host's key directory by hand, as its
    /// <c>interprocess.pfx</c> is put on the AI box. It holds no secret.
    /// </summary>
    public const string PinFileName = "ai-host.crt";

    /// <summary>
    /// The AI host's own certificate, made once (as the shared identity is, <see cref="KeyFile.CreateOnce(string, Func{byte[]})"/>), with
    /// its public part written to <see cref="PinFileName"/> when that is missing or another. The caller disposes it.
    /// </summary>
    public static X509Certificate2 LoadOrCreateCertificate(string keyDirectory, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(Path.Combine(keyDirectory, CertificateFileName));
        KeyFile.CreateOnce(full, () => SharedIdentity.SelfSigned("CN=bullseye-ai-host", time.GetUtcNow()));
        X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(full, password: null);
        try
        {
            string pin = Path.Combine(Path.GetDirectoryName(full)!, PinFileName);
            byte[] publicPart = certificate.Export(X509ContentType.Cert);
            if (!File.Exists(pin) || !File.ReadAllBytes(pin).AsSpan().SequenceEqual(publicPart))
            {
                string partial = pin + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllBytes(partial, publicPart);
                File.Move(partial, pin, overwrite: true);
            }

            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    /// <summary>The certificate the AI host must present, from <see cref="PinFileName"/>; null when there is no such file or it cannot be read.</summary>
    public static X509Certificate2? LoadPin(string keyDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        string path = Path.Combine(keyDirectory, PinFileName);
        try
        {
            return File.Exists(path) ? X509CertificateLoader.LoadCertificateFromFile(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when <paramref name="presentedToken"/> is this identity's token. Both sides are hashed first and the hashes
    /// compared in constant time, so neither the content nor the length of the token is learned from the time taken.
    /// </summary>
    public bool IsAiHost(string? presentedToken)
    {
        if (string.IsNullOrEmpty(presentedToken))
        {
            return false;
        }

        byte[] presented = SHA256.HashData(Encoding.UTF8.GetBytes(presentedToken));
        return CryptographicOperations.FixedTimeEquals(presented, _digest);
    }
}
