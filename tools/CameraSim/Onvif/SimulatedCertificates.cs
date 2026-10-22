using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// The two self-signed certificates of the HTTPS camera, made when the simulator starts and never
/// written anywhere, and which of them it presents. Switching from one to the other is a camera
/// whose certificate changed. Test-only: they protect nothing.
/// </summary>
public sealed class SimulatedCertificates : IDisposable
{
    /// <summary>The subject both certificates carry.</summary>
    public const string Subject = "CN=CameraSim HTTPS camera, O=CameraSim";

    private readonly X509Certificate2[] _certificates;
    private int _presented;

    public SimulatedCertificates(int presented)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(presented);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(presented, 1);
        _certificates = [Make(), Make()];
        _presented = presented;
    }

    /// <summary>The certificate the camera presents now.</summary>
    public X509Certificate2 Presented => _certificates[Volatile.Read(ref _presented)];

    /// <summary>The SHA-256 fingerprint of <see cref="Presented"/>, in upper-case hexadecimal.</summary>
    public string PresentedSha256 => Convert.ToHexString(SHA256.HashData(Presented.RawData));

    /// <summary>Presents the first (0) or the second (1) certificate from the next connection on.</summary>
    public void Choose(int which)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(which);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(which, 1);
        Volatile.Write(ref _presented, which);
    }

    public void Dispose()
    {
        foreach (X509Certificate2 certificate in _certificates)
        {
            certificate.Dispose();
        }
    }

    /// <summary>A self-signed ECDSA certificate for the names the camera is reached by, with its key.</summary>
    private static X509Certificate2 Make()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("camera");
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 made = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(1));

        // Through PKCS#12, so that the key is one TLS can use on every platform.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), password: null);
    }
}
