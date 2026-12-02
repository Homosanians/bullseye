using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Security;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The server's own certificate authority, made once (a local CA for now, a proxy later, owner,
/// 2026-10-28). A phone trusts only a CA certificate the user installs, never a self-signed
/// server certificate, so the box issues its HTTPS certificate from this CA and the user installs
/// the CA on the phone (Settings › Network). Name constraints, marked critical, limit it to the
/// private and local addresses and names in <see cref="PermittedNetworks"/> and
/// <see cref="PermittedDomains"/>: a stolen key cannot pass for any public site.
/// <para>
/// It is <see cref="FileName"/> in the key directory, a PKCS#12 store without a password, written
/// once like every key file (<see cref="KeyFile.CreateOnce(string, Func{byte[]})"/>, owner-only off
/// Windows), valid for 10 years and never renewed by itself: a new CA means installing it again on
/// every phone. A file that cannot be read stops the start and is left as it is.
/// </para>
/// </summary>
public static class LocalAuthority
{
    public const string FileName = "local-ca.pfx";

    /// <summary>The start of the CA's common name; a short random id follows, so two servers' CAs differ.</summary>
    public const string NamePrefix = "Bullseye local CA";

    /// <summary>The object id of the name constraints extension (RFC 5280, 4.2.1.10).</summary>
    public const string NameConstraintsOid = "2.5.29.30";

    /// <summary>The DNS names the CA may issue for, each with the names under it.</summary>
    public static readonly IReadOnlyList<string> PermittedDomains = ["local", "lan", "home.arpa", "internal", "localhost"];

    /// <summary>The private, loopback and link-local networks the CA may issue for.</summary>
    public static readonly IReadOnlyList<(IPAddress Network, int PrefixLength)> PermittedNetworks =
    [
        (IPAddress.Parse("10.0.0.0"), 8),
        (IPAddress.Parse("172.16.0.0"), 12),
        (IPAddress.Parse("192.168.0.0"), 16),
        (IPAddress.Parse("127.0.0.0"), 8),
        (IPAddress.Parse("169.254.0.0"), 16),
        (IPAddress.Parse("fc00::"), 7),
        (IPAddress.Parse("fe80::"), 10),
        (IPAddress.IPv6Loopback, 128),
    ];

    /// <summary>How long before the CA's end the start warns: a new CA means installing it on every phone again.</summary>
    public static readonly TimeSpan WarnWithin = TimeSpan.FromDays(365);

    /// <summary>The SHA-256 fingerprint as phones and the Network page show it: upper-case pairs joined by colons.</summary>
    public static string Fingerprint(X509Certificate2 authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        return string.Join(':', authority.GetCertHashString(HashAlgorithmName.SHA256).Chunk(2).Select(pair => new string(pair)));
    }

    /// <summary>The CA's file in <paramref name="keys"/>, the key directory.</summary>
    public static string PathIn(string keys) => Path.GetFullPath(Path.Combine(keys, FileName));

