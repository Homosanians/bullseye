using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class LogsApiTests
{
    private const string Password = "a-long-enough-password";

    private static AuditEntry Entry(string action, string actor, string? camera, DateTimeOffset at, string outcome = "done") =>
        new(action, outcome, "user", "id-" + actor, actor, camera, null, $"{actor} did {action}.", "192.0.2.10") { At = at };

    [Fact]
    public async Task Only_admins_read_the_audit_log()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        using HttpResponseMessage admin = await host.Client.GetAsync("api/v1/logs/audit");
        using HttpResponseMessage viewer = await userf.GetAsync("api/v1/logs/audit");
        using HttpResponseMessage nobody = await host.NewBrowser(IPAddress.Parse("192.0.2.21")).GetAsync("api/v1/logs/audit");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized), (admin.StatusCode, viewer.StatusCode, nobody.StatusCode));
    }

    [Fact]
    public async Task The_audit_log_filters_by_action_actor_camera_and_time_and_pages_by_id()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        DateTimeOffset t0 = new(2026, 10, 20, 8, 0, 0, TimeSpan.Zero);
        host.Services.GetRequiredService<AuditStore>().Append(
        [
            Entry(AuditActions.LiveViewed, "Ann", "gate", t0),
            Entry(AuditActions.PlaybackViewed, "Ann", "yard", t0.AddHours(1)),
            Entry(AuditActions.LiveViewed, "Bob", "gate", t0.AddHours(2)),
            Entry(AuditActions.AccessRefused, "Bob", "yard", t0.AddHours(3), "refused"),
            Entry(AuditActions.SignIn, "Ann", null, t0.AddHours(4)),
        ],
        t0);

        JsonElement all = await GetAsync(host, "logs/audit");
        string[] ids = [.. all.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
        Assert.Equal(["sign_in", "access_refused", "live_viewed", "playback_viewed", "live_viewed"], Actions(all));
        Assert.Equal(5, ids.Length);
        JsonElement newest = all.GetProperty("items")[0];
        Assert.Equal(("Ann", "user", "done", 1), (newest.GetProperty("actorName").GetString(), newest.GetProperty("actorKind").GetString(), newest.GetProperty("outcome").GetString(), newest.GetProperty("count").GetInt32()));

        Assert.Equal(["live_viewed", "live_viewed"], Actions(await GetAsync(host, "logs/audit?action=live_viewed")));
        Assert.Equal(["sign_in", "playback_viewed", "live_viewed"], Actions(await GetAsync(host, "logs/audit?actor=ANN")));
        Assert.Equal(["access_refused", "playback_viewed"], Actions(await GetAsync(host, "logs/audit?camera=yard")));
        Assert.Equal(["access_refused"], Actions(await GetAsync(host, "logs/audit?outcome=refused")));
        Assert.Equal(["live_viewed", "playback_viewed"], Actions(await GetAsync(host, "logs/audit?from=2026-10-20T08:30:00Z&to=2026-10-20T10:30:00Z")));

        JsonElement first = await GetAsync(host, "logs/audit?limit=2");
        Assert.Equal(["sign_in", "access_refused"], Actions(first));
        JsonElement second = await GetAsync(host, $"logs/audit?limit=2&before={ids[1]}");
        Assert.Equal(["live_viewed", "playback_viewed"], Actions(second));
        JsonElement third = await GetAsync(host, $"logs/audit?limit=2&before={ids[3]}");
        Assert.Equal(["live_viewed"], Actions(third));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=501")]
    [InlineData("action=nonsense")]
    [InlineData("outcome=maybe")]
    [InlineData("camera=Not%20A%20Camera")]
    [InlineData("before=x")]
    [InlineData("from=yesterday")]
    [InlineData("from=2026-10-20T10:00:00Z&to=2026-10-20T08:00:00Z")]
    public async Task A_filter_that_cannot_be_read_is_a_422(string query)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/logs/audit?" + query);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    private static string[] Actions(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("action").GetString()!)];

    private static async Task<JsonElement> GetAsync(ControlHostFixture host, string path)
    {
        (HttpStatusCode status, JsonElement body) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/" + path));
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }
}
