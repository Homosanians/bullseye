using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bullseye.Security;

/// <summary>
/// The one certificate, with its private key, that every Bullseye process on a box presents to
/// the others and accepts from them (decision D2). Holding the file is the proof of belonging:
/// each end compares the certificate it is shown with its own and accepts nothing else, so no
/// certificate authority and no host name is involved. Made on first start, valid for ten years.
/// <para>
/// The file is a PKCS#12 store without a password: what guards the private key is the file itself,
/// which on Unix only its owner may read and which on Windows has the access rules of its directory.
/// It is made the way a key file is (<see cref="KeyFile.CreateOnce(string, Func{byte[]})"/>), so
/// processes that start at once end up with one identity.
/// </para>
/// </summary>
public static class SharedIdentity
{
    /// <summary>The identity's file name in the key directory.</summary>
    public const string FileName = "interprocess.pfx";

    /// <summary>
    /// The identity in the file at <paramref name="path"/>, made first when there is no such file.
    /// <para>
    /// The certificate belongs to the caller, who disposes it: a host loads it once, keeps it for
    /// as long as it listens or calls, and disposes it when it shuts down. That matters on Windows,
    /// where loading puts the private key into the user's key store as a file of its own, which
    /// TLS there needs, and only disposing the certificate removes that file again; a process that
    /// is killed leaves it behind. On Linux the key is in memory only and disposing frees it.
    /// </para>
    /// </summary>
    public static X509Certificate2 LoadOrCreate(string path, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(path);
        KeyFile.CreateOnce(full, () => Create(time.GetUtcNow()));

        // The default key storage, not an ephemeral key: on Windows TLS cannot use an ephemeral one.
        return X509CertificateLoader.LoadPkcs12FromFile(full, password: null);
    }

    /// <summary>
    /// True when <paramref name="presented"/> is the very certificate this process holds. That the
    /// other end also holds its private key is for the TLS handshake to prove; this is the answer
    /// to give in the handshake's certificate check, and no proof of anything outside one.
    /// The validity dates are not looked at: the certificate is trusted for being this one.
    /// </summary>
    public static bool IsSame(X509Certificate2 own, X509Certificate? presented)
    {
        ArgumentNullException.ThrowIfNull(own);
        if (presented is null)
        {
            return false;
        }

        byte[] ours = own.GetCertHash(HashAlgorithmName.SHA256);
        byte[] theirs = presented.GetCertHash(HashAlgorithmName.SHA256);
        return CryptographicOperations.FixedTimeEquals(ours, theirs);
    }

    /// <summary>
    /// The bearer token that proves a caller holds the shared identity file: a keyed hash of the string
    /// <c>bullseye.ai.control</c> with the file's bytes as the key, in hex. Whoever can read the file can compute it, which is
    /// the same proof of belonging as the certificate itself, and it is never sent where the certificate is. The file is
    /// made first when it is not there, as <see cref="LoadOrCreate"/> does.
    /// </summary>
    public static string ControlToken(string path, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(path);
        KeyFile.CreateOnce(full, () => Create(time.GetUtcNow()));
        byte[] file = File.ReadAllBytes(full);
        try
        {
            return Convert.ToHexStringLower(HMACSHA256.HashData(file, "bullseye.ai.control"u8));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(file);
        }
    }

    /// <summary>A new identity as the bytes of a PKCS#12 store. They hold the private key; the caller wipes them.</summary>
    private static byte[] Create(DateTimeOffset now) => SelfSigned("CN=bullseye-interprocess", now);

    /// <summary>
    /// A self-signed certificate named <paramref name="subject"/>, for this machine's names, valid for ten years, as the bytes of a
    /// PKCS#12 store with its private key; the caller wipes them. The shared identity and the AI host's own (<see cref="AiIdentity"/>) are made so.
    /// </summary>
    internal static byte[] SelfSigned(string subject, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return certificate.Export(X509ContentType.Pkcs12);
    }
}
