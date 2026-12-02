using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The Notifications tab's routes: a subscription's "Send a test" and each filter's notices today and the last one's time.</summary>
public sealed class SubscriptionNoticesApiTests
{
    private static readonly string[] Push = ["push"];

    private static async Task<ControlHostFixture> HostAsync(params INotificationChannel[] channels)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            foreach (INotificationChannel channel in channels)
            {
                services.AddSingleton(channel);
            }
        });
        await UsersApiTests.SignInAdminAsync(host);
        return host;
    }

    private static async Task<string> SubscribeAsync(HttpClient client, string filterId)
    {
        using HttpResponseMessage put = await client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{filterId}/subscription", new { channels = Push, level = "normal" });
        put.EnsureSuccessStatusCode();
        return (await FiltersApiTests.JsonOf(put)).GetProperty("id").GetString()!;
    }

    private static string IdOf(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Name == name).Id;

    [Fact]
    public async Task A_test_goes_to_the_caller_only_marked_as_a_test_and_is_audited_but_never_logged_as_a_notice()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        await AuditHooksTests.StartAuditAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string mine = await SubscribeAsync(host.Client, door);
        await SubscribeAsync(userf, door);

        (HttpStatusCode status, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsync($"api/v1/subscriptions/{mine}/test", null));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((1, 0), (answer.GetProperty("sent").GetInt32(), answer.GetProperty("failed").GetInt32()));
        FakeNotificationChannel.Call call = Assert.Single(push.Calls);
        Assert.Equal(IdOf(host, "admin"), call.UserId);
        Assert.Equal(("Test: Door", NotificationDispatcher.TestMark, NotificationDispatcher.TestMark), (call.Notice.Title, call.Notice.Trigger, call.Notice.EventId));
        Assert.Empty(host.Services.GetRequiredService<NoticeLogStore>().Newest(null, 10));
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.NoticeTested && row.Description == "admin sent themselves a test notice of the filter Door." && row.Target == door);
    }

    [Fact]
    public async Task Someone_elses_subscription_is_not_found_even_for_an_admin()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string hers = await SubscribeAsync(userf, door);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsync($"api/v1/subscriptions/{hers}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsync("api/v1/subscriptions/nothing/test", null)).StatusCode);
        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task A_second_test_too_soon_is_refused_with_a_wait_then_goes_after_it()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string mine = await SubscribeAsync(host.Client, door);
        (await host.Client.PostAsync($"api/v1/subscriptions/{mine}/test", null)).EnsureSuccessStatusCode();

        using HttpResponseMessage again = await host.Client.PostAsync($"api/v1/subscriptions/{mine}/test", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal("urn:bullseye:problem:too-many-tests", (await FiltersApiTests.JsonOf(again)).GetProperty("type").GetString());
        Assert.NotNull(again.Headers.RetryAfter);

        host.Time.Advance(SubscriptionNoticesApi.TestEvery);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"api/v1/subscriptions/{mine}/test", null)).StatusCode);
        Assert.Equal(2, push.Calls.Count);
    }

    [Fact]
    public async Task A_paused_subscriptions_test_says_so_and_sends_nothing()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        using HttpResponseMessage put = await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription",
            new { channels = Push, level = "normal", pausedUntil = host.Time.GetUtcNow().AddHours(1) });
        string mine = (await FiltersApiTests.JsonOf(put)).GetProperty("id").GetString()!;

        (_, JsonElement answer) = await UsersApiTests.ReadAsync(await host.Client.PostAsync($"api/v1/subscriptions/{mine}/test", null));

        Assert.Equal(0, answer.GetProperty("sent").GetInt32());
        Assert.Equal("Not sent: this notification is paused.", answer.GetProperty("problem").GetString());
        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task Activity_counts_my_notices_today_once_per_event_and_gives_the_last_time()
    {
        await using ControlHostFixture host = await HostAsync();
        string me = IdOf(host, "admin");
        NoticeLogStore log = host.Services.GetRequiredService<NoticeLogStore>();
        DateTimeOffset now = host.Time.GetUtcNow();
        log.Begin(new NoticeLogRow(now.AddMinutes(-5), me, "s1", "door", 1, "e1", "start", "t", "push", NoticeLevel.Normal, "sent"));
        log.Begin(new NoticeLogRow(now.AddMinutes(-5), me, "s1", "door", 1, "e1", "start", "t", "email", NoticeLevel.Normal, "sent"));
        log.Begin(new NoticeLogRow(now.AddMinutes(-1), me, "s1", "door", 1, "e2", "start", "t", "push", NoticeLevel.Normal, "sent"));
        log.Begin(new NoticeLogRow(now.AddDays(-3), me, "s2", "yard", 1, "e3", "start", "t", "push", NoticeLevel.Normal, "sent"));
        log.Begin(new NoticeLogRow(now, "someone", "s3", "door", 1, "e4", "start", "t", "push", NoticeLevel.Normal, "sent"));

        JsonElement rows = await FiltersApiTests.JsonOf(await host.Client.GetAsync("api/v1/subscriptions/mine/activity"));

        var byFilter = rows.EnumerateArray().ToDictionary(row => row.GetProperty("filterId").GetString()!, row => row);
        Assert.Equal(["door", "yard"], byFilter.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(0, byFilter["yard"].GetProperty("today").GetInt32());
        Assert.Equal(now.AddMinutes(-1), byFilter["door"].GetProperty("lastAt").GetDateTimeOffset());
        Assert.InRange(byFilter["door"].GetProperty("today").GetInt32(), 1, 2);
    }
}
