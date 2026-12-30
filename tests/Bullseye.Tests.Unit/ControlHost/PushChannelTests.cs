using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Security.WebPush;
using Bullseye.Tests.Unit.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PushChannelTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] PushOnly = ["push"];

    private static async Task<(ControlHostFixture Host, FakePushSender Sender, UserRecord Admin)> HostAsync(string? contact = "admin@example.com")
    {
        var sender = new FakePushSender();
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<PushContact>();
            services.AddSingleton(new PushContact(() => contact));
            services.RemoveAll<IPushSender>();
            services.AddSingleton<IPushSender>(sender);
            services.AddSingleton<INotificationChannel>(provider => new PushChannel(
                provider.GetRequiredService<PushSubscriptionStore>(),
                provider.GetRequiredService<IPushSender>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILoggerFactory>()));
        });
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single();
        return (host, sender, admin);
    }

    private static PushChannel Channel(ControlHostFixture host) =>
        host.Services.GetServices<INotificationChannel>().OfType<PushChannel>().Single();

    private static Notice NoticeOf(string trigger = "camera_offline", string body = "No video since 08:00.") =>
        new("event1", "start", trigger, "gate", "Gate is offline", body, "#/devices/gate", Now);

    private static string Add(ControlHostFixture host, UserRecord user, string path, string label = "Chrome on Android", string service = "https://fcm.googleapis.com/fcm/send/")
    {
        using var device = new PushTestDevice();
        return host.Services.GetRequiredService<PushSubscriptionStore>().Add(user.Id, $"{service}{path}", device.P256dh, device.Auth, label).Id;
    }

    [Theory]
    [InlineData(null, "https://web.push.apple.com/", true)]
    [InlineData("admin@example.com", "https://web.push.apple.com/", false)]
    [InlineData(null, "https://fcm.googleapis.com/fcm/send/", false)]
    public async Task A_refused_test_says_apple_wants_an_address_only_for_an_apple_device_when_the_box_has_none(string? contact, string service, bool hinted)
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync(contact);
        await using ControlHostFixture fixture = host;
        Add(host, admin, "a", "Safari on iPhone", service);
        sender.Answer = _ => new PushSendResult(PushOutcome.Failed, null, 403);
        await UsersApiTests.SignInAdminAsync(host);

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsJsonAsync("api/v1/notifications/test", new { channel = "push" }));

        string problem = answer.GetProperty("problem").GetString()!;
        Assert.StartsWith("The push service refused the notification.", problem, StringComparison.Ordinal);
        Assert.Equal(hinted, problem.Contains(PushContact.MissingHint, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("admin@example.com", true)]
    public async Task The_push_key_says_whether_the_box_has_a_contact(string? contact, bool expected)
    {
        (ControlHostFixture host, _, _) = await HostAsync(contact);
        await using ControlHostFixture fixture = host;
        await UsersApiTests.SignInAdminAsync(host);

        (_, JsonElement key) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/notifications/push/key"));

        Assert.Equal(expected, key.GetProperty("contactSet").GetBoolean());
    }

    [Fact]
    public async Task A_user_with_no_device_is_told_why_push_is_not_available()
    {
        (ControlHostFixture host, _, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;

        Assert.Equal("No device of this user is set up for push.", Channel(host).UnavailableReason(admin));
        Add(host, admin, "a");
        Assert.Null(Channel(host).UnavailableReason(admin));
    }

    [Fact]
    public async Task A_notice_goes_to_every_device_of_the_user_with_a_day_to_live()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        Add(host, admin, "a");
        Add(host, admin, "b", "Firefox on Linux");

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
        Assert.Equal(2, sender.Calls.Count);
        Assert.All(sender.Calls, call =>
        {
            Assert.Equal(TimeSpan.FromHours(24), call.Ttl);
            Assert.Equal("high", call.Urgency);
            using JsonDocument payload = JsonDocument.Parse(call.Payload);
            Assert.Equal(1, payload.RootElement.GetProperty("v").GetInt32());
            Assert.Equal("Gate is offline", payload.RootElement.GetProperty("title").GetString());
            Assert.Equal("No video since 08:00.", payload.RootElement.GetProperty("body").GetString());
            Assert.Equal("#/devices/gate", payload.RootElement.GetProperty("path").GetString());
            Assert.Equal("event1", payload.RootElement.GetProperty("eventId").GetString());
            Assert.Equal(Now, payload.RootElement.GetProperty("at").GetDateTimeOffset());
        });
        Assert.All(host.Services.GetRequiredService<PushSubscriptionStore>().ForUser(admin.Id), device => Assert.Equal(Now, device.LastDeliveredUtc));
    }

    [Theory]
    [InlineData("camera_offline", "high")]
    [InlineData("camera_online", "high")]
    [InlineData("recorder_unreachable", "high")]
    [InlineData("storage_problem", "normal")]
    [InlineData("access_token_expiring", "normal")]
    [InlineData("test", "normal")]
    public async Task Camera_and_recorder_notices_are_urgent_and_the_rest_are_not(string trigger, string urgency)
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        Add(host, admin, "a");

        await Channel(host).DeliverAsync(admin, NoticeOf(trigger), CancellationToken.None);

        Assert.Equal(urgency, Assert.Single(sender.Calls).Urgency);
    }

    private static string TestOf(string id) => $"api/v1/notifications/push/subscriptions/{id}/test";

    [Fact]
    public async Task A_devices_test_goes_to_that_device_only_marked_as_a_test_and_is_audited()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        await AuditHooksTests.StartAuditAsync(host);
        string phone = Add(host, admin, "phone", "Safari on iPhone");
        Add(host, admin, "laptop", "Firefox on Linux");
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(TestOf(phone), null));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(answer.GetProperty("sent").GetBoolean());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("problem").ValueKind);
        Assert.Equal(phone, answer.GetProperty("device").GetProperty("id").GetString());
        FakePushSender.Call call = Assert.Single(sender.Calls);
        Assert.Equal(phone, call.SubscriptionId);
        using JsonDocument payload = JsonDocument.Parse(call.Payload);
        Assert.Equal(("Test notification", "test"), (payload.RootElement.GetProperty("title").GetString(), payload.RootElement.GetProperty("eventId").GetString()));
        Assert.Empty(host.Services.GetRequiredService<NoticeLogStore>().Newest(null, 10));
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.NoticeTested && row.Description == "admin sent a test push to their device Safari on iPhone." && row.Target == phone);
        Assert.DoesNotContain("googleapis", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_successful_test_clears_not_getting_through()
    {
        (ControlHostFixture host, _, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string phone = Add(host, admin, "phone");
        PushSubscriptionStore store = host.Services.GetRequiredService<PushSubscriptionStore>();
        for (int failure = 0; failure < PushSubscriptionRecord.FailingFrom; failure++)
        {
            store.Failed(phone);
        }

        Assert.True(store.Find(phone)!.IsFailing);
        await UsersApiTests.SignInAdminAsync(host);

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(TestOf(phone), null));

        Assert.False(answer.GetProperty("device").GetProperty("failing").GetBoolean());
        Assert.False(store.Find(phone)!.IsFailing);
        Assert.Equal(Now, store.Find(phone)!.LastDeliveredUtc);
    }

    [Fact]
    public async Task A_refused_test_says_so_and_counts_as_a_failure_and_a_gone_device_is_removed()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string refused = Add(host, admin, "refused");
        string gone = Add(host, admin, "gone");
        sender.Answer = device => new PushSendResult(device.Id == gone ? PushOutcome.Gone : PushOutcome.Failed, null, 403);
        await UsersApiTests.SignInAdminAsync(host);

        (_, JsonElement first) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(TestOf(refused), null));
        host.Time.Advance(SubscriptionNoticesApi.TestEvery);
        (_, JsonElement second) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(TestOf(gone), null));

        Assert.False(first.GetProperty("sent").GetBoolean());
        Assert.Equal("The push service refused the test.", first.GetProperty("problem").GetString());
        Assert.Equal(1, host.Services.GetRequiredService<PushSubscriptionStore>().Find(refused)!.Failures);
        Assert.False(second.GetProperty("sent").GetBoolean());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("device").ValueKind);
        Assert.Null(host.Services.GetRequiredService<PushSubscriptionStore>().Find(gone));
    }

    [Fact]
    public async Task Only_the_callers_own_device_is_tested_admin_or_not()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        await UsersApiTests.SignInAdminAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");
        UserRecord veraUser = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == "Userf");
        string adminsPhone = Add(host, admin, "admin");
        string verasPhone = Add(host, veraUser, "userf");

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsync(TestOf(verasPhone), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await userf.PostAsync(TestOf(adminsPhone), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await userf.PostAsync(TestOf("nothing"), null)).StatusCode);
        Assert.Empty(sender.Calls);

        Assert.Equal(HttpStatusCode.OK, (await userf.PostAsync(TestOf(verasPhone), null)).StatusCode);
        Assert.Equal([verasPhone], sender.Calls.Select(call => call.SubscriptionId));
    }

    [Fact]
    public async Task A_second_device_test_too_soon_is_refused_with_a_wait_then_goes_after_it()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string phone = Add(host, admin, "phone");
        await UsersApiTests.SignInAdminAsync(host);
        (await host.Client.PostAsync(TestOf(phone), null)).EnsureSuccessStatusCode();

        using HttpResponseMessage again = await host.Client.PostAsync(TestOf(phone), null);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("urn:bullseye:problem:too-many-tests", (await FiltersApiTests.JsonOf(again)).GetProperty("type").GetString());
        Assert.NotNull(again.Headers.RetryAfter);

        host.Time.Advance(SubscriptionNoticesApi.TestEvery);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync(TestOf(phone), null)).StatusCode);
        Assert.Equal(2, sender.Calls.Count);
    }

    [Fact]
    public async Task A_refused_test_never_prunes_the_device_only_real_notices_do()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string phone = Add(host, admin, "phone");
        PushSubscriptionStore store = host.Services.GetRequiredService<PushSubscriptionStore>();
        for (int failure = 0; failure < PushChannel.PruneAfterRefusals; failure++)
        {
            store.Failed(phone);
        }

        sender.Answer = _ => new PushSendResult(PushOutcome.Failed, null, 403);
        await UsersApiTests.SignInAdminAsync(host);

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsync(TestOf(phone), null));

        Assert.False(answer.GetProperty("sent").GetBoolean());
        Assert.Equal(phone, answer.GetProperty("device").GetProperty("id").GetString());
        Assert.NotNull(store.Find(phone));

        // A real notice refused the same way prunes it.
        await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);
        Assert.Null(store.Find(phone));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_device_test_and_a_subscription_test_share_one_gate(bool subscriptionFirst)
    {
        (ControlHostFixture host, _, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string phone = Add(host, admin, "phone");
        await UsersApiTests.SignInAdminAsync(host);
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        using HttpResponseMessage put = await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription", new { channels = PushOnly, level = "normal" });
        put.EnsureSuccessStatusCode();
        string subscription = (await FiltersApiTests.JsonOf(put)).GetProperty("id").GetString()!;
        string first = subscriptionFirst ? $"api/v1/subscriptions/{subscription}/test" : TestOf(phone);
        string second = subscriptionFirst ? TestOf(phone) : $"api/v1/subscriptions/{subscription}/test";

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync(first, null)).StatusCode);
        using HttpResponseMessage soon = await host.Client.PostAsync(second, null);

        Assert.Equal(HttpStatusCode.TooManyRequests, soon.StatusCode);
        Assert.Equal("urn:bullseye:problem:too-many-tests", (await FiltersApiTests.JsonOf(soon)).GetProperty("type").GetString());
        host.Time.Advance(SubscriptionNoticesApi.TestEvery);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync(second, null)).StatusCode);
    }

    [Fact]
    public async Task A_gone_subscription_is_deleted()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string gone = Add(host, admin, "gone");
        string kept = Add(host, admin, "kept");
        sender.Answer = device => new PushSendResult(device.Id == gone ? PushOutcome.Gone : PushOutcome.Delivered);

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
        Assert.Equal([kept], host.Services.GetRequiredService<PushSubscriptionStore>().ForUser(admin.Id).Select(device => device.Id));
    }

    [Fact]
    public async Task A_push_service_that_asks_to_wait_is_retried()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string id = Add(host, admin, "a");
        sender.Answer = _ => new PushSendResult(PushOutcome.Retry, TimeSpan.FromMinutes(30));

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Retry, result.Outcome);
        Assert.Equal(TimeSpan.FromMinutes(30), result.RetryAfter);
        Assert.Equal(1, host.Services.GetRequiredService<PushSubscriptionStore>().Find(id)!.Failures);
    }

    [Fact]
    public async Task One_device_that_took_it_makes_the_send_a_success_whatever_the_others_said()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string slow = Add(host, admin, "slow");
        Add(host, admin, "ok");
        sender.Answer = device => new PushSendResult(device.Id == slow ? PushOutcome.Retry : PushOutcome.Delivered);

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
    }

    [Fact]
    public async Task A_refusal_that_will_not_change_is_a_failure_not_a_retry()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        Add(host, admin, "a");
        sender.Answer = _ => new PushSendResult(PushOutcome.Failed);

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task A_sender_that_throws_counts_as_a_retry_and_does_not_stop_the_other_devices()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        string bad = Add(host, admin, "bad");
        Add(host, admin, "ok");
        sender.Answer = device => device.Id == bad ? throw new InvalidOperationException("SECRET-ERROR-TEXT") : new PushSendResult(PushOutcome.Delivered);

        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
        Assert.DoesNotContain("SECRET-ERROR-TEXT", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_named_push_client_gives_up_in_ten_seconds()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpClient client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(WebPushSender.ClientName);

        Assert.True(client.Timeout <= TimeSpan.FromSeconds(10));
        Assert.True(WebPushSender.Limit <= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task The_real_app_registers_the_push_channel()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(keepRealChannels: true);

        INotificationChannel[] channels = [.. host.Services.GetServices<INotificationChannel>()];

        Assert.Contains(channels, channel => channel is PushChannel { Name: "push" });
    }

    [Fact]
    public async Task No_more_than_four_devices_are_sent_to_at_once()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        for (int number = 0; number < 9; number++)
        {
            Add(host, admin, $"d{number}");
        }

        sender.Delay = TimeSpan.FromMilliseconds(30);
        DeliveryResult result = await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Sent, result.Outcome);
        Assert.Equal(9, sender.Calls.Count);
        Assert.InRange(sender.MostAtOnce, 2, PushChannel.MaxParallelSends);
    }

    [Fact]
    public async Task A_device_the_push_service_refuses_ten_times_in_a_row_is_removed()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        Add(host, admin, "refused");
        var store = host.Services.GetRequiredService<PushSubscriptionStore>();
        sender.Answer = _ => new PushSendResult(PushOutcome.Failed, null, 403);

        for (int number = 1; number <= 9; number++)
        {
            await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);
        }

        Assert.Single(store.ForUser(admin.Id));
        await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);
        Assert.Empty(store.ForUser(admin.Id));
        Assert.Contains("removed after 10 refusals", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_that_fails_in_other_ways_is_kept()
    {
        (ControlHostFixture host, FakePushSender sender, UserRecord admin) = await HostAsync();
        await using ControlHostFixture fixture = host;
        Add(host, admin, "odd");
        sender.Answer = _ => new PushSendResult(PushOutcome.Failed, null, 413);

        for (int number = 1; number <= 12; number++)
        {
            await Channel(host).DeliverAsync(admin, NoticeOf(), CancellationToken.None);
        }

        Assert.Single(host.Services.GetRequiredService<PushSubscriptionStore>().ForUser(admin.Id));
    }

    [Fact]
    public void A_title_too_long_for_one_push_is_cut_and_never_an_exception()
    {
        Notice notice = NoticeOf() with { Title = new string('T', 9000), Body = "Short." };

        byte[] payload = PushChannel.PayloadFor(notice);

        Assert.True(payload.Length <= WebPushCrypto.MaxPlaintextBytes);
        using JsonDocument json = JsonDocument.Parse(payload);
        string title = json.RootElement.GetProperty("title").GetString()!;
        Assert.EndsWith("…", title, StringComparison.Ordinal);
        Assert.StartsWith("TTT", title, StringComparison.Ordinal);
        Assert.Equal("#/devices/gate", json.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void A_long_body_is_cut_so_the_payload_fits_in_one_push()
    {
        string body = string.Concat(Enumerable.Repeat("A long account of what happened, with a camera \U0001F4F7 in it. ", 200));

        byte[] payload = PushChannel.PayloadFor(NoticeOf(body: body));

        Assert.True(payload.Length <= WebPushCrypto.MaxPlaintextBytes);
        Assert.True(payload.Length > WebPushCrypto.MaxPlaintextBytes - 100, "The body is cut as little as it must be.");
        using JsonDocument json = JsonDocument.Parse(payload);
        string cut = json.RootElement.GetProperty("body").GetString()!;
        Assert.EndsWith("…", cut, StringComparison.Ordinal);
        Assert.StartsWith("A long account", cut, StringComparison.Ordinal);
        Assert.Equal("Gate is offline", json.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public void A_short_body_is_sent_as_it_is()
    {
        using JsonDocument json = JsonDocument.Parse(PushChannel.PayloadFor(NoticeOf()));

        Assert.Equal("No video since 08:00.", json.RootElement.GetProperty("body").GetString());
        Assert.False(json.RootElement.TryGetProperty("image", out _), "A notice with no picture says nothing of one.");
    }

    [Fact]
    public void A_notice_with_a_picture_carries_its_address_relative_to_the_app()
    {
        Notice notice = NoticeOf() with { Image = NoticeTexts.StillPath("gate", 1_792_836_002_000) };

        using JsonDocument json = JsonDocument.Parse(PushChannel.PayloadFor(notice));

        Assert.Equal("api/v1/devices/gate/footage/still?at=1792836002000&stream=sub", json.RootElement.GetProperty("image").GetString());
        Assert.Equal("No video since 08:00.", json.RootElement.GetProperty("body").GetString());
    }

    [Fact]
    public void A_long_body_with_a_picture_loses_the_picture_before_any_word_and_still_fits()
    {
        Notice notice = NoticeOf() with { Image = NoticeTexts.StillPath("gate", 1_792_836_002_000) };
        string fits = new('B', 3000);
        while (HasImage(PushChannel.PayloadFor(notice with { Body = fits + "B" })))
        {
            fits += "B";
        }

        // The longest body that fits with the picture keeps it; one more letter drops the picture and keeps every word.
        using JsonDocument kept = JsonDocument.Parse(PushChannel.PayloadFor(notice with { Body = fits }));
        Assert.True(kept.RootElement.TryGetProperty("image", out _));
        byte[] longer = PushChannel.PayloadFor(notice with { Body = fits + "B" });
        Assert.True(longer.Length <= WebPushCrypto.MaxPlaintextBytes);
        using JsonDocument dropped = JsonDocument.Parse(longer);
        Assert.False(dropped.RootElement.TryGetProperty("image", out _));
        Assert.Equal(fits + "B", dropped.RootElement.GetProperty("body").GetString());

        // Far too long: no picture, the body cut, and never over the limit.
        byte[] cut = PushChannel.PayloadFor(notice with { Body = new string('B', 9000), Title = new string('T', 9000) });
        Assert.True(cut.Length <= WebPushCrypto.MaxPlaintextBytes);
        using JsonDocument last = JsonDocument.Parse(cut);
        Assert.False(last.RootElement.TryGetProperty("image", out _));
    }

    private static bool HasImage(byte[] payload)
    {
        using JsonDocument json = JsonDocument.Parse(payload);
        return json.RootElement.TryGetProperty("image", out _);
    }

    private sealed class FakePushSender : IPushSender
    {
        private readonly List<Call> _calls = [];
        private int _now;
        private int _most;

        /// <summary>How long each send takes.</summary>
        public TimeSpan Delay { get; set; }

        /// <summary>The most sends that were under way at one time.</summary>
        public int MostAtOnce => Volatile.Read(ref _most);

        public Func<PushSubscriptionRecord, PushSendResult> Answer { get; set; } = _ => new PushSendResult(PushOutcome.Delivered);

        public IReadOnlyList<Call> Calls
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls];
                }
            }
        }

        public async Task<PushOutcome> SendAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation) =>
            (await ((IPushSender)this).SendDetailedAsync(subscription, payload, ttl, urgency, cancellation)).Outcome;

        async Task<PushSendResult> IPushSender.SendDetailedAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation)
        {
            lock (_calls)
            {
                _calls.Add(new Call(subscription.Id, payload.ToArray(), ttl, urgency));
            }

            int now = Interlocked.Increment(ref _now);
            int seen;
            while (now > (seen = Volatile.Read(ref _most)) && Interlocked.CompareExchange(ref _most, now, seen) != seen)
            {
            }

            try
            {
                await Task.Delay(Delay, cancellation);
                return Answer(subscription);
            }
            finally
            {
                Interlocked.Decrement(ref _now);
            }
        }

        internal sealed record Call(string SubscriptionId, byte[] Payload, TimeSpan Ttl, string Urgency);
    }
}
