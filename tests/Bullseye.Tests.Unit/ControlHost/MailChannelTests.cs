using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class MailChannelTests
{
    private const string Address = "admin@example.org";

    private static async Task<(ControlHostFixture Host, FakeMailSender Mail)> HostAsync()
    {
        var mail = new FakeMailSender();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<IMailSender>();
            services.AddSingleton<IMailSender>(mail);
        }, keepRealChannels: true);
        await host.SignInAsync();
        AddCamera(host, "gate", "Gate");
        return (host, mail);
    }

    private static void AddCamera(ControlHostFixture host, string id, string name) =>
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, name, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));

    private static UserRecord Admin(ControlHostFixture host, string? email = Address)
    {
        var accounts = host.Services.GetRequiredService<AccountStore>();
        UserRecord admin = accounts.ListUsers().Single(user => user.Role == Role.Admin);
        return accounts.UpdateUser(admin.Id, email is null ? new UserChange(ClearEmail: true) : new UserChange(Email: email));
    }

    private static INotificationChannel Channel(ControlHostFixture host) =>
        host.Services.GetServices<INotificationChannel>().Single(channel => channel.Name == "email");

    private static Notice SomeNotice(ControlHostFixture host) =>
        new("e1", "started", "camera_offline", "gate", "Gate is offline", "No video since 08:00.", "#/devices/gate", host.Time.GetUtcNow());

    private static async Task<IReadOnlyList<(string? Kind, string? Severity)>> AlertsAsync(ControlHostFixture host)
    {
        JsonElement health = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement;
        return [.. health.GetProperty("alerts").EnumerateArray().Select(alert => (alert.GetProperty("kind").GetString(), alert.GetProperty("severity").GetString()))];
    }

    [Fact]
    public async Task The_channel_says_why_it_is_not_available()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            INotificationChannel channel = Channel(host);

            mail.IsConfigured = false;
            Assert.Equal("No mail server is set up.", channel.UnavailableReason(Admin(host)));

            mail.IsConfigured = true;
            Assert.Equal("This user has no e-mail address.", channel.UnavailableReason(Admin(host, email: null)));
            Assert.Null(channel.UnavailableReason(Admin(host)));
        }
    }

    [Fact]
    public async Task A_camera_offline_notice_reaches_the_users_address_with_the_open_link_when_a_public_address_is_set()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            Admin(host);
            using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, string> { ["network.public_url"] = "https://nvr.example.com/box" } });
            saved.EnsureSuccessStatusCode();
            var dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
            DateTimeOffset now = host.Time.GetUtcNow();
            var offline = new BoxEvent(EventIds.New(now, RandomNumberGenerator.Create()), EventSources.System, SystemEventKinds.CameraOffline, "gate", EventSeverity.Warning, now, null, "Gate went offline.", new Dictionary<string, string> { [HealthData.Told] = HealthData.Yes });
            host.Events.Insert(offline);

            await dispatcher.HandleAsync(new EventChange(offline, EventPhase.Updated) { NewFacts = [HealthData.Told] }, CancellationToken.None);

            MailMessage sent = Assert.Single(mail.Sent);
            Assert.Equal(Address, sent.To);
            Assert.Equal("[Bullseye] Gate is offline", sent.Subject);
            Assert.StartsWith("No video since ", sent.Body, StringComparison.Ordinal);
            Assert.EndsWith("\n\nOpen: https://nvr.example.com/box/#/devices/gate", sent.Body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Without_a_public_address_the_mail_says_to_open_bullseye()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            DeliveryResult result = await Channel(host).DeliverAsync(Admin(host), SomeNotice(host), CancellationToken.None);

            Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
            Assert.Equal("No video since 08:00.\n\nOpen Bullseye to see more.", Assert.Single(mail.Sent).Body);
        }
    }

    [Theory]
    [InlineData(MailFailure.Unreachable, DeliveryOutcome.Retry)]
    [InlineData(MailFailure.Timeout, DeliveryOutcome.Retry)]
    [InlineData(MailFailure.NoEncryption, DeliveryOutcome.Failed)]
    [InlineData(MailFailure.CertificateNotTrusted, DeliveryOutcome.Failed)]
    [InlineData(MailFailure.LoginRefused, DeliveryOutcome.Failed)]
    [InlineData(MailFailure.RecipientRefused, DeliveryOutcome.Failed)]
    [InlineData(MailFailure.Other, DeliveryOutcome.Failed)]
    public async Task A_server_that_did_not_answer_is_tried_again_and_a_refusal_is_not(MailFailure failure, DeliveryOutcome expected)
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            mail.Result = _ => failure;

            DeliveryResult result = await Channel(host).DeliverAsync(Admin(host), SomeNotice(host), CancellationToken.None);

            Assert.Equal(expected, result.Outcome);
            Assert.Equal(MailTexts.Describe(failure), result.Problem);
        }
    }

    [Fact]
    public async Task Three_failures_raise_mail_failing_and_a_success_clears_it()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            mail.Result = _ => MailFailure.Unreachable;
            UserRecord admin = Admin(host);
            INotificationChannel channel = Channel(host);

            await channel.DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            await channel.DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            Assert.DoesNotContain(await AlertsAsync(host), alert => alert.Kind == AlertKinds.MailFailing);

            await channel.DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            Assert.Contains(("mail-failing", "warning"), await AlertsAsync(host));

            mail.Result = _ => null;
            await channel.DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            Assert.DoesNotContain(await AlertsAsync(host), alert => alert.Kind == AlertKinds.MailFailing);
        }
    }

    [Fact]
    public async Task A_refused_address_does_not_count_toward_mail_failing()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            mail.Result = _ => MailFailure.RecipientRefused;
            UserRecord admin = Admin(host);
            for (int send = 0; send < 5; send++)
            {
                await Channel(host).DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            }

            Assert.DoesNotContain(await AlertsAsync(host), alert => alert.Kind == AlertKinds.MailFailing);
        }
    }

    [Fact]
    public async Task A_success_between_failures_starts_the_count_again()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            mail.Result = number => number == 3 ? null : MailFailure.Timeout;
            UserRecord admin = Admin(host);
            INotificationChannel channel = Channel(host);

            for (int send = 0; send < 5; send++)
            {
                await channel.DeliverAsync(admin, SomeNotice(host), CancellationToken.None);
            }

            // Two failures, a success, two failures: never three in a row.
            Assert.DoesNotContain(await AlertsAsync(host), alert => alert.Kind == AlertKinds.MailFailing);
        }
    }

    [Fact]
    public async Task A_notice_is_not_mailed_to_a_user_without_an_address_or_with_no_server()
    {
        (ControlHostFixture host, FakeMailSender mail) = await HostAsync();
        await using (host)
        {
            DeliveryResult none = await Channel(host).DeliverAsync(Admin(host, email: null), SomeNotice(host), CancellationToken.None);
            mail.IsConfigured = false;
            DeliveryResult unset = await Channel(host).DeliverAsync(Admin(host), SomeNotice(host), CancellationToken.None);

            Assert.Equal(DeliveryOutcome.Failed, none.Outcome);
            Assert.Equal(DeliveryOutcome.Failed, unset.Outcome);
            Assert.Empty(mail.Sent);
        }
    }

    [Fact]
    public void Every_failure_has_fixed_words()
    {
        Assert.Equal("The mail server does not answer.", MailTexts.Describe(MailFailure.Unreachable));
        Assert.Equal("The mail server offers no encryption, so Bullseye will not send the password to it.", MailTexts.Describe(MailFailure.NoEncryption));
        Assert.Equal("The mail server's certificate is not trusted by Bullseye.", MailTexts.Describe(MailFailure.CertificateNotTrusted));
        Assert.Equal("The mail server refused the user name or password.", MailTexts.Describe(MailFailure.LoginRefused));
        Assert.Equal("The mail server refused the address.", MailTexts.Describe(MailFailure.RecipientRefused));
        Assert.Equal("The mail server took too long.", MailTexts.Describe(MailFailure.Timeout));
        Assert.Equal("The mail could not be sent.", MailTexts.Describe(MailFailure.Other));
    }
}
