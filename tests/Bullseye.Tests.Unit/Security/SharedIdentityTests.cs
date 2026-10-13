using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Security;

public sealed class SharedIdentityTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void The_identity_is_made_once_and_both_processes_load_the_same_one()
    {
        string path = Path.Combine(_directory.Path, "interprocess.pfx");

        using X509Certificate2 media = SharedIdentity.LoadOrCreate(path, TimeProvider.System);
        using X509Certificate2 control = SharedIdentity.LoadOrCreate(path, TimeProvider.System);

        Assert.True(media.HasPrivateKey);
        Assert.True(SharedIdentity.IsSame(media, control));
    }

    [Fact]
    public void Another_identity_and_no_certificate_are_both_refused()
    {
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "a.pfx"), TimeProvider.System);
        using X509Certificate2 theirs = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "b.pfx"), TimeProvider.System);

        Assert.False(SharedIdentity.IsSame(ours, theirs));
        Assert.False(SharedIdentity.IsSame(ours, null));
    }

    [Fact]
    public void The_second_load_reads_the_file_and_does_not_write_it_again()
    {
        string path = Path.Combine(_directory.Path, "interprocess.pfx");
        using X509Certificate2 first = SharedIdentity.LoadOrCreate(path, TimeProvider.System);
        byte[] written = File.ReadAllBytes(path);

        using X509Certificate2 second = SharedIdentity.LoadOrCreate(path, TimeProvider.System);

        Assert.Equal(written, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFiles(_directory.Path));
    }

    [Fact]
    public void The_identity_is_an_ecdsa_p256_certificate_valid_from_the_day_before_for_ten_years()
    {
        using X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "interprocess.pfx"), new ManualTimeProvider(Now));
        using ECDsa? key = identity.GetECDsaPrivateKey();

        Assert.Equal(Now.AddDays(-1).UtcDateTime, identity.NotBefore.ToUniversalTime());
        Assert.Equal(Now.AddYears(10).UtcDateTime, identity.NotAfter.ToUniversalTime());
        Assert.Equal("CN=bullseye-interprocess", identity.Subject);
        Assert.Equal(identity.Subject, identity.Issuer);
        Assert.NotNull(key);
        Assert.Equal(256, key.KeySize);
    }

    [Fact]
    public void The_loaded_private_key_signs_what_the_certificate_verifies()
    {
        using X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "interprocess.pfx"), TimeProvider.System);
        using ECDsa? secret = identity.GetECDsaPrivateKey();
        using ECDsa? open = identity.GetECDsaPublicKey();
        byte[] message = [1, 2, 3];

        Assert.NotNull(secret);
        Assert.NotNull(open);
        Assert.True(open.VerifyData(message, secret.SignData(message, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256));
    }

    [Fact]
    public void A_certificate_with_the_same_name_and_dates_but_another_key_is_refused()
    {
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "a.pfx"), new ManualTimeProvider(Now));
        using X509Certificate2 forged = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "b.pfx"), new ManualTimeProvider(Now));

        Assert.Equal(ours.Subject, forged.Subject);
        Assert.Equal(ours.NotAfter, forged.NotAfter);
        Assert.False(SharedIdentity.IsSame(ours, forged));
    }

    [Fact]
    public void The_same_certificate_without_its_private_key_is_recognised()
    {
        // What the other end of a TLS connection presents is the certificate alone.
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "interprocess.pfx"), TimeProvider.System);
        using X509Certificate2 presented = X509CertificateLoader.LoadCertificate(ours.RawData);

        Assert.False(presented.HasPrivateKey);
        Assert.True(SharedIdentity.IsSame(ours, presented));
    }

    [Fact]
    public void Many_starts_at_once_agree_on_one_identity()
    {
        string path = Path.Combine(_directory.Path, "raced", "interprocess.pfx");
        var loaded = new X509Certificate2?[8];

        try
        {
            Parallel.For(0, loaded.Length, new ParallelOptions { MaxDegreeOfParallelism = loaded.Length }, i => loaded[i] = SharedIdentity.LoadOrCreate(path, TimeProvider.System));

            Assert.All(loaded, certificate => Assert.True(SharedIdentity.IsSame(loaded[0]!, certificate)));
            Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally
        {
            foreach (X509Certificate2? certificate in loaded)
            {
                certificate?.Dispose();
            }
        }
    }

    [Fact]
    public void A_file_that_is_not_an_identity_is_refused_and_left_alone()
    {
        string path = Path.Combine(_directory.Path, "interprocess.pfx");
        File.WriteAllBytes(path, [1, 2, 3]);

        Assert.ThrowsAny<CryptographicException>(() => SharedIdentity.LoadOrCreate(path, TimeProvider.System));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(path));
    }

    [Fact]
    public void On_unix_only_the_owner_may_read_the_identity()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string path = Path.Combine(_directory.Path, "owner.pfx");
        using X509Certificate2 identity = SharedIdentity.LoadOrCreate(path, TimeProvider.System);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
    }
}
