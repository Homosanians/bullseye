using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Media;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The socket relay on its own, over in-memory connections that hold up a writer as a socket's
/// buffers do (<see cref="DuplexPipe"/>), on a clock the test moves. The four ends: the browser
/// and the relay's side of it, the relay's side of the media core and the media core.
/// </summary>
public sealed class VideoRelayTests : IAsyncDisposable
{
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly DuplexPipe _browserLine = new();
    private readonly DuplexPipe _coreLine = new();
    private readonly CancellationTokenSource _aborted = new();
    private readonly CancellationTokenSource _ending = new();

    public VideoRelayTests()
    {
        Browser = WebSocket.CreateFromStream(_browserLine.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero });
        ForBrowser = WebSocket.CreateFromStream(_browserLine.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        ForCore = WebSocket.CreateFromStream(_coreLine.Left, new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero });
        Core = WebSocket.CreateFromStream(_coreLine.Right, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
    }

    private WebSocket Browser { get; }

    private WebSocket ForBrowser { get; }

    private WebSocket ForCore { get; }

    private WebSocket Core { get; }

    public async ValueTask DisposeAsync()
    {
        Browser.Dispose();
        ForBrowser.Dispose();
        ForCore.Dispose();
        Core.Dispose();
        _aborted.Dispose();
        _ending.Dispose();
        await Task.CompletedTask;
    }

    /// <summary>The relay, and what the route does after it: its two sockets are let go of, which ends their connections.</summary>
    private async Task<RelayOutcome> Pump()
    {
        try
        {
            return await VideoRelay.PumpAsync(ForBrowser, ForCore, _time, _aborted.Token, _ending.Token);
        }
        finally
        {
            ForBrowser.Dispose();
            ForCore.Dispose();
        }
    }

    /// <summary>
    /// The media core's end lets go of its connection, as the media core's host does when a session
    /// is over. The relay's side is a client, which waits up to a second for that after a close.
    /// </summary>
    private void CoreLetsGo() => Core.Dispose();

    /// <summary>One whole message, however many parts it came in.</summary>
    private static async Task<(WebSocketMessageType Type, byte[] Bytes, int Parts)> ReceiveMessageAsync(WebSocket socket)
    {
        using var message = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int parts = 0;
        while (true)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            parts++;
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return (WebSocketMessageType.Close, [], parts);
            }

