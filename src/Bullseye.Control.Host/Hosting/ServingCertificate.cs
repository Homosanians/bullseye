using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The HTTPS certificate the process serves, with the chain it sends after it, loaded once at
/// start (<see cref="TlsSetup"/>). A singleton the container disposes: on Windows disposing is
/// what removes the private key's file from the user's key store again.
/// </summary>
public sealed class ServingCertificate : IDisposable
{
    private ServingCertificate(X509Certificate2 certificate, X509Certificate2Collection chain, bool supplied, X509Certificate2? authority, TlsSetupNotes notes)
    {
        Certificate = certificate;
        Chain = chain;
        Supplied = supplied;
        Authority = authority;
        Notes = notes;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>The certificates sent after <see cref="Certificate"/>; empty for a self-made one.</summary>
    public X509Certificate2Collection Chain { get; }

    /// <summary>True when the user supplied it (<c>BULLSEYE_TLS_CERT</c>), false when the box made it.</summary>
    public bool Supplied { get; }

    /// <summary>The local CA that issued a self-made <see cref="Certificate"/>, without its key: what a phone installs. Null for the user's own.</summary>
    public X509Certificate2? Authority { get; }

    /// <summary>What loading the certificate did that the start logs.</summary>
    public TlsSetupNotes Notes { get; }

    /// <summary>
    /// The user's certificate, or the self-made one for the names in <see cref="ControlOptions.Hostnames"/>,
    /// the machine's own name and its IPv4 addresses (in a container: the container's), as far as
    /// the local CA may issue for them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The certificate files cannot be used.</exception>
    public static ServingCertificate Load(ControlOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        string machine = Dns.GetHostName();
        string[] names = [.. options.Hostnames, .. HostNames.IsName(machine) ? new[] { machine.ToLowerInvariant() } : []];
        X509Certificate2 certificate = TlsSetup.LoadOrCreate(options, time, names, LocalAddresses(), out TlsSetupNotes notes);
        X509Certificate2? authority = null;
        try
        {
            bool supplied = options.TlsCertificateFile is not null;
            authority = supplied ? null : LocalAuthority.LoadPublic(options.Keys);
            return new ServingCertificate(certificate, TlsSetup.LoadChain(options), supplied, authority, notes);
        }
        catch
        {
            certificate.Dispose();
            authority?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Certificate.Dispose();
        Authority?.Dispose();
        foreach (X509Certificate2 link in Chain)
        {
            link.Dispose();
        }
    }

    private static IPAddress[] LocalAddresses()
    {
        try
        {
            return
            [
                .. NetworkInterface.GetAllNetworkInterfaces()
                    .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                    .Select(address => address.Address)
                    .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
                    .Distinct(),
            ];
        }
        catch (NetworkInformationException)
        {
            // Without the list the certificate still names localhost and 127.0.0.1; the browser warns either way.
            return [];
        }
    }
}
