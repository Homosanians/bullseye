using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Security;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The certificate the box serves HTTPS with when it is reached directly (decision D16). Either the
/// user's own (PEM files, which is also how a certificate from ACME DNS-01 run elsewhere gets in),
/// or one made here: self-signed ECDSA P-256, for the box's host names and addresses, valid for
/// <see cref="Validity"/> and replaced at a start when fewer than <see cref="RenewWithin"/> remain.
/// A browser warns about a self-signed certificate until the user trusts it, and a replaced one
/// has to be trusted again; the install page says how.
/// <para>
/// The certificate is read once, at start. A self-made one is also made again at a start when it
/// lacks a name now in <see cref="ControlOptions.Hostnames"/> or an address in
/// <see cref="ControlOptions.CertificateAddresses"/> (the browser then has to trust it again). Files the user replaces, and a self-made certificate
/// that runs out while the box keeps running, take a restart: the box logs the end date at every
/// start, and warns when the user's certificate is near it.
/// </para>
/// <para>
/// The self-made certificate is <see cref="FileName"/> in the key directory, a PKCS#12 store
/// without a password, written like every key file (<see cref="KeyFile.CreateOnce(string, Func{byte[]})"/>
/// to make it, <see cref="KeyFile.ReplaceWhenStale(string, Func{byte[], bool}, Func{byte[]})"/> to
/// renew it): under the <c>.lock</c> beside it, owner-only off Windows. A file that cannot be read
/// stops the start and is left as it is.
/// </para>
/// </summary>
public static class TlsSetup
{
    public const string FileName = "tls.pfx";

    /// <summary>825 days: the longest a TLS server certificate may be valid on Apple's systems.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromDays(825);

    public static readonly TimeSpan RenewWithin = TimeSpan.FromDays(30);

    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    public static bool NeedsRenewal(X509Certificate2 certificate, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.NotAfter.ToUniversalTime() - now.UtcDateTime < RenewWithin;
    }

    /// <summary>
    /// The certificate to serve, with its private key: the user's when <see cref="ControlOptions.TlsCertificateFile"/>
    /// is set, otherwise the self-made one, made or renewed first when needed. The caller disposes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The user's files or the self-made file cannot be used. The message names the variables or the file, and nothing the files hold.</exception>
    /// <exception cref="IOException">The lock beside the self-made file stayed taken, or the key directory cannot be written to.</exception>
    public static X509Certificate2 LoadOrCreate(ControlOptions options, TimeProvider time, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(hostNames);
        ArgumentNullException.ThrowIfNull(addresses);
        if (options.TlsCertificateFile is { } certificateFile)
        {
            return LoadOwn(certificateFile, options.TlsKeyFile);
        }

        string path = Path.GetFullPath(Path.Combine(options.Keys, FileName));
        DateTimeOffset now = time.GetUtcNow();
        // What the operator asked for must be in the certificate; the machine's own name and
        // addresses (in a container, new at every re-creation) are added but never make it stale.
        string[] required = [.. options.Hostnames];
        IPAddress[] requiredAddresses = [.. options.CertificateAddresses];
        string[] names = [.. hostNames, .. required];
        IPAddress[] literals = [.. addresses, .. requiredAddresses];
        try
        {
            KeyFile.CreateOnce(path, () => Create(now, names, literals));
            X509Certificate2 existing = X509CertificateLoader.LoadPkcs12FromFile(path, password: null);
            if (!NeedsRenewal(existing, now) && Covers(existing, required, requiredAddresses))
            {
                return existing;
            }

            existing.Dispose();
            KeyFile.ReplaceWhenStale(path, current => IsStale(current, now, required, requiredAddresses), () => Create(now, names, literals));
            return X509CertificateLoader.LoadPkcs12FromFile(path, password: null);
        }
        catch (CryptographicException error)
        {
            throw new InvalidOperationException($"The HTTPS certificate {path} cannot be read. It is left as it is: remove it to have a new one made at the next start, or set BULLSEYE_TLS_CERT to a certificate of your own.", error);
        }
    }

