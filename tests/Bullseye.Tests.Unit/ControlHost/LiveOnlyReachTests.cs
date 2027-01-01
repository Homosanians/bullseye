using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The gate line: a user who may only watch live reaches no recorded footage by any route. The routes are enumerated from the
/// host's endpoints, so a route added later is covered without anyone remembering to list it.
/// </summary>
public sealed class LiveOnlyReachTests(ITestOutputHelper output)
{
    private static readonly IPAddress BenAddress = IPAddress.Parse("192.0.2.31");

    private static readonly CameraScope GateOnly = CameraScope.NoneExcept("gate");

    /// <summary>The host with the cameras <c>gate</c> and <c>yard</c>, one segment of <c>gate</c> in the media core, and the admin signed in on <see cref="ControlHostFixture.Client"/>.</summary>
    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Media.Segments = _ => new Wire.SegmentsReply { Segments = { new Wire.Segment { StartUnixMs = long.Parse(RouteRequests.SegmentStart, System.Globalization.CultureInfo.InvariantCulture), DurationMs = 1000, SizeBytes = 4 } } };
        await host.SignInAsync();
        return host;
    }

    /// <summary>Makes the live-only user <c>ben</c> (cameras: gate) and signs a browser of his own in.</summary>
    private static async Task<(HttpClient Client, System.Net.CookieContainer Cookies, string Id)> BenAsync(ControlHostFixture host)
    {
        HttpClient client = host.NewBrowser(BenAddress, out System.Net.CookieContainer cookies);
        string id = await new ScopedUser("ben", Role.Viewer, Permissions.Live, GateOnly, CameraScope.None).SignInAsync(host, client);
        return (client, cookies, id);
    }

    private static Task<WebSocket> SocketAsync(ControlHostFixture host, System.Net.CookieContainer cookies, string path)
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = cookies.GetCookieHeader(host.BaseAddress);
            request.Headers.Origin = "http://bullseye.test";
        };
        return client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/" + path), CancellationToken.None);
    }

    private static (WebSocket ForRelay, WebSocket Core) Pair()
    {
        var pipe = new DuplexPipe();
        return (WebSocket.CreateFromStream(pipe.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero }), WebSocket.CreateFromStream(pipe.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero }));
    }

    private static bool IsFootageRoute(RouteEndpoint route) =>
        route.Metadata.GetMetadata<Footage.ServesFootageMetadata>() is not null
        || (route.Metadata.GetMetadata<Access.ActionMetadata>() is { } stated && Footage.PlaybackActions.Contains(stated.Action));

    private static bool ForPrograms(RouteEndpoint route) => route.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>() is not null;

    [Fact]
    public async Task A_live_only_user_is_refused_every_route_that_serves_footage()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient ben, _, _) = await BenAsync(host);

        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host).Where(IsFootageRoute).Where(route => RouteRequests.MethodOf(route) != "CONNECT")];
        List<string> tried = [];
        foreach (RouteEndpoint route in routes)
        {
            using HttpRequestMessage request = RouteRequests.RequestFor(route, "gate");
            using HttpResponseMessage response = await ben.SendAsync(request);
            tried.Add(RouteRequests.KeyOf(route));

            // The routes for programs let no session in at all.
            HttpStatusCode refused = ForPrograms(route) ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
            Assert.True(response.StatusCode == refused, $"{RouteRequests.KeyOf(route)} answered {(int)response.StatusCode} to a live-only user");
        }

        foreach (string key in tried)
        {
            output.WriteLine(key);
        }

        Assert.NotEmpty(tried);
        Assert.Contains("GET api/v1/devices/{id}/recordings/{stream}/{start:long}.mp4", tried);
        Assert.Contains("GET api/v1/devices/{id}/coverage", tried);
        Assert.Contains("GET api/v1/devices/{id}/segments", tried);
        Assert.Contains("GET api/integration/v1/events/{id}/image", tried);
        Assert.Contains("GET api/integration/v1/cameras/{id}/image", tried);
    }

    /// <summary>
    /// The routes that serve footage under an id that is not a camera's, and so decide on Playback in the handler, from the camera of
    /// what the id names: the walk above cannot reach them with a camera id, so each is listed here with a real item.
    /// </summary>
    private static readonly string[] HandlerCheckedFootage = ["GET api/v1/objects/{id}/best-frame"];

    [Fact]
    public async Task A_live_only_user_is_refused_every_footage_route_that_decides_in_its_handler()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient ben, _, _) = await BenAsync(host);
        string gateObject = ObjectsApiTests.Object(host, "gate", 1);
        string[] served = [.. RouteRequests.ApiRoutes(host).Select(RouteRequests.KeyOf)];

        foreach (string key in HandlerCheckedFootage)
        {
            Assert.Contains(key, served);
            using HttpResponseMessage response = await ben.GetAsync(key["GET ".Length..].Replace("{id}", gateObject, StringComparison.Ordinal));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{key} answered {(int)response.StatusCode} to a live-only user: {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Every_route_that_serves_footage_states_an_action_that_needs_playback()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        RouteEndpoint[] marked = [.. RouteRequests.ApiRoutes(host).Where(route => route.Metadata.GetMetadata<Footage.ServesFootageMetadata>() is not null)];

        Assert.NotEmpty(marked);
        foreach (RouteEndpoint route in marked)
        {
            bool needsPlayback = route.Metadata.GetMetadata<Access.ActionMetadata>() is { } stated && Footage.PlaybackActions.Contains(stated.Action);

            // A program's token states what it needs in the same words.
            needsPlayback |= route.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>()?.Action is { } forToken && Footage.PlaybackActions.Contains(forToken);
            needsPlayback |= route.Metadata.GetMetadata<TokenGate.ModuleRouteMetadata>()?.Action is { } forModule && Footage.PlaybackActions.Contains(forModule);

            // A shared route is open on purpose and says so with SharedRouteMetadata: its proof is the share token, not a session.
            bool sharedAndOpen = route.Metadata.GetMetadata<Access.OpenRouteMetadata>() is not null && route.Metadata.GetMetadata<Footage.SharedRouteMetadata>() is not null;
            Assert.True(needsPlayback || sharedAndOpen, $"{RouteRequests.KeyOf(route)} serves footage and must state an action that needs Playback");
        }
    }

    [Fact]
    public async Task The_http2_twin_of_every_socket_route_states_the_same_action()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        RouteEndpoint[] routes = RouteRequests.ApiRoutes(host);

        RouteEndpoint[] twins = [.. routes.Where(route => RouteRequests.MethodOf(route) == "CONNECT")];

        Assert.NotEmpty(twins);
        foreach (RouteEndpoint twin in twins)
        {
            RouteEndpoint get = Assert.Single(routes, route => RouteRequests.MethodOf(route) == "GET" && RouteRequests.PathOf(route) == RouteRequests.PathOf(twin));
            Assert.Equal(get.Metadata.GetMetadata<Access.ActionMetadata>(), twin.Metadata.GetMetadata<Access.ActionMetadata>());

            // A program's socket states what its token needs instead: no session opens it.
            Assert.Equal(get.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>(), twin.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>());
            TokenGate.ModuleRouteMetadata? forModules = twin.Metadata.GetMetadata<TokenGate.ModuleRouteMetadata>();
            Assert.Equal(get.Metadata.GetMetadata<TokenGate.ModuleRouteMetadata>(), forModules);
            Assert.True(forModules is not null || twin.Metadata.GetMetadata<Access.ActionMetadata>() is not null || twin.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>()?.Action is not null);
        }
    }

    [Fact]
    public async Task A_live_only_user_can_watch_live_on_a_camera_in_scope_and_not_outside_it()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Live = (_, _, _) => forRelay;
        (_, System.Net.CookieContainer cookies, _) = await BenAsync(host);

        using WebSocket inScope = await SocketAsync(host, cookies, "devices/gate/live/sub");
        Exception outside = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, cookies, "devices/yard/live/sub"));

        Assert.Equal(WebSocketState.Open, inScope.State);
        Assert.Contains("403", outside.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_a_users_permissions_closes_their_open_live_socket()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Live = (_, _, _) => forRelay;
        (_, System.Net.CookieContainer cookies, string id) = await BenAsync(host);
        using WebSocket socket = await SocketAsync(host, cookies, "devices/gate/live/sub");

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { viewScope = new { kind = "noneExcept", cameras = Array.Empty<string>() } }) };
        using HttpResponseMessage changed = await host.Client.SendAsync(patch);
        changed.EnsureSuccessStatusCode();

        Assert.True(await ClosesAsync(socket), "the live socket stayed open after the user's permissions changed");
    }

    [Fact]
    public async Task Deleting_a_user_closes_their_open_live_socket()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Live = (_, _, _) => forRelay;
        (_, System.Net.CookieContainer cookies, string id) = await BenAsync(host);
        using WebSocket socket = await SocketAsync(host, cookies, "devices/gate/live/sub");

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"api/v1/users/{id}");
        deleted.EnsureSuccessStatusCode();

        Assert.True(await ClosesAsync(socket), "the live socket stayed open after the user was deleted");
    }

    /// <summary>True when the socket is closed by the host soon after (the in-memory transport says so with a close message or an abort).</summary>
    private static async Task<bool> ClosesAsync(WebSocket socket)
    {
        try
        {
            byte[] buffer = new byte[256];
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, limit.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    return true;
                }
            }
        }
        catch (WebSocketException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [Fact]
    public async Task A_live_only_user_reaches_none_of_the_admin_routes()
    {
        await using ControlHostFixture host = await HostAsync();
        (HttpClient ben, _, _) = await BenAsync(host);
        AccessAction[] adminActions = [AccessAction.ManageUsers, AccessAction.ChangeSystemSettings, AccessAction.ViewAudit];

        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host).Where(route => route.Metadata.GetMetadata<Access.ActionMetadata>() is { } stated && adminActions.Contains(stated.Action))];

        Assert.NotEmpty(routes);
        foreach (RouteEndpoint route in routes)
        {
            using HttpRequestMessage request = RouteRequests.RequestFor(route, "gate");
            using HttpResponseMessage response = await ben.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{RouteRequests.KeyOf(route)} answered {(int)response.StatusCode} to a live-only user");
        }
    }
}
