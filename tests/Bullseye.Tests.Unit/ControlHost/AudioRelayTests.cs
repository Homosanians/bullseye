using System.Net;
using System.Net.WebSockets;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Media;
using Bullseye.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host's live audio relay (Phase 1e, Task 5, D12): <c>devices/{id}/live/{stream}/audio</c>, for whoever may
/// watch the camera live, relayed to the media core's audio socket with a live ticket for the stream's <c>/audio</c> route.
/// </summary>
public sealed class AudioRelayTests
{
    private static readonly IPAddress BenAddress = IPAddress.Parse("192.0.2.32");

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        return host;
    }

    private static (WebSocket ForRelay, WebSocket Core) Pair()
    {
        var pipe = new DuplexPipe();
        return (WebSocket.CreateFromStream(pipe.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero }), WebSocket.CreateFromStream(pipe.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero }));
    }

    private static Task<WebSocket> SocketAsync(ControlHostFixture host, CookieContainer cookies, string path)
    {
        WebSocketClient client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = cookies.GetCookieHeader(host.BaseAddress);
            request.Headers.Origin = "http://bullseye.test";
        };
        return client.ConnectAsync(new Uri("ws://bullseye.test/api/v1/" + path), CancellationToken.None);
    }

    /// <summary>The live-only user <c>ben</c>, who may watch <c>gate</c> live and nothing else, signed in on a browser of his own.</summary>
    private static async Task<CookieContainer> BenAsync(ControlHostFixture host)
    {
        using HttpClient client = host.NewBrowser(BenAddress, out CookieContainer cookies);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, client);
        return cookies;
    }

    [Fact]
    public async Task A_live_only_user_may_listen_live()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        (string Camera, string Stream, string Codec, decimal From)? asked = null;
        host.Media.LiveAudio = (camera, stream, codec, from, _) =>
        {
            asked = (camera, stream, codec, from);
            return forRelay;
        };
        CookieContainer cookies = await BenAsync(host);

        using WebSocket browser = await SocketAsync(host, cookies, "devices/gate/live/sub/audio?codec=pass&from=1792310400123.456");
        await core.SendAsync("{\"type\":\"audio-init\",\"codec\":\"mp4a.40.2\"}"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        byte[] buffer = new byte[128];
        WebSocketReceiveResult text = await browser.ReceiveAsync(buffer, CancellationToken.None);

        Assert.Equal(("gate", "sub", "pass", 1792310400123.456m), asked);
        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"mp4a.40.2\"}", Encoding.UTF8.GetString(buffer, 0, text.Count));
        Assert.True(host.Services.GetRequiredService<MediaTickets>().Signer.TryRead(host.Media.LastTicket, out MediaTicket? ticket));
        Assert.Equal(("gate", "sub/audio", MediaTicket.UseLive), (ticket.CameraId, ticket.Stream, ticket.Use));

        // The media core's close code reaches the browser.
        await core.CloseOutputAsync((WebSocketCloseStatus)4005, null, CancellationToken.None);
        WebSocketReceiveResult close = await browser.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal((WebSocketCloseStatus)4005, close.CloseStatus);
    }

    [Fact]
    public async Task A_user_without_live_on_the_camera_is_refused()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        bool opened = false;
        host.Media.LiveAudio = (_, _, _, _, _) =>
        {
            opened = true;
            return forRelay;
        };
        CookieContainer cookies = await BenAsync(host);
        using HttpClient nobodyClient = host.NewBrowser(IPAddress.Parse("192.0.2.33"), out CookieContainer nobody);
        await new ScopedUser("nina", Role.Viewer, Permissions.Live, CameraScope.None, CameraScope.None).SignInAsync(host, nobodyClient);

        Exception outside = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, cookies, "devices/yard/live/sub/audio?codec=pass&from=0"));
        Exception noCamera = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, nobody, "devices/gate/live/sub/audio?codec=pass&from=0"));

        Assert.Contains("403", outside.Message, StringComparison.Ordinal);
        Assert.Contains("403", noCamera.Message, StringComparison.Ordinal);
        Assert.False(opened);
    }

    [Theory]
    [InlineData("devices/gate/live/sub/audio?codec=mp3&from=0", "422")]
    [InlineData("devices/gate/live/sub/audio?codec=flac&from=0", "422")]
    [InlineData("devices/gate/live/sub/audio?codec=aac&from=0", "422")]
    [InlineData("devices/gate/live/sub/audio?codec=pass", "422")]
    [InlineData("devices/gate/live/sub/audio?codec=pass&from=-1", "422")]
    [InlineData("devices/gate/live/third/audio?codec=pass&from=0", "404")]
    [InlineData("devices/nowhere/live/sub/audio?codec=pass&from=0", "404")]
    public async Task A_request_the_media_core_could_not_use_is_refused_before_it_is_asked(string path, string status)
    {
        await using ControlHostFixture host = await HostAsync();
        bool opened = false;
        host.Media.LiveAudio = (_, _, _, _, _) =>
        {
            opened = true;
            throw new MediaUnavailableException();
        };

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, host.Cookies, path));

        Assert.Contains(status, refused.Message, StringComparison.Ordinal);
        Assert.False(opened);
    }
}
