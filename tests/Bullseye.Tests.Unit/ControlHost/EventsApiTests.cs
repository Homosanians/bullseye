using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventsApiTests
{
    private static readonly ScopedUser ViewOnlyOfGate = ScopedUser.ViewOnly("viewer-1", "gate");

    private static readonly ScopedUser LiveOnlyOfGateAndYard = ScopedUser.LiveOnly("viewer-2", "gate", "yard");

    private static Task<ControlHostFixture> HostAsync() => ControlHostFixture.StartAsync();

    /// <summary>The host with the browser signed in as <paramref name="viewer"/>, a real user of the box (the admin when null).</summary>
    private static async Task<ControlHostFixture> SignedInAsync(ScopedUser? viewer = null)
    {
        ControlHostFixture host = await HostAsync();
        if (viewer is null)
        {
            await host.SignInAsync();
        }
        else
        {
            await viewer.SignInAsync(host, host.Client);
        }

        return host;
    }

    /// <summary>Starts an event and lets a second pass, so that events sort in the order they were raised.</summary>
    private static BoxEvent Raise(ControlHostFixture host, string kind, string? camera, string key = "camera", EventSeverity severity = EventSeverity.Warning)
    {
        BoxEvent raised = host.Services.GetRequiredService<OpenEvents>().Ensure(EventSources.System, kind, camera, key, severity, camera is null ? "The server has a problem." : $"{camera} stopped sending video.");
        host.Time.Advance(TimeSpan.FromSeconds(1));
        return raised;
    }

    private static async Task<JsonElement> GetAsync(ControlHostFixture host, string path)
    {
        using HttpResponseMessage response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static string[] Cameras(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("cameraId").ValueKind == JsonValueKind.Null ? "-" : item.GetProperty("cameraId").GetString()!)];

    private static async Task<WebSocket> StreamAsync(ControlHostFixture host, string? origin = "http://bullseye.test")
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = host.Cookies.GetCookieHeader(host.BaseAddress);
            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };
        return await client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/events/stream"), CancellationToken.None);
    }

    private static async Task<JsonElement> NextAsync(WebSocket socket)
    {
        byte[] buffer = new byte[4096];
        WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(WebSocketMessageType.Text, received.MessageType);
        return JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, received.Count)).RootElement.Clone();
    }

    [Fact]
    public void An_event_the_longest_event_limit_ended_says_so_and_any_other_leaves_it_out()
    {
        var start = new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
        var cut = new BoxEvent(
            "e1",
            CameraEventSources.ProfileT,
            CameraEventKinds.Motion,
            "gate",
            EventSeverity.Info,
            start,
            start.AddMinutes(10),
            "Gate: motion",
            new Dictionary<string, string> { [CameraEventData.Ended] = CameraEventData.EndedByLimit });
        BoxEvent plain = cut with { Data = new Dictionary<string, string>() };

        Assert.Equal("cap", EventsApi.Model(cut).Ended);
        Assert.Null(EventsApi.Model(plain).Ended);
        Assert.DoesNotContain("ended", JsonSerializer.Serialize(EventsApi.Model(plain)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_scoped_user_sees_only_events_of_their_cameras()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        Raise(host, SystemEventKinds.CameraOffline, "yard");

        JsonElement list = await GetAsync(host, "api/v1/events");

        Assert.Equal(["gate"], Cameras(list));
    }

    [Fact]
    public async Task System_events_without_a_camera_are_for_admins_only_except_the_recorder_not_answering_and_outages()
    {
        // Q3: everyone sees the recorder not answering and Bullseye having been down, because their live view stops too; the rest of the box's events are the admin's.
        await using ControlHostFixture scoped = await SignedInAsync(ViewOnlyOfGate);
        Raise(scoped, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error);
        Raise(scoped, SystemEventKinds.StorageProblem, null, "disk-too-slow");
        Raise(scoped, SystemEventKinds.CameraOffline, "gate");
        Raise(scoped, SystemEventKinds.BullseyeOffline, null, "outage");

        JsonElement seen = await GetAsync(scoped, "api/v1/events");
        Assert.Equal(["-", "-", "gate"], Cameras(seen).Order(StringComparer.Ordinal));
        Assert.Equal(["bullseye_offline", "camera_offline", "recorder_unreachable"], seen.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("kind").GetString()!).Order(StringComparer.Ordinal));

        await using ControlHostFixture admin = await SignedInAsync();
        Raise(admin, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error);
        Raise(admin, SystemEventKinds.StorageProblem, null, "disk-too-slow");
        Raise(admin, SystemEventKinds.CameraOffline, "gate");

        Assert.Equal(["gate", "-", "-"], Cameras(await GetAsync(admin, "api/v1/events")));
    }

    [Fact]
    public async Task A_live_only_user_sees_events_of_the_cameras_they_may_watch()
    {
        await using ControlHostFixture host = await SignedInAsync(LiveOnlyOfGateAndYard);
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        Raise(host, SystemEventKinds.CameraOffline, "yard");
        Raise(host, SystemEventKinds.CameraOffline, "shed");

        Assert.Equal(["yard", "gate"], Cameras(await GetAsync(host, "api/v1/events")));
    }

    [Fact]
    public async Task The_list_gives_the_contracts_fields_newest_first()
    {
        await using ControlHostFixture host = await SignedInAsync();
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        Raise(host, SystemEventKinds.CameraOffline, "yard");
        host.Services.GetRequiredService<OpenEvents>().Close(EventSources.System, SystemEventKinds.CameraOffline, "yard", "camera");

        JsonElement list = await GetAsync(host, "api/v1/events");

        JsonElement[] items = [.. list.GetProperty("items").EnumerateArray()];
        Assert.Equal(["yard", "gate"], items.Select(item => item.GetProperty("cameraId").GetString()));
        JsonElement yard = items[0];
        // A camera health kind carries its episodes and lost seconds too (System, Health's history).
        Assert.Equal(["id", "source", "kind", "cameraId", "severity", "start", "end", "message", "count", "lostSeconds"], yard.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("system", "camera_offline", "warning", "2026-10-13T08:00:01.000Z"), (yard.GetProperty("source").GetString(), yard.GetProperty("kind").GetString(), yard.GetProperty("severity").GetString(), yard.GetProperty("start").GetString()));
        Assert.Equal(JsonValueKind.String, yard.GetProperty("end").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("end").ValueKind);
    }

    [Fact]
    public async Task The_list_pages_by_event_id_and_filters_by_source_kind_and_camera()
    {
        await using ControlHostFixture host = await SignedInAsync();
        for (int n = 0; n < 5; n++)
        {
            Raise(host, SystemEventKinds.CameraOffline, $"cam-{n}");
            host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        Raise(host, SystemEventKinds.StorageProblem, null, "disk-too-slow");

        JsonElement first = await GetAsync(host, "api/v1/events?limit=3");
        string last = first.GetProperty("items").EnumerateArray().Last().GetProperty("id").GetString()!;
        JsonElement second = await GetAsync(host, $"api/v1/events?limit=3&before={last}");

        Assert.Equal(["-", "cam-4", "cam-3"], Cameras(first));
        Assert.Equal(["cam-2", "cam-1", "cam-0"], Cameras(second));
        Assert.Equal(["cam-2"], Cameras(await GetAsync(host, "api/v1/events?camera=cam-2")));
        Assert.Equal(["-"], Cameras(await GetAsync(host, "api/v1/events?kind=storage_problem")));
        Assert.Empty((await GetAsync(host, "api/v1/events?source=onvif_profile_t")).GetProperty("items").EnumerateArray());
        Assert.Equal(["cam-3", "cam-2"], Cameras(await GetAsync(host, "api/v1/events?from=2026-10-13T08:02:00Z&to=2026-10-13T08:04:00Z")));
    }

    [Fact]
    public async Task The_list_takes_several_cameras_in_one_paged_query_and_leaves_out_the_others()
    {
        await using ControlHostFixture host = await SignedInAsync();
        for (int n = 0; n < 5; n++)
        {
            Raise(host, SystemEventKinds.CameraOffline, $"cam-{n}");
            host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        JsonElement first = await GetAsync(host, "api/v1/events?camera=cam-0&camera=cam-2&camera=cam-4&limit=2");
        string last = first.GetProperty("items").EnumerateArray().Last().GetProperty("id").GetString()!;
        JsonElement second = await GetAsync(host, $"api/v1/events?camera=cam-0&camera=cam-2&camera=cam-4&limit=2&before={last}");

        Assert.Equal(["cam-4", "cam-2"], Cameras(first));
        Assert.Equal(["cam-0"], Cameras(second));
    }

    [Fact]
    public async Task Several_cameras_asked_for_keep_only_those_the_user_may_see()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        Raise(host, SystemEventKinds.CameraOffline, "yard");

        Assert.Equal(["gate"], Cameras(await GetAsync(host, "api/v1/events?camera=gate&camera=yard")));
    }

    [Fact]
    public async Task More_cameras_than_a_search_takes_are_a_validation_problem()
    {
        await using ControlHostFixture host = await SignedInAsync();
        string query = string.Join('&', Enumerable.Range(0, EventFilter.MaxCameras + 1).Select(n => $"camera=cam-{n.ToString(CultureInfo.InvariantCulture)}"));

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/events?" + query);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_page_is_filled_from_later_rows_when_the_user_may_not_see_the_newest()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        for (int n = 0; n < 12; n++)
        {
            Raise(host, SystemEventKinds.CameraOffline, $"other-{n}");
            host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        // Ten rows are read per page and none of the first is the user's: the second page is read for the one that is.
        Assert.Equal(["gate"], Cameras(await GetAsync(host, "api/v1/events?limit=10")));
    }

    [Fact]
    public async Task A_user_whose_events_lie_beyond_five_pages_of_hidden_ones_reaches_them_by_following_next()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        for (int n = 0; n < 11; n++)
        {
            Raise(host, SystemEventKinds.CameraOffline, $"other-{n}");
        }

        // Two rows a page, five pages: ten rows read and none is the user's. The answer is empty, but it says where the scan stopped.
        JsonElement first = await GetAsync(host, "api/v1/events?limit=2");
        Assert.Empty(first.GetProperty("items").EnumerateArray());
        string next = first.GetProperty("next").GetString()!;

        JsonElement second = await GetAsync(host, $"api/v1/events?limit=2&before={next}");
        Assert.Equal(["gate"], Cameras(second));
        Assert.False(second.TryGetProperty("next", out _));
    }

    [Fact]
    public async Task A_full_page_and_the_end_of_the_log_carry_no_next()
    {
        await using ControlHostFixture host = await SignedInAsync();
        Raise(host, SystemEventKinds.CameraOffline, "gate");
        Raise(host, SystemEventKinds.CameraOffline, "yard");

        Assert.False((await GetAsync(host, "api/v1/events?limit=2")).TryGetProperty("next", out _));
        Assert.False((await GetAsync(host, "api/v1/events")).TryGetProperty("next", out _));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=501")]
    [InlineData("limit=many")]
    [InlineData("from=yesterday")]
    [InlineData("camera=Not%20An%20Id")]
    public async Task A_bad_query_is_a_validation_problem(string query)
    {
        await using ControlHostFixture host = await SignedInAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/events?" + query);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(Problems.Validation, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_list_needs_a_session()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/events");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_event_stream_sends_a_change_the_user_may_see_and_leaves_out_one_they_may_not()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        using WebSocket socket = await StreamAsync(host);

        Raise(host, SystemEventKinds.CameraOffline, "yard");
        Raise(host, SystemEventKinds.StorageProblem, null, "disk-too-slow");
        BoxEvent gate = Raise(host, SystemEventKinds.CameraOffline, "gate");

        // Changes arrive in the order they were made, so the first to arrive being the gate's means the two before it were left out.
        JsonElement message = await NextAsync(socket);
        Assert.Equal("event", message.GetProperty("type").GetString());
        JsonElement sent = message.GetProperty("event");
        Assert.Equal((gate.Id, "gate", "camera_offline", "warning"), (sent.GetProperty("id").GetString(), sent.GetProperty("cameraId").GetString(), sent.GetProperty("kind").GetString(), sent.GetProperty("severity").GetString()));

        // An update and an end of an event the user may see are sent too.
        host.Services.GetRequiredService<OpenEvents>().Close(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera");
        JsonElement ended = (await NextAsync(socket)).GetProperty("event");
        Assert.Equal(JsonValueKind.String, ended.GetProperty("end").ValueKind);
        Task<WebSocketReceiveResult> more = socket.ReceiveAsync(new byte[1024], CancellationToken.None);
        await Assert.ThrowsAsync<TimeoutException>(() => more.WaitAsync(TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task Everyones_stream_gets_the_recorder_not_answering()
    {
        await using ControlHostFixture host = await SignedInAsync(ViewOnlyOfGate);
        using WebSocket socket = await StreamAsync(host);

        Raise(host, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error);

        JsonElement sent = (await NextAsync(socket)).GetProperty("event");
        Assert.Equal("recorder_unreachable", sent.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task An_admins_stream_gets_the_events_of_the_whole_box()
    {
        await using ControlHostFixture host = await SignedInAsync();
        using WebSocket socket = await StreamAsync(host);

        Raise(host, SystemEventKinds.RecorderUnreachable, null, "recorder", EventSeverity.Error);

        JsonElement sent = (await NextAsync(socket)).GetProperty("event");
        Assert.Equal(("recorder_unreachable", "error", JsonValueKind.Null), (sent.GetProperty("kind").GetString(), sent.GetProperty("severity").GetString(), sent.GetProperty("cameraId").ValueKind));
    }

    [Fact]
    public async Task The_event_stream_closes_when_the_users_session_ends()
    {
        await using ControlHostFixture host = await SignedInAsync();
        using WebSocket socket = await StreamAsync(host);
        using (var signOut = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session"))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(signOut)).StatusCode);
        }

        WebSocketReceiveResult closed = await socket.ReceiveAsync(new byte[64], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(((WebSocketCloseStatus)VideoRelay.SessionEndedCode, "session ended"), (closed.CloseStatus, closed.CloseStatusDescription));
    }

    [Fact]
    public void A_stream_says_it_is_alive_every_20_seconds_so_the_browser_can_tell_a_half_open_socket()
    {
        // A socket that stays open but carries nothing must not look alive. The page treats 45 s of silence as dead.
        using var harness = new LogsHarness();
        var admin = new Principal(User.Admin("admin-1"));
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(DateTimeOffset.Parse("2026-11-25T12:00:00Z", CultureInfo.InvariantCulture));
        using var feed = new EventStreamFeed(harness.Bus, admin, new JsonSerializerOptions(JsonSerializerDefaults.Web), EventsApi.StreamQueueLength, () => { }, time: time);

        time.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(0, feed.Messages.Count);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(feed.Messages.TryRead(out byte[]? first));
        Assert.Equal("""{"type":"heartbeat"}""", Encoding.UTF8.GetString(first));

        time.Advance(EventsApi.StreamHeartbeat);
        Assert.Equal(1, feed.Messages.Count);
        Assert.Equal(TimeSpan.FromSeconds(20), EventsApi.StreamHeartbeat);
    }
    [Fact]
    public async Task A_stream_whose_queue_of_256_messages_fills_is_marked_too_slow_and_told_once()
    {
        using var harness = new LogsHarness();
        var admin = new Principal(User.Admin("admin-1"));
        var overflowed = new TaskCompletionSource();
        int told = 0;
        using var feed = new EventStreamFeed(harness.Bus, admin, new JsonSerializerOptions(JsonSerializerDefaults.Web), EventsApi.StreamQueueLength, () =>
        {
            Interlocked.Increment(ref told);
            overflowed.TrySetResult();
        });

        // Nobody reads the feed.
        for (int n = 0; n < EventsApi.StreamQueueLength + 40; n++)
        {
            harness.Bus.Publish(new EventChange(LogsHarness.Event($"{n:d28}", LogsHarness.Start, null, $"cam-{n}"), EventPhase.Started));
        }

        await overflowed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(feed.TooSlow);
        Assert.Equal(1, told);
        Assert.Equal(256, feed.Messages.Count);
    }

    [Fact]
    public async Task The_event_stream_refuses_a_cross_site_upgrade_and_a_request_that_is_not_one()
    {
        await using ControlHostFixture host = await SignedInAsync();

        Exception crossSite = await Assert.ThrowsAnyAsync<Exception>(() => StreamAsync(host, origin: "http://other.example"));
        using HttpResponseMessage plain = await host.Client.GetAsync("api/v1/events/stream");

        Assert.Contains("403", crossSite.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
    }

    [Fact]
    public async Task The_event_stream_needs_a_session()
    {
        await using ControlHostFixture host = await HostAsync();

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => StreamAsync(host));

        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_the_get_and_the_connect_twin_of_the_stream_state_the_same_action()
    {
        await using ControlHostFixture host = await HostAsync();
        var routes = host.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText == "api/v1/events/stream").ToList();

        Assert.Equal(2, routes.Count);
        Assert.All(routes, endpoint => Assert.Equal(Bullseye.Control.Domain.Access.AccessAction.UseApp, endpoint.Metadata.GetMetadata<Access.ActionMetadata>()?.Action));
        Assert.Contains(routes, endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods.Contains("CONNECT"));
    }

    [Fact]
    public async Task The_event_log_is_opened_beside_the_control_database()
    {
        await using ControlHostFixture host = await HostAsync();

        Assert.True(File.Exists(Path.Combine(host.DataDirectory, LogDatabase.FileName)));
        Assert.True(File.Exists(Path.Combine(host.DataDirectory, ControlDatabase.FileName)));
    }
}
