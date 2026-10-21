using System.Diagnostics.Metrics;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Adoption;

/// <summary>What a certificate presented over HTTPS is, for the camera it came from.</summary>
public enum CertificateVerdict
{
    /// <summary>It may be used.</summary>
    Accepted,

    /// <summary>The box does not trust it, and no pin stands for it: a user may trust it on first use, where the setting allows.</summary>
    Untrusted,

    /// <summary>The camera has a pinned certificate, and this is another one.</summary>
    Changed,
}

/// <summary>
/// Which certificates a camera's HTTPS connection accepts. A pure rule:
/// <list type="bullet">
/// <item>A camera with a pinned certificate accepts exactly that certificate and no other, even one the
/// box would otherwise trust; under trust on first use a pinned certificate needs nothing else (a
/// self-signed one has no chain and names no host).</item>
/// <item>Under <see cref="CameraTlsTrust.RequireTrusted"/> the certificate must be one the box trusts
/// already (a chain to a trusted root, for the camera's name), and a pin, if there is one, must
/// match as well: a pin never loosens the setting. A camera switched to it with a self-signed
/// certificate stops being reached until it has a trusted one or the setting is switched back.</item>
/// <item>Without a pin, a certificate the box trusts is accepted and any other is
/// <see cref="CertificateVerdict.Untrusted"/>.</item>
/// </list>
/// There is no way to accept any certificate: that would hand the camera's login to anyone on the network.
/// </summary>
public static class CertificatePolicy
{
    public static CertificateVerdict Judge(CameraTlsTrust trust, string? pinned, string presented, bool trustedByBox)
    {
        ArgumentNullException.ThrowIfNull(presented);
        if (pinned is not null)
        {
            if (!string.Equals(pinned, presented, StringComparison.OrdinalIgnoreCase))
            {
                return CertificateVerdict.Changed;
            }

            return trust == CameraTlsTrust.RequireTrusted && !trustedByBox ? CertificateVerdict.Untrusted : CertificateVerdict.Accepted;
        }

        return trustedByBox ? CertificateVerdict.Accepted : CertificateVerdict.Untrusted;
    }
}

/// <summary>A certificate the box saw and refused, and when.</summary>
public sealed record SeenCertificate(CameraCertificate Certificate, CertificateVerdict Verdict, DateTimeOffset At);

/// <summary>
/// The certificate decisions of every HTTPS connection to a camera's ONVIF service, adopted or being
/// added: <see cref="Judge"/> runs in the TLS handshake of each one (the product's connector,
/// <see cref="CameraNetwork.Handler"/>), so no ONVIF call can be made to a camera without its pin,
/// whoever makes it. Keyed by the device service's host and port.
/// <para>
/// A certificate the box refuses is remembered as seen, for the wizard to show (by the found camera's
/// id) and for a camera's panel (stored on the camera, which raises <c>camera-certificate-changed</c>).
/// A user trusts what the box saw: the fingerprint a request carries only says which one was shown,
/// and nothing is trusted when it is not the one the box saw. Only fingerprints are logged; a
/// certificate holds nothing secret, and the camera's key never reaches the box.
/// </para>
/// </summary>
public sealed class CameraCertificates(CameraStore cameras, SettingsStore settings, TimeProvider time, ILogger logger, Meter meter)
{
    /// <summary>How long a certificate seen, or trusted for a camera being added, is kept: as long as a found camera is.</summary>
    public static readonly TimeSpan Kept = DiscoveryCache.Kept;

    /// <summary>The most remembered at once, of each kind.</summary>
    public const int MaxEntries = 512;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SeenCertificate> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (CameraCertificate Certificate, DateTimeOffset At)> _trusted = new(StringComparer.OrdinalIgnoreCase);

    private readonly Counter<long> _refusals = meter.CreateCounter<long>(
        "bullseye.control.camera_tls.refusals",
        "{handshake}",
        "HTTPS handshakes with a camera refused for its certificate, by camera (empty for a camera being added).");

    /// <summary>
    /// The TLS handshake's decision on <paramref name="certificate"/> from <paramref name="deviceService"/>.
    /// Null certificate (TLS that failed before one came) is refused and remembers nothing.
    /// </summary>
    public bool Judge(Uri deviceService, X509Certificate? certificate, SslPolicyErrors errors)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        if (certificate is null)
        {
            return false;
        }

        CameraCertificate presented = CameraCertificate.Of(certificate);
        CameraRecord? camera = Adopted(deviceService);
        CameraTlsTrust trust = camera is null ? settings.ResolveGlobal().Settings.TlsTrust : settings.Resolve(camera.Id).Settings.TlsTrust;
        string? pinned = camera is null ? TrustedForNew(deviceService)?.Sha256 : camera.Certificate?.Sha256;
        CertificateVerdict verdict = CertificatePolicy.Judge(trust, pinned, presented.Sha256, errors == SslPolicyErrors.None);
        if (verdict == CertificateVerdict.Accepted)
        {
            if (camera?.OfferedCertificate is not null && camera.Certificate?.Sha256 == presented.Sha256 && cameras.SetOfferedCertificate(camera.Id, null))
            {
                ControlLog.CameraCertificateBack(logger, camera.Id, presented.Sha256);
            }

            return true;
        }

