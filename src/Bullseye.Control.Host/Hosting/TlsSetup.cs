using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Security;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The certificate the box serves HTTPS with when it is reached directly (decision D16). Either the
/// user's own (PEM files, which is also how a certificate from ACME DNS-01 run elsewhere gets in),
/// or one made here: ECDSA P-256, issued by the server's own CA (<see cref="LocalAuthority"/>) for
/// the box's host names and addresses, valid for <see cref="Validity"/> and replaced at a start
/// when fewer than <see cref="RenewWithin"/> remain. A device that has the CA installed trusts
/// every certificate it issues, a replaced one too; the docs say how to install it.
/// <para>
/// The CA may issue only for private addresses and local names. A name or address outside them
/// is left out of the certificate (a listed one is reported in <see cref="TlsSetupNotes.LeftOut"/>):
/// one such name would make phones refuse the whole certificate. A certificate in
/// <see cref="FileName"/> that the CA did not issue (a self-signed one from before the CA) is
/// replaced by one it did.
/// </para>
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
    public static X509Certificate2 LoadOrCreate(ControlOptions options, TimeProvider time, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses) =>
        LoadOrCreate(options, time, hostNames, addresses, out _);

    /// <inheritdoc cref="LoadOrCreate(ControlOptions, TimeProvider, IEnumerable{string}, IEnumerable{IPAddress})"/>
    /// <param name="notes">What this call did that the start logs: a certificate the CA did not issue replaced, listed names left out.</param>
    public static X509Certificate2 LoadOrCreate(ControlOptions options, TimeProvider time, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses, out TlsSetupNotes notes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(hostNames);
        ArgumentNullException.ThrowIfNull(addresses);
        if (options.TlsCertificateFile is { } certificateFile)
        {
            notes = TlsSetupNotes.None;
            return LoadOwn(certificateFile, options.TlsKeyFile);
        }

        string path = Path.GetFullPath(Path.Combine(options.Keys, FileName));
        DateTimeOffset now = time.GetUtcNow();
        using X509Certificate2 authority = LocalAuthority.LoadOrCreate(options.Keys, now);

        // What the operator asked for must be in the certificate, when the CA may issue for it; the
        // machine's own name and addresses (in a container, new at every re-creation) are added
        // when it may, but never make it stale.
        // An IPv4 address written as IPv6 (::ffff:192.168.1.5) is put in as the IPv4 address it is.
        IPAddress[] listedAddresses = [.. options.CertificateAddresses.Select(Plain)];
        string[] required = [.. options.Hostnames.Where(LocalAuthority.Permits)];
        IPAddress[] requiredAddresses = [.. listedAddresses.Where(LocalAuthority.Permits)];
        string[] leftOut =
        [
            .. options.Hostnames.Where(name => !LocalAuthority.Permits(name)),
            .. listedAddresses.Where(address => !LocalAuthority.Permits(address)).Select(address => address.ToString()),
        ];
        string[] names = [.. hostNames.Where(LocalAuthority.Permits), .. required];
        IPAddress[] literals = [.. addresses.Select(Plain).Where(LocalAuthority.Permits), .. requiredAddresses];
        try
        {
            KeyFile.CreateOnce(path, () => Create(authority, now, names, literals));
            X509Certificate2 existing = X509CertificateLoader.LoadPkcs12FromFile(path, password: null);
            bool foreign = !LocalAuthority.Issued(authority, existing);
            if (!foreign && !NeedsRenewal(existing, now) && Covers(existing, required, requiredAddresses))
            {
                notes = new TlsSetupNotes(false, leftOut);
                return existing;
            }

            // Issued by an earlier local CA: that CA's file was lost or removed, and this is a new one.
            bool earlierAuthority = foreign && existing.Issuer.StartsWith("CN=" + LocalAuthority.NamePrefix, StringComparison.Ordinal);
            existing.Dispose();
            bool replaced = KeyFile.ReplaceWhenStale(path, current => IsStale(current, authority, now, required, requiredAddresses), () => Create(authority, now, names, literals));
            notes = new TlsSetupNotes(foreign && replaced && !earlierAuthority, leftOut, foreign && replaced && earlierAuthority);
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

    private static bool IsStale(byte[] store, X509Certificate2 authority, DateTimeOffset now, IReadOnlyCollection<string> names, IReadOnlyCollection<IPAddress> addresses)
    {
        // Only the issuer, dates and names are looked at; an ephemeral key leaves nothing behind in a key store.
        using X509Certificate2 current = X509CertificateLoader.LoadPkcs12(store, password: null, X509KeyStorageFlags.EphemeralKeySet);
        return !LocalAuthority.Issued(authority, current) || NeedsRenewal(current, now) || !Covers(current, names, addresses);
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
    private static byte[] Create(X509Certificate2 authority, DateTimeOffset now, IEnumerable<string> hostNames, IEnumerable<IPAddress> addresses)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        // No subject: the names are in the alternative names alone, marked critical (RFC 5280, 4.2.1.6), so
        // no client takes a common name for a host name and checks it against the CA's name constraints.
        var request = new CertificateRequest(new X500DistinguishedName(string.Empty), key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        foreach (string name in hostNames.Append("localhost").Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            names.AddDnsName(name);
        }

        foreach (IPAddress address in addresses.Append(IPAddress.Loopback).Distinct())
        {
            names.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(names.Build(critical: true));
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthentication)], critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        // A day back, for a client whose clock is a little behind; the whole span stays within the
        // limit, and within the CA's own span.
        DateTimeOffset notBefore = Later(now.AddDays(-1), new DateTimeOffset(authority.NotBefore));
        DateTimeOffset notAfter = Earlier(notBefore.Add(Validity), new DateTimeOffset(authority.NotAfter));
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
        using X509Certificate2 issued = request.Create(authority, notBefore, notAfter, serial);
        using X509Certificate2 certificate = issued.CopyWithPrivateKey(key);
        return certificate.Export(X509ContentType.Pkcs12);
    }

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static DateTimeOffset Later(DateTimeOffset one, DateTimeOffset other) => one > other ? one : other;

    private static DateTimeOffset Earlier(DateTimeOffset one, DateTimeOffset other) => one < other ? one : other;
}

/// <summary>What <see cref="TlsSetup.LoadOrCreate(ControlOptions, TimeProvider, IEnumerable{string}, IEnumerable{IPAddress}, out TlsSetupNotes)"/> did that the start logs.</summary>
/// <param name="ReplacedForeign">A certificate the local CA had not issued (a self-signed one from before it) was replaced by one it issued.</param>
/// <param name="LeftOut">The listed host names and certificate addresses the local CA may not issue for, left out of the certificate.</param>
/// <param name="AuthorityReplaced">The certificate was issued by an earlier local CA whose file is gone: a new CA was made, which every phone has to install.</param>
public sealed record TlsSetupNotes(bool ReplacedForeign, IReadOnlyList<string> LeftOut, bool AuthorityReplaced = false)
{
    public static readonly TlsSetupNotes None = new(false, []);
}
