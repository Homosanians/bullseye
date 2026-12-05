using System.Text;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class MailServerStoreTests
{
    private const string Marker = "marker-store-pw-3b9a-do-not-leak";

    private static MailServerStore Store(ControlHostFixture host) => host.Services.GetRequiredService<MailServerStore>();

    [Fact]
    public async Task There_is_no_mail_server_until_one_is_saved_and_deleting_it_says_whether_it_was_there()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MailServerStore store = Store(host);
        Assert.Null(store.Read());
        Assert.Null(store.Password());
        Assert.False(store.Delete());

        MailServerSettings saved = store.Save("mail.example.org", 465, MailSecurity.Tls, "robot", "bullseye@example.org", new PasswordChange.Set(Marker));

        Assert.Equal(new MailServerSettings("mail.example.org", 465, MailSecurity.Tls, "robot", "bullseye@example.org", true), saved);
        Assert.Equal(saved, store.Read());
        Assert.Equal(Marker, store.Password());
        Assert.True(store.Delete());
        Assert.Null(store.Read());
        Assert.Null(store.Password());
    }

    [Fact]
    public async Task The_password_is_sealed_in_the_database_and_not_in_any_text_the_settings_print()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MailServerSettings saved = Store(host).Save("mail.example.org", 587, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Set(Marker));

        Assert.DoesNotContain(Marker, saved.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, new PasswordChange.Set(Marker).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, await ControlHostFiles.AllTextAfterStopAsync(host), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_password_that_is_kept_stays_cleared_goes_and_set_replaces()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MailServerStore store = Store(host);
        store.Save("mail.example.org", 587, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Set(Marker));

        MailServerSettings kept = store.Save("other.example.org", 25, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Keep());
        Assert.True(kept.PasswordSet);
        Assert.Equal("other.example.org", kept.Host);
        Assert.Equal(Marker, store.Password());

        Assert.True(store.Save("other.example.org", 25, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Set("a-new-one")).PasswordSet);
        Assert.Equal("a-new-one", store.Password());

        Assert.False(store.Save("other.example.org", 25, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Clear()).PasswordSet);
        Assert.Null(store.Password());

        // An empty password is no password.
        store.Save("other.example.org", 25, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Set(string.Empty));
        Assert.False(store.Read()!.PasswordSet);
    }

    [Fact]
    public async Task A_password_that_was_sealed_for_something_else_does_not_open_as_the_mail_password()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MailServerStore store = Store(host);
        store.Save("mail.example.org", 587, MailSecurity.StartTls, "robot", "bullseye@example.org", new PasswordChange.Set(Marker));
        var camera = host.Services.GetRequiredService<Bullseye.Security.SecretBox>();

        // The camera box has another purpose, so what it seals is not what the mail box opens (and the reverse).
        byte[] foreign = camera.Seal(Encoding.UTF8.GetBytes("x"), Encoding.UTF8.GetBytes("mail-server"));
        using var connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using var update = connection.CreateCommand();
        update.CommandText = "UPDATE mail_server SET secret = $secret;";
        update.Parameters.AddWithValue("$secret", foreign);
        update.ExecuteNonQuery();

        Assert.Throws<Bullseye.Security.SecretBoxException>(store.Password);
    }

    [Fact]
    public async Task A_port_out_of_range_or_an_empty_host_is_refused_by_the_store_too()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MailServerStore store = Store(host);

        Assert.ThrowsAny<ArgumentException>(() => store.Save("mail.example.org", 0, MailSecurity.Tls, "u", "a@example.org", new PasswordChange.Keep()));
        Assert.ThrowsAny<ArgumentException>(() => store.Save("mail.example.org", 65536, MailSecurity.Tls, "u", "a@example.org", new PasswordChange.Keep()));
        Assert.ThrowsAny<ArgumentException>(() => store.Save(string.Empty, 25, MailSecurity.Tls, "u", "a@example.org", new PasswordChange.Keep()));
        Assert.Null(store.Read());
    }
}

/// <summary>Reads every file under the host's data directory as one text: what a thief of the disk would see.</summary>
internal static class ControlHostFiles
{
    /// <summary>
    /// Stops the host first, then reads. The stop writes what still waits (the audit writer's queue, which only the host's clock moves
    /// on), and while the host runs, any write to a database locks part of its <c>-shm</c> file against readers. The databases stay open
    /// until the fixture is disposed, so their write-ahead logs are read too.
    /// </summary>
    public static async Task<string> AllTextAfterStopAsync(ControlHostFixture host)
    {
        await host.StopAsync().WaitAsync(TimeSpan.FromMinutes(2));
        var all = new StringBuilder();
        foreach (string path in Directory.EnumerateFiles(host.DataDirectory, "*", SearchOption.AllDirectories).Where(path => !path.EndsWith(".lock", StringComparison.Ordinal)))
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var copy = new MemoryStream();
            file.CopyTo(copy);
            all.Append(Encoding.Latin1.GetString(copy.ToArray()));
        }

        return all.ToString();
    }
}