        _refusals.Add(1, new KeyValuePair<string, object?>("camera", camera?.Id ?? string.Empty));
        Remember(deviceService, new SeenCertificate(presented, verdict, time.GetUtcNow()));
        if (camera is null)
        {
            ControlLog.NewCameraCertificateUntrusted(logger, presented.Sha256, trust);
        }
        else if (cameras.SetOfferedCertificate(camera.Id, presented))
        {
            // Said once per certificate presented, not at every connection.
            if (camera.Certificate is { } was)
            {
                ControlLog.CameraCertificateChanged(logger, camera.Id, presented.Sha256, was.Sha256);
            }
            else
            {
                ControlLog.CameraCertificateUntrusted(logger, camera.Id, presented.Sha256, trust);
            }
        }

        return false;
    }

    /// <summary>The certificate <paramref name="deviceService"/> last presented and the box refused, if that was at <paramref name="since"/> or later.</summary>
    public SeenCertificate? Seen(Uri deviceService, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        lock (_gate)
        {
            return _seen.TryGetValue(Key(deviceService), out SeenCertificate? seen) && seen.At >= since && time.GetUtcNow() - seen.At <= Kept ? seen : null;
        }
    }

    /// <summary>The certificate a user trusted for a camera being added at <paramref name="deviceService"/>, or null.</summary>
    public CameraCertificate? TrustedForNew(Uri deviceService)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        lock (_gate)
        {
            return _trusted.TryGetValue(Key(deviceService), out (CameraCertificate Certificate, DateTimeOffset At) trusted) && time.GetUtcNow() - trusted.At <= Kept ? trusted.Certificate : null;
        }
    }

    /// <summary>
    /// Trusts, for a camera being added at <paramref name="deviceService"/>, the certificate the box saw
    /// it present, when that is the one with the fingerprint <paramref name="shown"/>. From then on its
    /// ONVIF connections accept exactly that certificate; adopting the camera keeps it.
    /// </summary>
    public CertificateTrustOutcome TrustForNew(Uri deviceService, string? shown)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        if (settings.ResolveGlobal().Settings.TlsTrust == CameraTlsTrust.RequireTrusted)
        {
            return new CertificateTrustOutcome(CertificateTrustResult.TrustRequired, null);
        }

        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            if (!_seen.TryGetValue(Key(deviceService), out SeenCertificate? seen) || now - seen.At > Kept)
            {
                return new CertificateTrustOutcome(CertificateTrustResult.NothingOffered, null);
            }

            if (!string.Equals(CameraCertificate.NormalFingerprint(shown), seen.Certificate.Sha256, StringComparison.Ordinal))
            {
                return new CertificateTrustOutcome(CertificateTrustResult.NotTheOneShown, seen.Certificate);
            }

            Prune(_trusted, now, entry => entry.At);
            if (_trusted.Count >= MaxEntries)
            {
                _trusted.Remove(_trusted.MinBy(pair => pair.Value.At).Key);
            }

            _trusted[Key(deviceService)] = (seen.Certificate, now);
            _seen.Remove(Key(deviceService));
            return new CertificateTrustOutcome(CertificateTrustResult.Trusted, seen.Certificate);
        }
    }

    /// <summary>
    /// Trusts the certificate an adopted camera presented instead of its trusted one, as the box saw it,
    /// when that is the one with the fingerprint <paramref name="shown"/>.
    /// </summary>
    public CertificateTrustOutcome TrustForCamera(string cameraId, string? shown)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        if (cameras.Find(cameraId) is null)
        {
            return new CertificateTrustOutcome(CertificateTrustResult.NoSuchCamera, null);
        }

        if (settings.Resolve(cameraId).Settings.TlsTrust == CameraTlsTrust.RequireTrusted)
        {
            return new CertificateTrustOutcome(CertificateTrustResult.TrustRequired, null);
        }

        return cameras.TrustOfferedCertificate(cameraId, shown ?? string.Empty);
    }

    /// <summary>Forgets what was trusted for a camera being added, once it is adopted with it or the adoption ends.</summary>
    public void ForgetNew(Uri deviceService)
    {
        ArgumentNullException.ThrowIfNull(deviceService);
        lock (_gate)
        {
            _trusted.Remove(Key(deviceService));
        }
    }

    private CameraRecord? Adopted(Uri deviceService) =>
        cameras.List().FirstOrDefault(camera => DeviceServices.SameCamera(camera.DeviceService, deviceService));

    private void Remember(Uri deviceService, SeenCertificate seen)
    {
        lock (_gate)
        {
            Prune(_seen, seen.At, entry => entry.At);
            if (!_seen.ContainsKey(Key(deviceService)) && _seen.Count >= MaxEntries)
            {
                _seen.Remove(_seen.MinBy(pair => pair.Value.At).Key);
            }

            _seen[Key(deviceService)] = seen;
        }
    }

    private static void Prune<T>(Dictionary<string, T> entries, DateTimeOffset now, Func<T, DateTimeOffset> at)
    {
        foreach (string old in entries.Where(pair => now - at(pair.Value) > Kept).Select(pair => pair.Key).ToList())
        {
            entries.Remove(old);
        }
    }

    /// <summary>One camera, by host and port: the path does not matter (<see cref="DeviceServices.SameCamera"/>).</summary>
    private static string Key(Uri deviceService) => $"{deviceService.Host}:{deviceService.Port}";
}
