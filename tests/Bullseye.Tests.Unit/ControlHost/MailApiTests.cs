using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class MailApiTests
{
    private const string PasswordMarker = "marker-api-pw-61e8-do-not-leak";
    private const string AdminAddress = "admin@example.org";

    /// <summary>A host whose sender reaches loopback (the product's rule refuses it) and trusts the fake server's certificate; signed in as the admin, who has an address.</summary>
    private static async Task<ControlHostFixture> HostAsync(Action<IServiceCollection>? more = null, bool realSender = true)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<MailTargets>();
            services.AddSingleton(new MailTargets(_ => true));
            if (realSender)
            {
                services.RemoveAll<IMailSender>();
                services.AddSingleton<IMailSender>(provider => new SmtpMailSender(
                    provider.GetRequiredService<MailServerStore>(),
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
                    provider.GetRequiredService<MailTargets>(),
                    FakeSmtpServer.TrustTestCertificate));
            }

            more?.Invoke(services);
        }, keepRealChannels: true);
        await UsersApiTests.SignInAdminAsync(host);
        var accounts = host.Services.GetRequiredService<AccountStore>();
        accounts.UpdateUser(accounts.ListUsers().Single(user => user.Role == Role.Admin).Id, new UserChange(Email: AdminAddress));
        return host;
    }

    private static object Settings(int port, string? password = null, string host = "127.0.0.1", string security = "starttls", string userName = "robot", string from = "bullseye@example.org") =>
        password is null
            ? new { host, port, security, userName, fromAddress = from }
            : new { host, port, security, userName, password, fromAddress = from };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PutAsync(HttpClient client, object body) =>
        await UsersApiTests.ReadAsync(await client.PutAsJsonAsync("api/v1/notifications/mail", body));

    private static async Task<JsonElement> GetAsync(HttpClient client) =>
        (await UsersApiTests.ReadAsync(await client.GetAsync("api/v1/notifications/mail"))).Body;

    private static string ErrorPaths(JsonElement problem) =>
        string.Join(',', problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()).Order(StringComparer.Ordinal));

    [Fact]
    public async Task The_mail_password_is_never_in_an_answer_a_log_line_or_the_database_file()
    {
        await using ControlHostFixture host = await HostAsync();
        var server = new FakeSmtpServer();
        server.Start();
        await using (server)
        {
            string answers = string.Empty;
            (HttpStatusCode saved, JsonElement put) = await PutAsync(host.Client, Settings(server.Port, PasswordMarker));
            Assert.Equal(HttpStatusCode.OK, saved);
            answers += put.GetRawText();
            JsonElement read = await GetAsync(host.Client);
            answers += read.GetRawText();
            using HttpResponseMessage test = await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email" });
            answers += await test.Content.ReadAsStringAsync();
            using HttpResponseMessage rules = await host.Client.GetAsync("api/v1/notifications/rules");
            answers += await rules.Content.ReadAsStringAsync();
            using HttpResponseMessage settings = await host.Client.GetAsync("api/v1/settings");
            answers += await settings.Content.ReadAsStringAsync();

            Assert.True(read.GetProperty("passwordSet").GetBoolean());
            Assert.False(read.TryGetProperty("password", out _));
            Assert.Equal([PasswordMarker], server.Passwords);

            // The login reached the server in the end, and nowhere else: not an answer, a log line of any level or category
            // (MailKit's included), nor a byte of any file under the data location (the write-ahead log among them).
            Assert.DoesNotContain(PasswordMarker, answers, StringComparison.Ordinal);
            Assert.DoesNotContain(PasswordMarker, host.Logs.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(PasswordMarker, await ControlHostFiles.AllTextAfterStopAsync(host), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_test_mail_goes_only_to_the_signed_in_admins_address()
    {
        await using ControlHostFixture host = await HostAsync();
        var server = new FakeSmtpServer();
        server.Start();
        await using (server)
        {
            await PutAsync(host.Client, Settings(server.Port, PasswordMarker));

            // The body cannot name an address: whatever it carries beyond the channel is not read.
            (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email", to = "someone-else@example.net", address = "x@example.net", email = "y@example.net" }));

            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(1, answer.GetProperty("sent").GetInt32());
            Assert.Equal([AdminAddress], server.Recipients);
            Assert.Contains("Subject: [Bullseye] Test notification", Assert.Single(server.Messages), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_test_mail_without_a_mail_server_is_refused_with_its_own_problem_and_a_user_without_an_address_is_told_so()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("urn:bullseye:problem:mail-not-configured", problem.GetProperty("type").GetString());

        host.Services.GetRequiredService<MailServerStore>().Save("192.0.2.25", 587, MailSecurity.StartTls, string.Empty, "bullseye@example.org", new PasswordChange.Clear());
        var accounts = host.Services.GetRequiredService<AccountStore>();
        accounts.UpdateUser(accounts.ListUsers().Single().Id, new UserChange(ClearEmail: true));
        (_, JsonElement none) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email" }));
        Assert.Equal("This user has no e-mail address.", none.GetProperty("problem").GetString());
        Assert.Equal(0, none.GetProperty("sent").GetInt32());
    }

    [Fact]
    public async Task A_failed_test_mail_says_why_in_fixed_words_only()
    {
        await using ControlHostFixture host = await HostAsync();
        var server = new FakeSmtpServer { AuthReply = "535 5.7.8 marker-reply-do-not-show" };
        server.Start();
        await using (server)
        {
            await PutAsync(host.Client, Settings(server.Port, "wrong"));

            (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "email" }));

            Assert.Equal(1, answer.GetProperty("failed").GetInt32());
            Assert.Equal("The mail server refused the user name or password.", answer.GetProperty("problem").GetString());
            Assert.DoesNotContain("marker-reply", answer.GetRawText() + host.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Nothing_is_set_until_the_admin_sets_it_and_deleting_puts_it_back()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement none = await GetAsync(host.Client);
        Assert.False(none.GetProperty("configured").GetBoolean());
        Assert.False(none.GetProperty("passwordSet").GetBoolean());

        (_, JsonElement saved) = await PutAsync(host.Client, Settings(25, "pw", host: "mail.example.org", security: "tls"));
        Assert.True(saved.GetProperty("configured").GetBoolean());
        Assert.Equal("mail.example.org", saved.GetProperty("host").GetString());
        Assert.Equal("tls", saved.GetProperty("security").GetString());
        Assert.Equal("robot", saved.GetProperty("userName").GetString());
        Assert.Equal("bullseye@example.org", saved.GetProperty("fromAddress").GetString());

        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/notifications/mail");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False((await GetAsync(host.Client)).GetProperty("configured").GetBoolean());
        using HttpResponseMessage again = await host.Client.DeleteAsync("api/v1/notifications/mail");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task A_password_kept_absent_or_null_stays_and_an_empty_one_is_cleared()
    {
        await using ControlHostFixture host = await HostAsync();
        var store = host.Services.GetRequiredService<MailServerStore>();
        await PutAsync(host.Client, Settings(587, PasswordMarker, host: "mail.example.org"));
        Assert.Equal(PasswordMarker, store.Password());

        // Absent.
        (_, JsonElement absent) = await PutAsync(host.Client, Settings(587, host: "mail.example.org", security: "tls"));
        Assert.True(absent.GetProperty("passwordSet").GetBoolean());
        Assert.Equal(PasswordMarker, store.Password());

        // Null.
        (_, JsonElement nulled) = await PutAsync(host.Client, new { host = "mail.example.org", port = 587, security = "starttls", userName = "robot", password = (string?)null, fromAddress = "bullseye@example.org" });
        Assert.True(nulled.GetProperty("passwordSet").GetBoolean());
        Assert.Equal(PasswordMarker, store.Password());

        // Empty.
        (_, JsonElement cleared) = await PutAsync(host.Client, Settings(587, string.Empty, host: "mail.example.org"));
        Assert.False(cleared.GetProperty("passwordSet").GetBoolean());
        Assert.Null(store.Password());
    }

    [Theory]
    [InlineData("other.example.org", 587, "robot")]
    [InlineData("mail.example.org", 465, "robot")]
    [InlineData("mail.example.org", 587, "someone-else")]
    public async Task A_new_server_port_or_user_name_needs_the_password_again(string newHost, int newPort, string newUser)
    {
        await using ControlHostFixture host = await HostAsync(realSender: false);
        var store = host.Services.GetRequiredService<MailServerStore>();
        await PutAsync(host.Client, Settings(587, PasswordMarker, host: "mail.example.org"));

        (HttpStatusCode status, JsonElement problem) = await PutAsync(host.Client, Settings(newPort, host: newHost, userName: newUser));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("password", ErrorPaths(problem));
        Assert.Equal("Enter the password again for the new server.", problem.GetProperty("errors")[0].GetProperty("message").GetString());
        Assert.Equal("mail.example.org", store.Read()!.Host);
        Assert.Equal(PasswordMarker, store.Password());

        // With the password sent again it is saved; a change of the address that sends mail, or of the security, needs no password.
        (HttpStatusCode again, _) = await PutAsync(host.Client, Settings(newPort, "typed-again", host: newHost, userName: newUser));
        Assert.Equal(HttpStatusCode.OK, again);
        (HttpStatusCode from, _) = await PutAsync(host.Client, Settings(newPort, host: newHost, userName: newUser, from: "other@example.org", security: "tls"));
        Assert.Equal(HttpStatusCode.OK, from);
        Assert.Equal("typed-again", store.Password());
    }

    [Fact]
    public async Task Settings_that_are_not_valid_are_refused_with_the_field_and_no_echo()
    {
        await using ControlHostFixture host = await HostAsync(realSender: false);

        foreach (string bad in new[] { "https://mail.example.org", "mail.example.org/path", "mail.example.org:587", "mail example", string.Empty, new string('a', 254) })
        {
            (HttpStatusCode status, JsonElement problem) = await PutAsync(host.Client, Settings(587, host: bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            Assert.Equal("host", ErrorPaths(problem));
            Assert.DoesNotContain("example", problem.GetRawText().Replace("mail.example.org", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }

        foreach (int port in new[] { 0, -1, 65536, 70000 })
        {
            (_, JsonElement problem) = await PutAsync(host.Client, Settings(port, host: "mail.example.org"));
            Assert.Equal("port", ErrorPaths(problem));
        }

        (_, JsonElement security) = await PutAsync(host.Client, Settings(587, host: "mail.example.org", security: "plain"));
        Assert.Equal("security", ErrorPaths(security));
        (_, JsonElement from) = await PutAsync(host.Client, Settings(587, host: "mail.example.org", from: "not an address"));
        Assert.Equal("fromAddress", ErrorPaths(from));
        (_, JsonElement named) = await PutAsync(host.Client, Settings(587, host: "mail.example.org", from: "Bullseye <bullseye@example.org>"));
        Assert.Equal("fromAddress", ErrorPaths(named));
        (_, JsonElement longName) = await PutAsync(host.Client, Settings(587, host: "mail.example.org", userName: new string('u', 255)));
        Assert.Equal("userName", ErrorPaths(longName));
        (_, JsonElement missing) = await PutAsync(host.Client, new { });
        Assert.Equal("fromAddress,host,port,security", ErrorPaths(missing));

        Assert.False((await GetAsync(host.Client)).GetProperty("configured").GetBoolean());
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("mail.localhost")]
    [InlineData("::1")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("0.0.0.0")]
    public async Task The_box_will_not_be_pointed_at_its_own_address_or_a_metadata_service(string address)
    {
        // The product's rule, not the test host's.
        await using ControlHostFixture host = await HostAsync(more: services => services.AddSingleton<MailTargets>(new MailTargets()), realSender: false);

        (HttpStatusCode status, JsonElement problem) = await PutAsync(host.Client, Settings(25, host: address));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("host", ErrorPaths(problem));
        Assert.False((await GetAsync(host.Client)).GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task A_name_that_resolves_to_the_boxs_own_address_is_not_connected_to()
    {
        var server = new FakeSmtpServer();
        server.Start();
        await using (server)
        {
            // "localhost" is refused by name when saved; a name that only resolves there is judged at the connect.
            var targets = new MailTargets();

            await Assert.ThrowsAsync<SocketException>(() => targets.ConnectAsync("127.0.0.1", server.Port, CancellationToken.None));
            await Assert.ThrowsAsync<SocketException>(() => targets.ConnectAsync("192.0.2.25", 0, CancellationToken.None));
            await Assert.ThrowsAsync<SocketException>(() => targets.ConnectAsync("192.0.2.25", 70000, CancellationToken.None));
            Assert.Empty(server.Commands);
        }
    }

    [Fact]
    public async Task Only_an_admin_may_read_set_or_remove_the_mail_server()
    {
        await using ControlHostFixture host = await HostAsync(realSender: false);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        using HttpResponseMessage read = await userf.GetAsync("api/v1/notifications/mail");
        using HttpResponseMessage put = await userf.PutAsJsonAsync("api/v1/notifications/mail", Settings(587, host: "mail.example.org"));
        using HttpResponseMessage delete = await userf.DeleteAsync("api/v1/notifications/mail");

        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.False(host.Services.GetRequiredService<IMailSender>().IsConfigured);
    }

    [Fact]
    public async Task Each_change_is_audited_without_the_values()
    {
        await using ControlHostFixture host = await HostAsync(more: services => services.AddHostedService<LogServices>(), realSender: false);

        await PutAsync(host.Client, Settings(587, PasswordMarker, host: "marker-host.example.org"));
        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/notifications/mail");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        StoredAudit[] changes = [.. rows.Where(row => row.Action == AuditActions.MailSettingsChanged)];
        Assert.Equal(2, changes.Length);
        Assert.Equal($"{ControlHostFixture.AdminUser} changed the mail server settings.", changes[0].Description);
        Assert.Equal($"{ControlHostFixture.AdminUser} removed the mail server settings.", changes[1].Description);
        Assert.DoesNotContain("marker-", string.Join('|', changes.Select(row => row.Description)), StringComparison.Ordinal);
    }

    private static async Task SetPublicUrlAsync(ControlHostFixture host)
    {
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, string> { ["network.public_url"] = "https://nvr.example.com" } });
        saved.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_invite_is_not_mailed_while_the_boxs_address_is_not_set_and_says_why()
    {
        var mail = new FakeMailSender();
        await using ControlHostFixture host = await HostAsync(more: services =>
        {
            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender>(mail);
        }, realSender: false);

        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new { name = "Ann", email = "ann@example.com", level = "liveOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });

        // The link is still made and answered, from the request; it is never put in a mail.
        JsonElement invite = made.GetProperty("invite");
        Assert.False(invite.GetProperty("emailed").GetBoolean());
        Assert.Equal("Set the server's address in Network to send invites by e-mail.", invite.GetProperty("emailNotice").GetString());
        Assert.Contains("/#/invite/", invite.GetProperty("link").GetString(), StringComparison.Ordinal);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task An_invite_is_mailed_when_a_mail_server_is_set_and_says_so()
    {
        var mail = new FakeMailSender();
        await using ControlHostFixture host = await HostAsync(more: services =>
        {
            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender>(mail);
        }, realSender: false);
        await SetPublicUrlAsync(host);

        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new { name = "Ann", email = "ann@example.com", level = "liveOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });

        JsonElement invite = made.GetProperty("invite");
        Assert.True(invite.GetProperty("emailed").GetBoolean());
        MailMessage sent = Assert.Single(mail.Sent);
        Assert.Equal("ann@example.com", sent.To);
        Assert.Equal("[Bullseye] You are invited", sent.Subject);
        Assert.Equal($"{ControlHostFixture.AdminUser} invited you to Bullseye. Choose a password here within 72 hours: {invite.GetProperty("link").GetString()}", sent.Body);

        // The link is in the mail and the creation answer, and in no log line.
        string token = invite.GetProperty("link").GetString()!.Split("/#/invite/")[1];
        Assert.DoesNotContain(token, host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ann@example.com", host.Logs.Text, StringComparison.Ordinal);

        // Inviting again mails again.
        string id = made.GetProperty("user").GetProperty("id").GetString()!;
        (HttpStatusCode status, JsonElement again) = await UsersApiTests.ReadAsync(await host.Client.PostAsync($"api/v1/users/{id}/invite", null));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(again.GetProperty("emailed").GetBoolean());
        Assert.Equal(2, mail.Sent.Count);
    }

    [Fact]
    public async Task An_invite_is_not_mailed_without_a_server_an_address_or_when_the_send_fails()
    {
        var mail = new FakeMailSender { IsConfigured = false };
        await using ControlHostFixture host = await HostAsync(more: services =>
        {
            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender>(mail);
        }, realSender: false);
        object view = new { kind = "allExcept", cameras = Array.Empty<string>() };
        await SetPublicUrlAsync(host);

        JsonElement noServer = await UsersApiTests.CreateAsync(host.Client, new { name = "Ann", email = "ann@example.com", level = "liveOnly", viewScope = view });
        Assert.False(noServer.GetProperty("invite").GetProperty("emailed").GetBoolean());

        mail.IsConfigured = true;
        JsonElement noAddress = await UsersApiTests.CreateAsync(host.Client, new { name = "Bob", level = "liveOnly", viewScope = view });
        Assert.False(noAddress.GetProperty("invite").GetProperty("emailed").GetBoolean());
        Assert.Empty(mail.Sent);

        mail.Result = _ => MailFailure.Unreachable;
        JsonElement failing = await UsersApiTests.CreateAsync(host.Client, new { name = "Cy", email = "cy@example.com", level = "liveOnly", viewScope = view });
        Assert.False(failing.GetProperty("invite").GetProperty("emailed").GetBoolean());
        Assert.Single(mail.Sent);
        Assert.True(Uri.IsWellFormedUriString(failing.GetProperty("invite").GetProperty("link").GetString(), UriKind.Absolute));
    }
}
