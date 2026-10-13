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
/// </para>
/// </summary>
public static class SharedIdentity
{
    public static X509Certificate2 LoadOrCreate(string path, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            byte[] made = Create(time.GetUtcNow());
            try
            {
                KeyFile.Create(full, made);
            }
            finally
            {
                // It holds the private key. What is used is the file, loaded below: another process may have made it first.
                CryptographicOperations.ZeroMemory(made);
            }
        }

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

    private static byte[] Create(DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=bullseye-interprocess", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
        return certificate.Export(X509ContentType.Pkcs12);
    }
}