            message.Write(buffer, 0, received.Count);
            if (received.EndOfMessage)
            {
                return (received.MessageType, message.ToArray(), parts);
            }
        }
    }

    [Fact]
    public async Task Messages_go_through_both_ways_byte_for_byte_and_as_the_kind_they_were()
    {
        Task<RelayOutcome> relay = Pump();
        byte[] keyframe = RandomNumberGenerator.GetBytes(300_000);

        await Core.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"init\",\"codec\":\"avc1.64001F\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
        Task large = Core.SendAsync(keyframe, WebSocketMessageType.Binary, true, CancellationToken.None);
        (WebSocketMessageType Type, byte[] Bytes, int Parts) init = await ReceiveMessageAsync(Browser);
        (WebSocketMessageType Type, byte[] Bytes, int Parts) frame = await ReceiveMessageAsync(Browser);
        await large;

        // Whatever the browser sends reaches the media core too (it reads and drops it today).
        await Browser.SendAsync(new byte[] { 7, 8, 9 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        (WebSocketMessageType Type, byte[] Bytes, int Parts) up = await ReceiveMessageAsync(Core);

        Assert.Equal((WebSocketMessageType.Text, "{\"type\":\"init\",\"codec\":\"avc1.64001F\"}"), (init.Type, Encoding.UTF8.GetString(init.Bytes)));
        Assert.Equal(WebSocketMessageType.Binary, frame.Type);
        Assert.Equal(keyframe, frame.Bytes);
        Assert.Equal(WebSocketMessageType.Binary, up.Type);
        Assert.Equal(new byte[] { 7, 8, 9 }, up.Bytes);
        Assert.False(relay.IsCompleted);
    }

    [Theory]
    [InlineData(4001, "restarted")]
    [InlineData(4002, null)]
    [InlineData(4004, null)]
    [InlineData(1001, null)]
    public async Task The_media_cores_close_code_reaches_the_browser_unchanged_and_the_core_is_answered(int code, string? description)
    {
        Task<RelayOutcome> relay = Pump();

        await Core.CloseOutputAsync((WebSocketCloseStatus)code, description, CancellationToken.None);
        WebSocketReceiveResult atBrowser = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);
        // A client that answers a close waits for the other end to let go of the connection: not awaited until then.
        Task browserClosed = Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        WebSocketReceiveResult answer = await Core.ReceiveAsync(new byte[16], CancellationToken.None);
        WebSocketState core = Core.State;
        CoreLetsGo();
        RelayOutcome outcome = await relay;
        await browserClosed;

        // No reason and an empty one are the same bytes on the wire.
        Assert.Equal((WebSocketMessageType.Close, (WebSocketCloseStatus)code, description ?? string.Empty), (atBrowser.MessageType, atBrowser.CloseStatus, atBrowser.CloseStatusDescription));
        Assert.Equal((WebSocketMessageType.Close, (WebSocketCloseStatus)code), (answer.MessageType, answer.CloseStatus));
        Assert.Equal((RelayEnd.Core, code), (outcome.End, outcome.Code));
        Assert.Equal(WebSocketState.Closed, core);
    }

    [Fact]
    public async Task A_close_that_comes_right_after_the_upgrade_reaches_the_browser_as_it_is()
    {
        // The media core's "nothing to show yet": it accepts and closes at once, before a message.
        await Core.CloseOutputAsync((WebSocketCloseStatus)4004, null, CancellationToken.None);
        Task<RelayOutcome> relay = Pump();

        WebSocketReceiveResult atBrowser = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);
        Task browserClosed = Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Core.ReceiveAsync(new byte[16], CancellationToken.None);
        CoreLetsGo();
        await relay;
        await browserClosed;

        Assert.Equal((WebSocketCloseStatus)4004, atBrowser.CloseStatus);
    }

    [Fact]
    public async Task The_browsers_close_reaches_the_media_core_at_once_with_its_code()
    {
        Task<RelayOutcome> relay = Pump();

        await Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "tile hidden", CancellationToken.None);
        WebSocketReceiveResult atCore = await Core.ReceiveAsync(new byte[16], CancellationToken.None);
        WebSocketReceiveResult answer = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);
        await Core.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        RelayOutcome outcome = await relay;

        Assert.Equal((WebSocketCloseStatus.NormalClosure, "tile hidden"), (atCore.CloseStatus, atCore.CloseStatusDescription));
        Assert.Equal(WebSocketMessageType.Close, answer.MessageType);
        Assert.Equal((RelayEnd.Browser, 1000), (outcome.End, outcome.Code));
    }

    [Fact]
    public async Task A_browser_whose_connection_broke_has_the_media_cores_connection_dropped_at_once()
    {
        Task<RelayOutcome> relay = Pump();

        // What Kestrel says when the browser's connection goes: the request is aborted.
        await _aborted.CancelAsync();
        RelayOutcome outcome = await relay;
        Exception? atCore = await Record.ExceptionAsync(() => Core.ReceiveAsync(new byte[16], CancellationToken.None));

        Assert.Equal(RelayEnd.BrowserLost, outcome.End);
        Assert.IsAssignableFrom<WebSocketException>(atCore);
    }

    [Fact]
    public async Task A_browser_connection_that_breaks_while_being_read_is_seen_and_the_media_core_dropped()
    {
        Task<RelayOutcome> relay = Pump();

        _browserLine.Break();
        RelayOutcome outcome = await relay;

        Assert.Equal(RelayEnd.BrowserLost, outcome.End);
        Assert.Equal(WebSocketState.Aborted, ForCore.State);
    }

    [Fact]
    public async Task A_media_core_connection_that_breaks_tells_the_browser_going_away()
    {
        Task<RelayOutcome> relay = Pump();

        _coreLine.Break();
        WebSocketReceiveResult atBrowser = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);
        await Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        RelayOutcome outcome = await relay;

        Assert.Equal((WebSocketCloseStatus)VideoRelay.GoingAway, atBrowser.CloseStatus);
        Assert.Equal(RelayEnd.CoreLost, outcome.End);
    }

    [Fact]
    public async Task Ending_it_from_this_side_says_going_away_to_the_browser_and_a_normal_close_to_the_media_core()
    {
        Task<RelayOutcome> relay = Pump();

        await _ending.CancelAsync();
        WebSocketReceiveResult atBrowser = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);
        WebSocketReceiveResult atCore = await Core.ReceiveAsync(new byte[16], CancellationToken.None);
        Task browserClosed = Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Core.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        CoreLetsGo();
        RelayOutcome outcome = await relay;
        await browserClosed;

        Assert.Equal((WebSocketCloseStatus)VideoRelay.GoingAway, atBrowser.CloseStatus);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, atCore.CloseStatus);
        Assert.Equal((RelayEnd.Ended, VideoRelay.GoingAway), (outcome.End, outcome.Code));
    }

    [Fact]
    public async Task A_side_that_does_not_answer_a_close_is_dropped_after_the_close_time_limit()
    {
        Task<RelayOutcome> relay = Pump();

        await Core.CloseOutputAsync((WebSocketCloseStatus)4001, null, CancellationToken.None);
        WebSocketReceiveResult atBrowser = await Browser.ReceiveAsync(new byte[16], CancellationToken.None);

        // The browser never answers. Only the clock ends it.
        Assert.False(relay.IsCompleted);
        _time.Advance(VideoRelay.CloseTimeout);
        RelayOutcome outcome = await relay;

        Assert.Equal((WebSocketCloseStatus)4001, atBrowser.CloseStatus);
        Assert.Equal((RelayEnd.Core, 4001), (outcome.End, outcome.Code));
        Assert.Equal(WebSocketState.Aborted, ForBrowser.State);
    }

    [Fact]
    public async Task A_browser_that_reads_nothing_holds_up_the_media_core_and_nothing_piles_up_in_the_relay()
    {
        Task<RelayOutcome> relay = Pump();
        byte[] frame = new byte[16 * 1024];
        long sent = 0;

        // The media core sends until its own connection holds it up. Without backpressure through the
        // relay, every frame would go: the relay would read them all and keep them.
        var sending = Task.Run(async () =>
        {
            for (int i = 0; i < 4096; i++)
            {
                await Core.SendAsync(frame, WebSocketMessageType.Binary, true, CancellationToken.None);
                Interlocked.Add(ref sent, frame.Length);
            }
        });

        // The relay's write to the browser is held, and then the media core's write to the relay:
        // from then on nothing moves until the browser reads.
        await _browserLine.RightHeld();
        await _coreLine.RightHeld();

        // What the core got rid of: at most what the two connections hold and one part in the relay.
        long held = Interlocked.Read(ref sent);
        Assert.False(sending.IsCompleted);
        Assert.InRange(held, 0, (2 * DuplexPipe.PauseBytes) + (4 * frame.Length) + (64 * 1024));

        // The browser takes it after all: everything arrives, in order.
        long received = 0;
        byte[] buffer = new byte[64 * 1024];
        while (received < 4096L * frame.Length)
        {
            WebSocketReceiveResult part = await Browser.ReceiveAsync(buffer, CancellationToken.None);
            received += part.Count;
        }

        await sending;
        Assert.Equal(4096L * frame.Length, received);
        await Core.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Browser.ReceiveAsync(buffer, CancellationToken.None);
        Task browserClosed = Browser.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Core.ReceiveAsync(buffer, CancellationToken.None);
        CoreLetsGo();
        Assert.Equal(4096L * frame.Length, (await relay).BytesToBrowser);
        await browserClosed;
    }

    [Fact]
    public async Task A_browser_that_takes_nothing_for_the_send_time_limit_is_given_up_and_the_media_core_dropped()
    {
        Task<RelayOutcome> relay = Pump();
        byte[] frame = new byte[16 * 1024];
        var sending = Task.Run(async () =>
        {
            try
            {
                // An in-memory line whose reader went takes writes and drops them: stop when the relay has ended.
                while (!relay.IsCompleted)
                {
                    await Core.SendAsync(frame, WebSocketMessageType.Binary, true, CancellationToken.None);
                }
            }
            catch (Exception error) when (error is WebSocketException or IOException)
            {
                // Dropped by the relay.
            }
        });

        await _browserLine.RightHeld();
        await _coreLine.RightHeld();

        _time.Advance(VideoRelay.SendTimeout);
        RelayOutcome outcome = await relay;
        await sending;

        Assert.Equal(RelayEnd.BrowserLost, outcome.End);
        Assert.Equal(WebSocketState.Aborted, ForCore.State);
    }
}
