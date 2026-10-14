using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class TlsSetupTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);

    private ControlOptions Options => new() { DataDirectory = _directory.Path };

    private string MadeFile => Path.Combine(Options.Keys, TlsSetup.FileName);

    public void Dispose() => _directory.Dispose();

    private X509Certificate2 Load(ControlOptions? options = null) =>
        TlsSetup.LoadOrCreate(options ?? Options, _time, ["nvr.lan"], [IPAddress.Parse("192.0.2.5")]);

    private static string[] Names(X509Certificate2 certificate)
    {
        X509SubjectAlternativeNameExtension names = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        return [.. names.EnumerateDnsNames(), .. names.EnumerateIPAddresses().Select(address => address.ToString())];
    }

    /// <summary>A certificate of the user's own, written as PEM files: the certificate, then the chain, and the key apart.</summary>
    private (string Certificate, string Key, X509Certificate2 Own) WriteOwn(string name, bool withChain = false, bool keyInCertificateFile = false)
    {
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 issuer = new CertificateRequest("CN=Example Intermediate", issuerKey, HashAlgorithmName.SHA256).CreateSelfSigned(Now.AddDays(-10), Now.AddDays(400));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        X509Certificate2 own = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256).CreateSelfSigned(Now, Now.AddDays(90));
        string certificateFile = Path.Combine(_directory.Path, name + ".crt");
        string keyFile = Path.Combine(_directory.Path, name + ".key");
        string text = own.ExportCertificatePem() + "\n" + (withChain ? issuer.ExportCertificatePem() + "\n" : string.Empty);
        File.WriteAllText(certificateFile, keyInCertificateFile ? text + key.ExportPkcs8PrivateKeyPem() + "\n" : text);
        File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());
        return (certificateFile, keyFile, own);
    }

    [Fact]
    public void A_certificate_is_made_once_for_the_boxs_names_and_addresses_and_read_back_the_same()
    {
        using X509Certificate2 first = Load();
        using X509Certificate2 second = Load();

        Assert.True(first.HasPrivateKey);
        Assert.Equal(first.Thumbprint, second.Thumbprint);
        Assert.Equal(["nvr.lan", "localhost", "192.0.2.5", "127.0.0.1"], Names(first));
        Assert.True(first.NotAfter.ToUniversalTime() > Now.AddDays(700).UtcDateTime);
        Assert.Contains(first.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>(), usage => usage.Value == "1.3.6.1.5.5.7.3.1");
        Assert.False(first.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
        Assert.IsAssignableFrom<ECDsa>(first.GetECDsaPublicKey());
        Assert.Equal([MadeFile, MadeFile + ".lock"], Directory.GetFiles(Options.Keys).Order(StringComparer.Ordinal));
    }

    /// <summary>825 days from the first to the last day, the most Apple's systems accept for a TLS server certificate.</summary>
    [Fact]
    public void The_certificate_is_valid_for_825_days_starting_a_day_back()
    {
        using X509Certificate2 made = Load();

        Assert.Equal(Now.AddDays(-1).UtcDateTime, made.NotBefore.ToUniversalTime());
        Assert.Equal(TimeSpan.FromDays(825), made.NotAfter - made.NotBefore);
    }

    [Fact]
    public void On_unix_only_the_owner_may_read_the_certificate_and_its_key()
    {
        using X509Certificate2 made = Load();
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(MadeFile));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Options.Keys));
    }

    [Fact]
    public void A_certificate_that_is_about_to_expire_is_replaced_by_a_new_one()
    {
        using X509Certificate2 first = Load();

        _time.Advance(TimeSpan.FromDays(800));
        using X509Certificate2 renewed = Load();

        Assert.NotEqual(first.Thumbprint, renewed.Thumbprint);
        Assert.False(TlsSetup.NeedsRenewal(renewed, _time.GetUtcNow()));
        using X509Certificate2 afterwards = Load();
        Assert.Equal(renewed.Thumbprint, afterwards.Thumbprint);
        Assert.Equal([MadeFile, MadeFile + ".lock"], Directory.GetFiles(Options.Keys).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_certificate_with_more_than_thirty_days_left_is_kept()
    {
        using X509Certificate2 first = Load();

        _time.Advance(TimeSpan.FromDays(790));
        using X509Certificate2 later = Load();

        Assert.Equal(first.Thumbprint, later.Thumbprint);
        Assert.True(TlsSetup.NeedsRenewal(later, _time.GetUtcNow().AddDays(5)));
    }

    [Fact]
    public void A_name_listed_after_the_certificate_was_made_makes_it_again_and_the_machines_own_names_do_not()
    {
        using X509Certificate2 first = Load();
        using X509Certificate2 sameListed = TlsSetup.LoadOrCreate(Options, _time, ["another-container-name"], [IPAddress.Parse("198.51.100.99")]);
        using X509Certificate2 listed = Load(Options with { Hostnames = ["nvr.example.com"] });
        using X509Certificate2 again = Load(Options with { Hostnames = ["NVR.example.com"] });

        Assert.Equal(first.Thumbprint, sameListed.Thumbprint);
        Assert.NotEqual(first.Thumbprint, listed.Thumbprint);
        Assert.Contains("nvr.example.com", Names(listed));
        Assert.Contains("nvr.lan", Names(listed));
        Assert.Equal(listed.Thumbprint, again.Thumbprint);
    }

    [Fact]
    public void An_address_listed_for_the_certificate_is_put_in_it_and_a_missing_one_makes_it_again()
    {
        using X509Certificate2 first = Load();
        using X509Certificate2 withAddress = Load(Options with { CertificateAddresses = [IPAddress.Parse("198.51.100.5"), IPAddress.Parse("2001:db8::5")] });
        using X509Certificate2 again = Load(Options with { CertificateAddresses = [IPAddress.Parse("198.51.100.5")] });

        Assert.NotEqual(first.Thumbprint, withAddress.Thumbprint);
        Assert.Contains("198.51.100.5", Names(withAddress));
        Assert.Contains("2001:db8::5", Names(withAddress));
        Assert.Equal(withAddress.Thumbprint, again.Thumbprint);
        Assert.Equal([MadeFile, MadeFile + ".lock"], Directory.GetFiles(Options.Keys).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_made_certificate_file_that_cannot_be_read_stops_the_start_and_is_left_as_it_is()
    {
        Directory.CreateDirectory(Options.Keys);
        File.WriteAllBytes(MadeFile, [1, 2, 3, 4]);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Load());

        Assert.Contains(MadeFile, refused.Message, StringComparison.Ordinal);
        Assert.Contains("remove it", refused.Message, StringComparison.Ordinal);
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(MadeFile));
    }

    [Fact]
    public void A_certificate_the_user_supplies_is_used_as_it_is()
    {
        (string certificateFile, string keyFile, X509Certificate2 own) = WriteOwn("my.example");
        using (own)
        {
            using X509Certificate2 loaded = Load(Options with { TlsCertificateFile = certificateFile, TlsKeyFile = keyFile });

            Assert.Equal(own.Thumbprint, loaded.Thumbprint);
            Assert.True(loaded.HasPrivateKey);
            Assert.False(File.Exists(MadeFile));
        }
    }

    [Fact]
    public void The_users_key_may_be_in_the_certificate_file_and_the_chain_after_the_certificate_is_sent_too()
    {
        (string certificateFile, _, X509Certificate2 own) = WriteOwn("chained.example", withChain: true, keyInCertificateFile: true);
        using (own)
        {
            ControlOptions options = Options with { TlsCertificateFile = certificateFile };
            using X509Certificate2 loaded = Load(options);
            X509Certificate2Collection chain = TlsSetup.LoadChain(options);
            try
            {
                Assert.Equal(own.Thumbprint, loaded.Thumbprint);
                Assert.True(loaded.HasPrivateKey);
                Assert.Equal("CN=Example Intermediate", Assert.Single(chain).Subject);
                Assert.Empty(TlsSetup.LoadChain(Options));
            }
            finally
            {
                foreach (X509Certificate2 link in chain)
                {
                    link.Dispose();
                }
            }
        }
    }

    [Fact]
    public void A_certificate_file_that_cannot_be_used_stops_the_start_with_a_message_that_names_the_variable()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Load(Options with { TlsCertificateFile = Path.Combine(_directory.Path, "missing.crt"), TlsKeyFile = Path.Combine(_directory.Path, "missing.key") }));

        Assert.Contains("BULLSEYE_TLS_CERT", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_that_belongs_to_another_certificate_or_a_certificate_without_a_key_is_refused_and_the_message_shows_no_key()
    {
        (string certificateFile, _, X509Certificate2 own) = WriteOwn("one.example");
        (_, string otherKey, X509Certificate2 other) = WriteOwn("two.example");
        using (own)
        using (other)
        {
            InvalidOperationException mismatched = Assert.Throws<InvalidOperationException>(() => Load(Options with { TlsCertificateFile = certificateFile, TlsKeyFile = otherKey }));
            InvalidOperationException keyless = Assert.Throws<InvalidOperationException>(() => Load(Options with { TlsCertificateFile = certificateFile }));

            string keyText = File.ReadAllText(otherKey);
            string body = keyText.Split('\n')[1];
            Assert.Contains("BULLSEYE_TLS_KEY", mismatched.Message, StringComparison.Ordinal);
            Assert.Contains("BULLSEYE_TLS_KEY", keyless.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(body, mismatched.Message + keyless.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_bad_certificate_stops_the_host_before_it_listens_and_is_logged()
    {
        var logs = new CapturedLogs();
        ControlOptions options = ControlHostFixture.OptionsFor(_directory.Path, withAdmin: false) with
        {
            Listen = true,
            BindAddress = IPAddress.Loopback,
            HttpPort = 0,
            HttpsPort = 0,
            TlsCertificateFile = Path.Combine(_directory.Path, "missing.crt"),
        };

        ControlStartException refused = Assert.Throws<ControlStartException>(() => ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, _time, logs)));

        Assert.Contains("BULLSEYE_TLS_CERT", refused.Message, StringComparison.Ordinal);
        Assert.Contains(logs.Lines, line => line.Level == LogLevel.Critical && line.Message.Contains("BULLSEYE_TLS_CERT", StringComparison.Ordinal));
    }
}
