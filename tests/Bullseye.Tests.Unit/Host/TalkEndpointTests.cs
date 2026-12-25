using System.Net;
using System.Net.WebSockets;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Host.Talk;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core's talk socket over the test server: the first message, the 640-byte frames, one talker per
/// camera, the 2 s idle end of a talk and the 5 s after the last frame that the way to the speaker stays open for the next press.
/// </summary>
public sealed class TalkEndpointTests : IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly byte[] SampleRate = "{\"sampleRate\":16000}"u8.ToArray();

    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly List<FakeSender> _senders = [];
    private readonly List<IAsyncDisposable> _owned = [];
    private MediaTicketSigner _tickets = null!;
    private WebApplication _app = null!;

    /// <summary>What a fake sender's sends wait for; null: they go through at once.</summary>
    private TaskCompletionSource? _cameraTakes;

    public async ValueTask DisposeAsync()
    {
        foreach (IAsyncDisposable owned in Enumerable.Reverse(_owned))
        {
            await owned.DisposeAsync();
        }
    }

    private static CoreTalk Backchannel(string address = "rtsp://192.0.2.40/cam1/main") =>
        new(CoreTalkMethod.Backchannel, new Uri(address), "PCMA", 8000, null, "viewer", "sim-password");

    /// <summary>A media core with the camera <c>porch</c> (taking <paramref name="talk"/>) and <c>shed</c> (taking none), and its talk socket.</summary>
    private async Task StartAsync(CoreTalk? talk, TimeProvider time, TalkSenderFactory? open = null)
    {
        var store = new FaultInjectingSegmentStore();
        var directory = new TempDirectory();
        CoreStream Stream() => new(StreamRole.Main, new Uri("rtsp://192.0.2.40/cam1/main"), TimeSpan.FromSeconds(20), Recorded: false);
        var porch = new CoreCamera("porch", null, null, [Stream()], CoreConfiguration.DefaultRetention) { Talk = talk };
        var shed = new CoreCamera("shed", null, null, [Stream()], CoreConfiguration.DefaultRetention);
        var core = new MediaCore("volume", CoreConfiguration.Empty with { Version = 1, Cameras = [porch, shed] }, store, new RecordedLogFactory(_log), time, static () => 0, new MediaCoreOptions());
        _tickets = new MediaTicketSigner(TicketKey, time);
        var lines = new TalkLines(open ?? Fake, time, _log);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(core).AddSingleton<ISegmentStore>(store).AddSingleton(_tickets).AddSingleton(lines).AddSingleton(time);
        _app = builder.Build();
        _app.UseWebSockets();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _owned.Add(core);
        _owned.Add(lines);
        _owned.Add(_app);
        _owned.Add(new Disposing(directory.Dispose));
    }

    /// <summary>What the fake's opening waits for; null: it opens at once.</summary>
    private TaskCompletionSource? _speakerOpens;
    private int _openings;

    private async Task<IBackchannelSender> Fake(string camera, CoreTalk talk, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _openings);
        if (_speakerOpens is { } opens)
        {
            await opens.Task.WaitAsync(cancellation);
        }

        var sender = new FakeSender(() => _cameraTakes?.Task ?? Task.CompletedTask);
        lock (_senders)
        {
            _senders.Add(sender);
        }

        return sender;
    }

    private FakeSender[] Senders()
    {
        lock (_senders)
        {
            return [.. _senders];
        }
    }

    private async Task<WebSocket> ConnectAsync(string camera = "porch")
    {
        WebSocketClient client = _app.GetTestServer().CreateWebSocketClient();
        string ticket = _tickets.Issue(camera, MediaTicket.TalkStream, MediaTicket.UseTalk, TimeSpan.FromMinutes(5));
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + ticket;
        return await client.ConnectAsync(new Uri($"ws://media.test/talk/{camera}"), CancellationToken.None).WaitAsync(Soon);
    }

    private static Task SendAsync(WebSocket socket, byte[] message, WebSocketMessageType type = WebSocketMessageType.Binary) =>
        socket.SendAsync(message, type, endOfMessage: true, CancellationToken.None).WaitAsync(Soon);

    /// <summary>The close the media core sent; answered, as a browser does.</summary>
    private static async Task<WebSocketCloseStatus?> ClosedWithAsync(WebSocket socket)
    {
        byte[] buffer = new byte[1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Soon);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);
                }
                catch (Exception error) when (error is WebSocketException or TimeoutException)
                {
                    // The media core stopped waiting for the answer and dropped the connection: the close it sent is what counts.
                }

                return result.CloseStatus;
            }
        }
    }

    /// <summary>The camera's talk, waited for: the server claims it only after it has accepted the socket.</summary>
    private TalkLine ClaimedLine(string camera)
    {
        TalkLines lines = _app.Services.GetRequiredService<TalkLines>();
        TalkLine? line = null;
        Until(() => (line = lines.Find(camera))?.Claimed == true, "the talk was not claimed");
        return line!;
    }

    private static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, Soon), what);

    [Fact]
    public async Task A_second_talker_on_the_same_camera_is_refused_with_4009()
    {
        await StartAsync(Backchannel(), _time);
        using WebSocket first = await ConnectAsync();
        await SendAsync(first, SampleRate, WebSocketMessageType.Text);
        ClaimedLine("porch");

        using WebSocket second = await ConnectAsync();
        Task<WebSocketCloseStatus?> secondClosed = ClosedWithAsync(second);
        using WebSocket elsewhere = await ConnectAsync("shed");
        Task<WebSocketCloseStatus?> elsewhereClosed = ClosedWithAsync(elsewhere);

        Assert.Equal((WebSocketCloseStatus)TalkEndpoint.CloseBusy, await secondClosed);
        Assert.Equal((WebSocketCloseStatus)TalkEndpoint.CloseNoTalk, await elsewhereClosed);
        Assert.Equal(WebSocketState.Open, first.State);
    }

    [Theory]
    [InlineData(639)]
    [InlineData(641)]
    [InlineData(1280)]
    public async Task A_frame_that_is_not_640_bytes_ends_the_session(int length)
    {
        await StartAsync(Backchannel(), _time);
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);
        await SendAsync(socket, new byte[TalkEncoder.FrameBytes]);

        await SendAsync(socket, new byte[length]);

        Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, await ClosedWithAsync(socket));
        Assert.Single(Assert.Single(Senders()).Frames);
    }

    [Theory]
    [InlineData("{\"sampleRate\":48000}", true)]
    [InlineData("not json", true)]
    [InlineData("{\"sampleRate\":16000}", false)]
    public async Task A_first_message_that_is_not_the_sample_rate_as_text_ends_the_session(string first, bool text)
    {
        await StartAsync(Backchannel(), _time);
        using WebSocket socket = await ConnectAsync();

        await SendAsync(socket, System.Text.Encoding.UTF8.GetBytes(first), text ? WebSocketMessageType.Text : WebSocketMessageType.Binary);

        Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, await ClosedWithAsync(socket));
        Assert.Empty(Senders());
    }

    [Fact]
    public async Task A_talk_socket_idle_for_two_seconds_is_closed_and_the_backchannel_torn_down()
    {
        await StartAsync(Backchannel(), _time);
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);
        await SendAsync(socket, new byte[TalkEncoder.FrameBytes]);
        Until(() => Senders() is [{ Frames.Count: 1 }], "the frame did not reach the camera");
        await _time.UntilAsync(time => time.ActiveTimers == 1);

        _time.Advance(TalkEndpoint.Idle - TimeSpan.FromMilliseconds(1));
        Assert.Equal(WebSocketState.Open, socket.State);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(WebSocketCloseStatus.NormalClosure, await ClosedWithAsync(socket));
        FakeSender sender = Assert.Single(Senders());
        Assert.False(sender.Disposed);

        // The backchannel closes 5 s after the last frame: 3 s after the idle close.
        TalkLine line = _app.Services.GetRequiredService<TalkLines>().Find("porch")!;
        Until(() => !line.Claimed, "the talker kept the line");
        _time.Advance(TalkLines.Linger - TalkEndpoint.Idle - TimeSpan.FromMilliseconds(1));
        Assert.False(sender.Disposed);
        _time.Advance(TimeSpan.FromMilliseconds(1));
        Until(() => sender.Disposed, "the backchannel was not torn down 5 s after the last frame");
        Assert.False(line.IsOpen);
    }

    [Fact]
    public async Task A_second_press_within_five_seconds_reuses_the_session()
    {
        await StartAsync(Backchannel(), _time);
        using (WebSocket first = await ConnectAsync())
        {
            await SendAsync(first, SampleRate, WebSocketMessageType.Text);
            await SendAsync(first, new byte[TalkEncoder.FrameBytes]);
            Until(() => Senders() is [{ Frames.Count: 1 }], "the first press did not reach the camera");
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);
        }

        TalkLine line = _app.Services.GetRequiredService<TalkLines>().Find("porch")!;
        Until(() => !line.Claimed, "the first talker kept the line");
        _time.Advance(TalkLines.Linger - TimeSpan.FromSeconds(1));

        using WebSocket second = await ConnectAsync();
        await SendAsync(second, SampleRate, WebSocketMessageType.Text);
        await SendAsync(second, new byte[TalkEncoder.FrameBytes]);

        Until(() => Senders() is [{ Frames.Count: 2 }], "the second press did not reach the camera on the same session");
        Assert.Equal(1, line.Opened);

        // The timer of the first press is gone: the second press's frames keep the session.
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(Assert.Single(Senders()).Disposed);
    }

    [Fact]
    public async Task A_camera_that_takes_frames_slowly_has_the_oldest_dropped_and_never_more_than_a_few_waiting()
    {
        await StartAsync(Backchannel(), _time);
        _cameraTakes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);

        // The speaker opens on the first frame, and then takes nothing more for a while.
        await SendAsync(socket, new byte[TalkEncoder.FrameBytes]);
        TalkLine line = ClaimedLine("porch");
        Until(() => line.IsOpen, "the speaker did not open");
        for (int i = 1; i < 40; i++)
        {
            await SendAsync(socket, new byte[TalkEncoder.FrameBytes]);
        }

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);

        // Every frame was read while the camera took none past the first: only then does it take them.
        Until(() => _log.Lines.Any(line => line.Message.Contains("read to its end after 40 frame(s)", StringComparison.Ordinal)), "the socket was not read to its end");
        _cameraTakes.SetResult();

        Until(() => _log.Lines.Any(line => line.Message.Contains("a talk ended", StringComparison.Ordinal)), "the talk did not end");
        int taken = Assert.Single(Senders()).Frames.Count;
        Assert.Equal(1 + TalkEndpoint.QueuedFrames, taken);
        LoggedLine ended = _log.Lines.Single(line => line.Message.Contains("a talk ended", StringComparison.Ordinal));
        Assert.Equal(40L, ended.Properties["Frames"]);
        Assert.Equal(40L - taken, ended.Properties["Dropped"]);
    }

    [Theory]
    [InlineData(30, 0)]
    [InlineData(1 + TalkEndpoint.OpeningFrames + 10, 10)]
    public async Task Speech_sent_while_the_speaker_opens_is_held_and_sent_in_order(int count, int dropped)
    {
        await StartAsync(Backchannel(), _time);
        _speakerOpens = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);
        byte[][] frames = [.. Enumerable.Range(0, count).Select(Level)];

        // The first frame starts the opening; the rest come while it is under way, up to 1 s of them held.
        await SendAsync(socket, frames[0]);
        Until(() => Volatile.Read(ref _openings) == 1, "the speaker did not start to open");
        foreach (byte[] frame in frames.Skip(1))
        {
            await SendAsync(socket, frame);
        }

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);
        Until(() => _log.Lines.Any(line => line.Message.Contains($"read to its end after {count} frame(s)", StringComparison.Ordinal)), "the socket was not read to its end");
        _speakerOpens.SetResult();

        Until(() => _log.Lines.Any(line => line.Message.Contains("a talk ended", StringComparison.Ordinal)), "the talk did not end");

        // The frames kept are the newest, in the order they were spoken: each frame's level is in its last code word.
        var encoder = new TalkEncoder("PCMA", 8000);
        byte[] codes = [.. frames.Select(frame => encoder.Encode(frame)[^1])];
        byte[] expected = [codes[0], .. codes.Skip(1 + dropped)];
        Assert.Equal(expected, Assert.Single(Senders()).Last);
        Assert.Equal((long)dropped, _log.Lines.Single(line => line.Message.Contains("a talk ended", StringComparison.Ordinal)).Properties["Dropped"]);
    }

    /// <summary>A frame of one level, which the frame's number sets.</summary>
    private static byte[] Level(int frame)
    {
        byte[] pcm = new byte[TalkEncoder.FrameBytes];
        short level = (short)((frame % 60) * 500);
        for (int i = 0; i < TalkEncoder.FrameSamples; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), level);
        }

        return pcm;
    }

    [Fact]
    public async Task A_speaker_that_cannot_be_reached_after_the_talk_was_taken_ends_it_with_4010()
    {
        await StartAsync(Backchannel(), _time, (_, _, _) => throw new IOException("unreachable"));
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);
        await SendAsync(socket, new byte[TalkEncoder.FrameBytes]);

        Assert.Equal((WebSocketCloseStatus)TalkEndpoint.CloseSpeakerLost, await ClosedWithAsync(socket));
    }

    [Fact]
    public async Task A_ticket_for_another_use_or_camera_is_refused_before_the_upgrade()
    {
        await StartAsync(Backchannel(), _time);
        WebSocketClient client = _app.GetTestServer().CreateWebSocketClient();
        string live = _tickets.Issue("porch", MediaTicket.TalkStream, MediaTicket.UseLive, TimeSpan.FromMinutes(5));
        client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + live;

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(new Uri("ws://media.test/talk/porch"), CancellationToken.None));

        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Senders());
    }

    [Fact]
    public async Task A_tone_sent_on_the_talk_socket_reaches_a_backchannel_speaker_at_one_kilohertz()
    {
        await using var camera = new BackchannelResponder("viewer", "sim-password", "127.0.0.1", 9);
        camera.Start(IPAddress.Loopback, 0);
        await StartAsync(Backchannel($"rtsp://127.0.0.1:{camera.Port}/cam1/main"), TimeProvider.System, TalkLines.Senders(() => null, TimeProvider.System, _log));
        using WebSocket socket = await ConnectAsync();
        await SendAsync(socket, SampleRate, WebSocketMessageType.Text);
        foreach (byte[] frame in TalkTone.Frames(50))
        {
            await SendAsync(socket, frame);
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).WaitAsync(Soon);

        Until(() => camera.Speaker.Read().Samples >= 8000, "the tone did not reach the speaker");
        Assert.InRange(camera.Speaker.Read().Power1k, 0.8 * TalkTone.Power, 1.2 * TalkTone.Power);
        Assert.Equal(1, camera.Connections);
    }

    /// <summary>A way to a speaker that keeps what it is sent.</summary>
    private sealed class FakeSender(Func<Task> cameraTakes) : IBackchannelSender
    {
        private readonly List<int> _frames = [];
        private readonly List<byte> _last = [];
        private int _disposed;

        /// <summary>The last code word of each frame it took, in order.</summary>
        public byte[] Last
        {
            get
            {
                lock (_frames)
                {
                    return [.. _last];
                }
            }
        }

        public IReadOnlyList<int> Frames
        {
            get
            {
                lock (_frames)
                {
                    return [.. _frames];
                }
            }
        }

        public bool Disposed => Volatile.Read(ref _disposed) != 0;

        public async ValueTask SendAsync(ReadOnlyMemory<byte> encoded, CancellationToken cancellationToken)
        {
            await cameraTakes();
            lock (_frames)
            {
                _frames.Add(encoded.Length);
                _last.Add(encoded.Span[^1]);
            }
        }

        public ValueTask DisposeAsync()
        {
            Volatile.Write(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Disposing(Action dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            dispose();
            return ValueTask.CompletedTask;
        }
    }
}
