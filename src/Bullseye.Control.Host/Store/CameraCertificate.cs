using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Bullseye.Control.Host.Store;

/// <summary>What became of a request to trust a certificate the box saw.</summary>
public enum CertificateTrustResult
{
    /// <summary>It is trusted now.</summary>
    Trusted,

    /// <summary>There is no such camera.</summary>
    NoSuchCamera,

    /// <summary>The box saw no certificate to trust: none was presented, or it was trusted already.</summary>
    NothingOffered,

    /// <summary>The box saw another certificate than the one the user was shown; nothing was trusted.</summary>
    NotTheOneShown,

    /// <summary>The camera's setting requires a certificate the box trusts already; a pin cannot stand in for one.</summary>
    TrustRequired,
}

/// <summary>The result, and the certificate it concerns: the one trusted, or the one the box saw instead of the one shown.</summary>
public sealed record CertificateTrustOutcome(CertificateTrustResult Result, CameraCertificate? Certificate);

/// <summary>
/// What the box keeps of a camera's HTTPS certificate: its SHA-256 fingerprint,
/// which is what a pin compares, and for the person who decides whether to trust it, its subject and
/// its validity dates. Nothing here is secret: a certificate is what the camera shows everyone who
/// connects, and its private key never leaves the camera.
/// </summary>
/// <param name="Sha256">The SHA-256 of the certificate's DER bytes, 64 upper-case hexadecimal digits.</param>
/// <param name="Subject">The subject as the camera wrote it, cleaned for display (<see cref="CleanSubject"/>).</param>
/// <param name="NotBefore">The first moment it is valid.</param>
/// <param name="NotAfter">The last moment it is valid.</param>
public sealed record CameraCertificate(string Sha256, string Subject, DateTimeOffset NotBefore, DateTimeOffset NotAfter)
{
    /// <summary>The longest subject kept; a camera writes what it likes there.</summary>
    public const int MaxSubjectLength = 256;

    /// <summary>The fingerprint in pairs joined by colons (<c>AB:CD:…</c>), as browsers show one.</summary>
    public string Grouped => string.Join(':', Enumerable.Range(0, Sha256.Length / 2).Select(pair => Sha256.Substring(pair * 2, 2)));

    /// <summary>What is kept of <paramref name="certificate"/>. Reads only public parts of it.</summary>
    public static CameraCertificate Of(X509Certificate certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        byte[] der = certificate.GetRawCertData();
        string sha256 = Convert.ToHexString(SHA256.HashData(der));
        using X509Certificate2 full = certificate as X509Certificate2 is { } given
            ? X509CertificateLoader.LoadCertificate(given.RawData)
            : X509CertificateLoader.LoadCertificate(der);
        return new CameraCertificate(
            sha256,
            CleanSubject(full.Subject),
            new DateTimeOffset(full.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(full.NotAfter.ToUniversalTime(), TimeSpan.Zero));
    }

    /// <summary>The fingerprint as kept here when <paramref name="text"/> is one (64 hexadecimal digits, colons between pairs allowed), else null.</summary>
    public static string? NormalFingerprint(string? text)
    {
        if (text is null)
        {
            return null;
        }

        string bare = text.Replace(":", string.Empty, StringComparison.Ordinal).Trim();
        return bare.Length == 64 && bare.All(Uri.IsHexDigit) ? bare.ToUpperInvariant() : null;
    }

    /// <summary>The subject without control and format characters, white space collapsed, at most <see cref="MaxSubjectLength"/> characters.</summary>
    public static string CleanSubject(string? subject)
    {
        var clean = new StringBuilder();
        foreach (char letter in subject ?? string.Empty)
        {
            if (char.IsWhiteSpace(letter))
            {
                if (clean.Length > 0 && clean[^1] != ' ')
                {
                    clean.Append(' ');
                }
            }
            else if (!char.IsControl(letter) && char.GetUnicodeCategory(letter) is not (UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned))
            {
                clean.Append(letter);
            }

            if (clean.Length > MaxSubjectLength)
            {
                break;
            }
        }

        string result = clean.ToString().Trim();
        return result.Length > MaxSubjectLength ? result[..MaxSubjectLength].TrimEnd() : result;
    }

    /// <summary>As stored in a column: a small JSON object.</summary>
    public string ToJson() => JsonSerializer.Serialize(new Stored(Sha256, Subject, NotBefore.ToUnixTimeMilliseconds(), NotAfter.ToUnixTimeMilliseconds()));

    /// <summary>The certificate a column holds, or null when it holds none or one that cannot be read.</summary>
    public static CameraCertificate? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            Stored? stored = JsonSerializer.Deserialize<Stored>(json);
            return stored is { Sha256: { } sha, Subject: { } subject } && NormalFingerprint(sha) is { } normal
                ? new CameraCertificate(normal, CleanSubject(subject), DateTimeOffset.FromUnixTimeMilliseconds(stored.NotBeforeMs), DateTimeOffset.FromUnixTimeMilliseconds(stored.NotAfterMs))
                : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record Stored(string? Sha256, string? Subject, long NotBeforeMs, long NotAfterMs);
}