    /// <summary>
    /// The certificates after the first in <see cref="ControlOptions.TlsCertificateFile"/>: the chain
    /// a browser needs between the box's certificate and a root it trusts (a <c>fullchain.pem</c>).
    /// Empty for the self-made certificate. The caller disposes them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file cannot be read as PEM certificates.</exception>
    public static X509Certificate2Collection LoadChain(ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var chain = new X509Certificate2Collection();
        if (options.TlsCertificateFile is not { } certificateFile)
        {
            return chain;
        }

        var all = new X509Certificate2Collection();
        try
        {
            all.ImportFromPemFile(certificateFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            foreach (X509Certificate2 certificate in all)
            {
                certificate.Dispose();
            }

            throw Unusable(certificateFile, options.TlsKeyFile, error);
        }

        for (int index = 0; index < all.Count; index++)
        {
            if (index == 0)
            {
                all[index].Dispose();
            }
            else
            {
                chain.Add(all[index]);
            }
        }

        return chain;
    }

    private static X509Certificate2 LoadOwn(string certificateFile, string? keyFile)
    {
        try
        {
            using X509Certificate2 pem = X509Certificate2.CreateFromPemFile(certificateFile, keyFile);
            if (!pem.HasPrivateKey)
            {
                throw new CryptographicException("The certificate has no private key.");
            }

            // Through PKCS#12 and back: a key read straight from PEM is ephemeral, and TLS on Windows cannot use one.
            byte[] store = pem.Export(X509ContentType.Pkcs12);
            try
            {
                return X509CertificateLoader.LoadPkcs12(store, password: null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(store);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            throw Unusable(certificateFile, keyFile, error);
        }
    }

    private static InvalidOperationException Unusable(string certificateFile, string? keyFile, Exception cause) => new(
        keyFile is null
            ? $"The certificate named by BULLSEYE_TLS_CERT ({certificateFile}) cannot be used: it must be a readable PEM file with the certificate first and its private key in it, or set BULLSEYE_TLS_KEY to the key's file."
            : $"The certificate named by BULLSEYE_TLS_CERT ({certificateFile}) and BULLSEYE_TLS_KEY ({keyFile}) cannot be used: both must be readable PEM files, the certificate first in the one and its private key in the other.",
        cause);

    private static bool IsStale(byte[] store, DateTimeOffset now, IReadOnlyCollection<string> names, IReadOnlyCollection<IPAddress> addresses)
    {
        // Only the dates and names are looked at; an ephemeral key leaves nothing behind in a key store.
        using X509Certificate2 current = X509CertificateLoader.LoadPkcs12(store, password: null, X509KeyStorageFlags.EphemeralKeySet);
        return NeedsRenewal(current, now) || !Covers(current, names, addresses);
    }

    /// <summary>True when the certificate names every one of <paramref name="names"/> and <paramref name="addresses"/>.</summary>
    private static bool Covers(X509Certificate2 certificate, IReadOnlyCollection<string> names, IReadOnlyCollection<IPAddress> addresses)
    {
        if (names.Count == 0 && addresses.Count == 0)
        {
            return true;
        }

        X509SubjectAlternativeNameExtension? san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san is null)
        {
            return false;
        }

        var dns = new HashSet<string>(san.EnumerateDnsNames(), StringComparer.OrdinalIgnoreCase);
        var ips = new HashSet<IPAddress>(san.EnumerateIPAddresses());
        return names.All(dns.Contains) && addresses.All(ips.Contains);
    }

    /// <summary>A new certificate as the bytes of a PKCS#12 store. They hold the private key; <see cref="KeyFile"/> wipes them.</summary>
    private static byte[] Create(DateTimeOffset now, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Bullseye", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (string name in hostNames.Append("localhost").Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            names.AddDnsName(name);
        }

        foreach (IPAddress address in addresses.Append(IPAddress.Loopback).Distinct())
        {
            names.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthentication)], critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

        // A day back, for a client whose clock is a little behind; the whole span stays within the limit.
        DateTimeOffset notBefore = now.AddDays(-1);
        using X509Certificate2 certificate = request.CreateSelfSigned(notBefore, notBefore.Add(Validity));
        return certificate.Export(X509ContentType.Pkcs12);
    }
}