    /// <summary>True when the constraints let the CA issue for <paramref name="name"/>: one of <see cref="PermittedDomains"/> or a name under one.</summary>
    public static bool Permits(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.TrimEnd('.');
        return PermittedDomains.Any(domain =>
            trimmed.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True when <paramref name="address"/> is in one of <see cref="PermittedNetworks"/>.</summary>
    public static bool Permits(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        byte[] bytes = address.GetAddressBytes();
        return PermittedNetworks.Any(permitted => permitted.Network.AddressFamily == address.AddressFamily && InNetwork(bytes, permitted.Network.GetAddressBytes(), permitted.PrefixLength));
    }

    /// <summary>
    /// The CA with its private key, made first when there is none. The key is ephemeral: it signs
    /// and is gone when the caller disposes the certificate.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file cannot be read, or the CA has run out. The message names the file.</exception>
    /// <exception cref="IOException">The lock beside the file stayed taken, or the key directory cannot be written to.</exception>
    public static X509Certificate2 LoadOrCreate(string keys, DateTimeOffset now)
    {
        string path = PathIn(keys);
        X509Certificate2 authority;
        try
        {
            KeyFile.CreateOnce(path, () => Create(now));
            authority = X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException error)
        {
            throw new InvalidOperationException($"The local certificate authority {path} cannot be read. It is left as it is: restore it from a backup, or remove it to have a new one made at the next start (every phone then has to install the new one), or set BULLSEYE_TLS_CERT to a certificate of your own.", error);
        }

        if (authority.NotAfter.ToUniversalTime() <= now.UtcDateTime.AddDays(1))
        {
            authority.Dispose();
            throw new InvalidOperationException($"The local certificate authority {path} has run out. Remove it to have a new one made at the next start, and install the new one on every phone.");
        }

        return authority;
    }

    /// <summary>The CA's certificate, without its key, when the key directory holds one; null otherwise.</summary>
    /// <exception cref="InvalidOperationException">The file is there and cannot be read.</exception>
    public static X509Certificate2? LoadPublic(string keys)
    {
        string path = PathIn(keys);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using X509Certificate2 stored = X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.EphemeralKeySet);
            return X509CertificateLoader.LoadCertificate(stored.RawData);
        }
        catch (CryptographicException error)
        {
            throw new InvalidOperationException($"The local certificate authority {path} cannot be read. It is left as it is.", error);
        }
    }

    /// <summary>True when <paramref name="authority"/> issued <paramref name="certificate"/>: the issuer is its name and the authority key id its key id.</summary>
    public static bool Issued(X509Certificate2 authority, X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.IssuerName.RawData.AsSpan().SequenceEqual(authority.SubjectName.RawData))
        {
            return false;
        }

        X509SubjectKeyIdentifierExtension? own = authority.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault();
        X509AuthorityKeyIdentifierExtension? named = certificate.Extensions.OfType<X509AuthorityKeyIdentifierExtension>().FirstOrDefault();
        return own is not null && named?.KeyIdentifier is { } keyId && keyId.Span.SequenceEqual(own.SubjectKeyIdentifierBytes.Span);
    }

    /// <summary>The name constraints extension: the permitted DNS names and networks, nothing excluded, critical.</summary>
    public static X509Extension NameConstraints()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            // permittedSubtrees [0] GeneralSubtrees; each GeneralSubtree is a SEQUENCE holding a GeneralName.
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                foreach (string domain in PermittedDomains)
                {
                    using (writer.PushSequence())
                    {
                        writer.WriteCharacterString(UniversalTagNumber.IA5String, domain, new Asn1Tag(TagClass.ContextSpecific, 2));
                    }
                }

                foreach ((IPAddress network, int prefixLength) in PermittedNetworks)
                {
                    byte[] address = network.GetAddressBytes();
                    using (writer.PushSequence())
                    {
                        writer.WriteOctetString([.. address, .. Mask(address.Length, prefixLength)], new Asn1Tag(TagClass.ContextSpecific, 7));
                    }
                }
            }
        }

        return new X509Extension(NameConstraintsOid, writer.Encode(), critical: true);
    }

    /// <summary>A new CA as the bytes of a PKCS#12 store. They hold the private key; <see cref="KeyFile"/> wipes them.</summary>
    private static byte[] Create(DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var name = new X500DistinguishedNameBuilder();
        name.AddCommonName($"{NamePrefix} {id}");
        var request = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: true, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        request.CertificateExtensions.Add(NameConstraints());

        // A day back, like the server certificate, so that one issued at once lies within it.
        DateTimeOffset notBefore = now.AddDays(-1);
        using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notBefore.AddYears(10));
        return certificate.Export(X509ContentType.Pkcs12);
    }

    private static byte[] Mask(int length, int prefixLength)
    {
        byte[] mask = new byte[length];
        for (int bit = 0; bit < prefixLength; bit++)
        {
            mask[bit / 8] |= (byte)(0x80 >> (bit % 8));
        }

        return mask;
    }

    private static bool InNetwork(byte[] address, byte[] network, int prefixLength)
    {
        byte[] mask = Mask(network.Length, prefixLength);
        for (int index = 0; index < network.Length; index++)
        {
            if ((address[index] & mask[index]) != (network[index] & mask[index]))
            {
                return false;
            }
        }

        return true;
    }
}
