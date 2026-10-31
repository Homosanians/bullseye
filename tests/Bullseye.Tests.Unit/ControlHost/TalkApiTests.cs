using System.Net;
using System.Net.WebSockets;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Bullseye.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host's talk relay (Phase 1e, Task 18): <c>devices/{id}/talk</c>, for whoever may talk on the camera, relayed to the media
/// core's talk socket with a talk ticket; one <c>talk_refused</c> row for a refusal and never an <c>access_refused</c> one; the media
/// core's close codes reach the browser unchanged; a talk that sent its voice leaves one <c>talk_session</c> row.
/// </summary>
public sealed class TalkApiTests
{
    private static readonly IPAddress BenAddress = IPAddress.Parse("192.0.2.32");
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<LogServices>());
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        cameras.SaveAudioFacts("gate", new CameraAudioFacts(false, [], host.Time.GetUtcNow()) { Talk = TalkFacts.Backchannel("PCMA", 8000) });
        cameras.SaveAudioFacts("yard", new CameraAudioFacts(false, [], host.Time.GetUtcNow()) { Talk = TalkFacts.NotSupported });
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

    private static async Task<IReadOnlyList<StoredAudit>> RowsAsync(ControlHostFixture host)
    {
        await host.StopAsync();
        return [.. host.Services.GetRequiredService<AuditStore>().List(new AuditQuery(null, null, null, null, null, null, null, 1000)).Reverse()];
    }

    [Fact]
    public async Task A_user_who_may_not_talk_is_refused_with_one_talk_refused_row_and_no_access_refused_row()
    {
        await using ControlHostFixture host = await HostAsync();
        bool opened = false;
        host.Media.Talk = (_, _) =>
        {
            opened = true;
            throw new InvalidOperationException("never opened");
        };
        using HttpClient benClient = host.NewBrowser(BenAddress, out CookieContainer ben);
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, benClient);

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, ben, "devices/gate/talk"));

        Assert.Contains("403", refused.Message, StringComparison.Ordinal);
        Assert.False(opened);
        IReadOnlyList<StoredAudit> rows = await RowsAsync(host);
        StoredAudit row = Assert.Single(rows, row => row.Action == AuditActions.TalkRefused);
        Assert.Equal(("ben", "gate", "refused"), (row.ActorName, row.CameraId, row.Outcome));
        Assert.DoesNotContain(rows, row => row.Action == AuditActions.AccessRefused);
    }

    [Fact]
    public async Task A_second_talkers_4009_reaches_the_browser_unchanged_and_leaves_no_session_row()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Talk = (_, _) => forRelay;

        using WebSocket browser = await SocketAsync(host, host.Cookies, "devices/gate/talk");
        await core.CloseOutputAsync((WebSocketCloseStatus)4009, null, CancellationToken.None);
        WebSocketReceiveResult close = await browser.ReceiveAsync(new byte[64], CancellationToken.None).WaitAsync(Soon);
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        Assert.Equal((WebSocketCloseStatus)4009, close.CloseStatus);
        Assert.DoesNotContain(await RowsAsync(host), row => row.Action == AuditActions.TalkSession);
    }

    [Theory]
    [InlineData(4009)]
    [InlineData(4004)]
    public async Task A_second_talker_who_sends_frames_before_being_refused_leaves_no_session_row(int code)
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Talk = (_, _) => forRelay;

        // A browser sends at once; the frames reach the media core while it turns the talker away.
        using WebSocket browser = await SocketAsync(host, host.Cookies, "devices/gate/talk");
        await browser.SendAsync("{\"sampleRate\":16000}"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        await browser.SendAsync(new byte[640], WebSocketMessageType.Binary, true, CancellationToken.None);
        byte[] buffer = new byte[1024];
        await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await core.CloseOutputAsync((WebSocketCloseStatus)code, null, CancellationToken.None);
        WebSocketReceiveResult close = await browser.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => host.Logs.Text.Contains("talk of gate/talk ended", StringComparison.Ordinal), Soon), "the relay did not end");

        Assert.Equal((WebSocketCloseStatus)code, close.CloseStatus);
        Assert.DoesNotContain(await RowsAsync(host), row => row.Action == AuditActions.TalkSession);
    }

    [Fact]
    public async Task A_talk_whose_speaker_fails_after_it_was_accepted_leaves_one_session_row()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        host.Media.Talk = (_, _) => forRelay;

        using WebSocket browser = await SocketAsync(host, host.Cookies, "devices/gate/talk");
        await browser.SendAsync("{\"sampleRate\":16000}"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        await browser.SendAsync(new byte[640], WebSocketMessageType.Binary, true, CancellationToken.None);
        byte[] buffer = new byte[1024];
        await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        host.Time.Advance(TimeSpan.FromSeconds(4));
        await core.CloseOutputAsync((WebSocketCloseStatus)4010, null, CancellationToken.None);
        WebSocketReceiveResult close = await browser.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        Assert.True(SpinWait.SpinUntil(() => host.Logs.Text.Contains("talk of gate/talk ended", StringComparison.Ordinal), Soon), "the relay did not end");

        Assert.Equal((WebSocketCloseStatus)4010, close.CloseStatus);
        StoredAudit session = Assert.Single(await RowsAsync(host), row => row.Action == AuditActions.TalkSession);
        Assert.Equal("admin talked through gate for 4 s, over its ONVIF backchannel.", session.Description);
    }

    [Fact]
    public async Task A_talk_that_sent_its_voice_is_relayed_with_a_talk_ticket_and_leaves_one_session_row()
    {
        await using ControlHostFixture host = await HostAsync();
        (WebSocket forRelay, WebSocket core) = Pair();
        using WebSocket coreEnd = core;
        string? camera = null;
        host.Media.Talk = (id, _) =>
        {
            camera = id;
            return forRelay;
        };

        using WebSocket browser = await SocketAsync(host, host.Cookies, "devices/gate/talk");
        await browser.SendAsync("{\"sampleRate\":16000}"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        await browser.SendAsync(new byte[640], WebSocketMessageType.Binary, true, CancellationToken.None);
        byte[] buffer = new byte[1024];
        WebSocketReceiveResult first = await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        WebSocketReceiveResult frame = await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        host.Time.Advance(TimeSpan.FromSeconds(3));
        await browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);
        WebSocketReceiveResult told = await core.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        await core.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);
        await browser.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(WebSocketMessageType.Close, told.MessageType);
        Assert.True(SpinWait.SpinUntil(() => host.Logs.Text.Contains("talk of gate/talk ended", StringComparison.Ordinal), Soon), "the relay did not end");

        Assert.Equal((WebSocketMessageType.Text, WebSocketMessageType.Binary, 640), (first.MessageType, frame.MessageType, frame.Count));
        Assert.Equal("gate", camera);
        Assert.True(host.Services.GetRequiredService<MediaTickets>().Signer.TryRead(host.Media.LastTicket, out MediaTicket? ticket));
        Assert.Equal(("gate", MediaTicket.TalkStream, MediaTicket.UseTalk), (ticket!.CameraId, ticket.Stream, ticket.Use));
        StoredAudit session = Assert.Single(await RowsAsync(host), row => row.Action == AuditActions.TalkSession);
        Assert.Equal("admin talked through gate for 3 s, over its ONVIF backchannel.", session.Description);
    }

    [Fact]
    public async Task A_change_of_what_the_check_found_of_talk_moves_the_configuration_on_and_a_save_without_one_does_not()
    {
        await using ControlHostFixture host = await HostAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        ControlDatabase database = host.Services.GetRequiredService<ControlDatabase>();
        long before = database.ConfigVersion;

        cameras.SaveAudioFacts("gate", new CameraAudioFacts(true, [], host.Time.GetUtcNow()) { Talk = TalkFacts.Backchannel("PCMA", 8000) });
        long same = database.ConfigVersion;
        cameras.SaveAudioFacts("gate", new CameraAudioFacts(true, [], host.Time.GetUtcNow()) { Talk = TalkFacts.Backchannel("PCMA", 8000, "sub") });

        Assert.Equal(before, same);
        Assert.Equal(before + 1, database.ConfigVersion);
        Assert.Equal("sub", cameras.AllTalkFacts()["gate"].Stream);
        Assert.False(cameras.AllTalkFacts()["yard"].Supported);
    }

    [Fact]
    public async Task A_camera_that_takes_no_talk_is_not_found()
    {
        await using ControlHostFixture host = await HostAsync();
        bool opened = false;
        host.Media.Talk = (_, _) =>
        {
            opened = true;
            throw new InvalidOperationException("never opened");
        };

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => SocketAsync(host, host.Cookies, "devices/yard/talk"));

        Assert.Contains("404", refused.Message, StringComparison.Ordinal);
        Assert.False(opened);
    }
}
