using System.Net;
using System.Net.Security;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SmtpMailSenderTests
{
    private const string PasswordMarker = "marker-pw-7d41-do-not-log";
    private const string ReplyMarker = "marker-reply-5c2e-do-not-show";

    private static readonly RemoteCertificateValidationCallback TrustAnything = FakeSmtpServer.TrustTestCertificate;
    private static readonly MailMessage Letter = new("userf@example.org", "[Bullseye] Gate is offline", "No video since 08:00.\n\nOpen Bullseye to see more.");

    private static MailTargets Loopback => new(_ => true);

    private static SmtpMailSender SenderFor(ControlHostFixture host, FakeSmtpServer server, MailSecurity security, string user = "robot", string password = PasswordMarker, RemoteCertificateValidationCallback? trust = null, MailTargets? targets = null, TimeSpan? limit = null)
    {
        var store = host.Services.GetRequiredService<MailServerStore>();
        store.Save("127.0.0.1", server.Port, security, user, "bullseye@example.org", password.Length == 0 ? new PasswordChange.Clear() : new PasswordChange.Set(password));
        return new SmtpMailSender(store, TimeProvider.System, host.Logs.CreateLogger("test.mail"), targets ?? Loopback, trust, limit);
    }

    private static async Task<(ControlHostFixture Host, FakeSmtpServer Server)> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        var server = new FakeSmtpServer();
        server.Start();
        return (host, server);
    }

    [Fact]
    public async Task A_mail_goes_over_starttls_with_the_login_and_reaches_the_one_recipient()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything);

            MailFailure? failure = await sender.SendAsync(Letter, CancellationToken.None);

            Assert.Null(failure);
            Assert.Equal(["userf@example.org"], server.Recipients);
            Assert.Equal([PasswordMarker], server.Passwords);
            string message = Assert.Single(server.Messages);
            Assert.Contains("Subject: [Bullseye] Gate is offline", message, StringComparison.Ordinal);
            Assert.Contains("Bullseye", message.Split('\n').First(line => line.StartsWith("From:", StringComparison.Ordinal)), StringComparison.Ordinal);
            Assert.Contains("bullseye@example.org", message, StringComparison.Ordinal);
            Assert.Contains("text/plain", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_mail_goes_over_tls_from_the_first_byte()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            server.ImplicitTls = true;
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.Tls, trust: TrustAnything);

            Assert.Null(await sender.SendAsync(Letter, CancellationToken.None));
            Assert.Equal(["userf@example.org"], server.Recipients);
        }
    }

    [Fact]
    public async Task A_server_without_a_login_is_not_logged_in_to()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, user: string.Empty, password: string.Empty, trust: TrustAnything);

            Assert.Null(await sender.SendAsync(Letter, CancellationToken.None));
            Assert.DoesNotContain("AUTH", server.Commands);
        }
    }

    [Fact]
    public async Task A_server_that_offers_no_encryption_is_refused_before_the_login()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            server.OffersStartTls = false;
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything);

            MailFailure? failure = await sender.SendAsync(Letter, CancellationToken.None);

            Assert.Equal(MailFailure.NoEncryption, failure);
            Assert.DoesNotContain("AUTH", server.Commands);
            Assert.Empty(server.Passwords);
            Assert.Empty(server.Messages);
        }
    }

    [Fact]
    public async Task A_certificate_the_system_does_not_trust_is_refused_before_the_login()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            // No test override: the system's trust store judges the server's self-made certificate.
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls);

            MailFailure? failure = await sender.SendAsync(Letter, CancellationToken.None);

            Assert.Equal(MailFailure.CertificateNotTrusted, failure);
            Assert.Empty(server.Passwords);
        }
    }

    [Fact]
    public async Task A_send_failure_is_reported_in_fixed_words_without_the_servers_reply()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            server.AuthReply = $"535 5.7.8 {ReplyMarker}";
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything);

            MailFailure? failure = await sender.SendAsync(Letter, CancellationToken.None);

            Assert.Equal(MailFailure.LoginRefused, failure);
            Assert.Equal("The mail server refused the user name or password.", MailTexts.Describe(MailFailure.LoginRefused));
            Assert.DoesNotContain(ReplyMarker, host.Logs.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(PasswordMarker, host.Logs.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("userf@example.org", host.Logs.Text, StringComparison.Ordinal);

            // One warning, naming the failure and the host and nothing the person typed.
            CapturedLogs.Line warning = Assert.Single(host.Logs.Lines, line => line.Category == "test.mail");
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains("LoginRefused", warning.Message, StringComparison.Ordinal);
            Assert.Contains("127.0.0.1", warning.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("robot", host.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_line_break_in_the_subject_the_recipient_or_the_body_starts_no_header_and_no_second_recipient()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything);
            const string Smuggled = "x\r\n.\r\nMAIL FROM:<evil@example.net>\r\nRCPT TO:<evil@example.net>\r\nBcc: evil@example.net";

            // In the subject (a camera's name) and the body.
            Assert.Null(await sender.SendAsync(new MailMessage("userf@example.org", "[Bullseye] Gate\r\nBcc: evil@example.net\nCc: evil@example.net", Smuggled), CancellationToken.None));

            // In the recipient: refused, nothing sent for it.
            MailFailure? bad = await sender.SendAsync(new MailMessage("userf@example.org\r\nBcc: evil@example.net", "Subject", "Body"), CancellationToken.None);

            Assert.Equal(MailFailure.RecipientRefused, bad);
            Assert.Equal(["userf@example.org"], server.Recipients);
            string message = Assert.Single(server.Messages);
            string[] headers = [.. message.Split('\n').Select(line => line.TrimEnd('\r')).TakeWhile(line => line.Length > 0)];
            Assert.NotEmpty(headers);
            Assert.DoesNotContain(headers, line => line.StartsWith("Bcc:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Cc:", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, server.Commands.Count(command => command.StartsWith("MAIL", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task A_refused_recipient_is_told_apart_and_its_reply_is_not_shown()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            server.RcptReply = $"550 5.1.1 {ReplyMarker}";
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything);

            Assert.Equal(MailFailure.RecipientRefused, await sender.SendAsync(Letter, CancellationToken.None));
            Assert.DoesNotContain(ReplyMarker, host.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_server_that_never_answers_ends_in_a_timeout_within_the_limit()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            server.Silent = true;
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything, limit: TimeSpan.FromSeconds(1));
            DateTime started = DateTime.UtcNow;

            MailFailure? failure = await sender.SendAsync(Letter, CancellationToken.None);

            Assert.Equal(MailFailure.Timeout, failure);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
        }
    }

    [Fact]
    public void The_limit_of_a_send_is_a_few_seconds_not_a_minute()
    {
        Assert.True(SmtpMailSender.Limit <= TimeSpan.FromSeconds(10));
        Assert.True(SmtpMailSender.Limit < NotificationDispatcher.SendLimit);
    }

    [Fact]
    public async Task Nothing_listening_is_unreachable()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        {
            int port = server.Port;
            await server.DisposeAsync();
            var store = host.Services.GetRequiredService<MailServerStore>();
            store.Save("127.0.0.1", port, MailSecurity.StartTls, string.Empty, "bullseye@example.org", new PasswordChange.Clear());
            var sender = new SmtpMailSender(store, TimeProvider.System, host.Logs.CreateLogger("test.mail"), Loopback, TrustAnything);

            Assert.Equal(MailFailure.Unreachable, await sender.SendAsync(Letter, CancellationToken.None));
        }
    }

    [Fact]
    public async Task The_box_does_not_connect_to_its_own_address_even_when_a_server_is_there()
    {
        (ControlHostFixture host, FakeSmtpServer server) = await StartAsync();
        await using (host)
        await using (server)
        {
            // The product's rule: loopback is refused, whatever listens there.
            SmtpMailSender sender = SenderFor(host, server, MailSecurity.StartTls, trust: TrustAnything, targets: new MailTargets());

            Assert.Equal(MailFailure.Unreachable, await sender.SendAsync(Letter, CancellationToken.None));
            Assert.Empty(server.Commands);
        }
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00:ec2::254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("::127.0.0.1", false)]
    [InlineData("::169.254.169.254", false)]
    [InlineData("64:ff9b::a9fe:a9fe", false)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("2002:a9fe:a9fe::", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("64:ff9b::c000:219", true)]
    [InlineData("2002:c000:219::1", true)]
    [InlineData("localhost", false)]
    [InlineData("mail.localhost", false)]
    [InlineData("http://mail.example.org", false)]
    [InlineData("mail.example.org/x", false)]
    [InlineData("mail.example.org:587", false)]
    [InlineData("192.0.2.25", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("203.0.113.9", true)]
    [InlineData("smtp.example.org", true)]
    public void The_box_connects_only_to_hosts_that_are_not_its_own_or_a_metadata_service(string host, bool allowed)
    {
        Assert.Equal(allowed, new MailTargets().MayTry(host));
        if (IPAddress.TryParse(host, out IPAddress? address))
        {
            Assert.Equal(allowed, MailTargets.MayReachByDefault(address));
        }
    }
}
