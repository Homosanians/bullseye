using System.Net.WebSockets;
using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core's live audio socket (Phase 1e, Task 5) over the test server: the stand-in camera's session describes
/// an AAC track, and its audio frames reach the stream's audio hub as the pipeline maps them.
/// </summary>
public sealed class AudioEndpointTests : IAsyncLifetime, IAsyncDisposable
{
    private static readonly byte[] TicketKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly RtspAudioTrack AacTrack = new("AAC", 16000, new byte[] { 0x14, 0x08 });
    private static readonly long AacFrameTicks = 1024L * MediaTime.ClockRate / 16000;
    private static readonly MediaTime Start = MediaTime.FromUtc(RecorderHarness.StartUtc);

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly Lock _gate = new();
    private readonly List<RtspStreamCallbacks> _sessions = [];
    private MediaTicketSigner _tickets = null!;
    private MediaCore _core = null!;
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _tickets = new MediaTicketSigner(TicketKey, _time);
        var gate = new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), Recorded: false)], CoreConfiguration.DefaultRetention);
        _core = new MediaCore(
            "volume",
            CoreConfiguration.Empty with { Version = 1, Cameras = [gate] },
            _store,
            new RecordedLogFactory(_log),
            _time,
            static () => 0,
            new MediaCoreOptions { Sessions = Session });

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        builder.Services.AddSingleton(_core).AddSingleton<ISegmentStore>(_store).AddSingleton(_tickets).AddSingleton(new VideoMetrics(_core.Meter));
        builder.Services.AddSingleton(services => new AudioTranscodes(AudioTranscodes.NewOpusEncoder, _time, services.GetRequiredService<ILogger<AudioTranscodes>>(), _core.Meter));
        _app = builder.Build();
        _app.UseWebSockets();
        MediaEndpoints.Map(_app);
        await _app.StartAsync();
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => { lock (_gate) { return _sessions.Count >= 1; } }, Soon), "the session never began");
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _core.DisposeAsync();
        _directory.Dispose();
    }

    ValueTask IAsyncDisposable.DisposeAsync() => new(DisposeAsync());

    private RtspSessionRunner Session(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        var end = new TaskCompletionSource<RtspSessionEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, AacTrack));
        lock (_gate)
        {
            _sessions.Add(callbacks);
        }

        using CancellationTokenRegistration stop = cancellation.Register(() => end.TrySetResult(new RtspSessionEnd(RtspEndReason.Canceled, 0, "stopped")));
        return await end.Task;
    };

    private RtspStreamCallbacks Camera()
    {
        lock (_gate)
        {
            return _sessions[0];
        }
    }

    private static MediaTime At(int frame) => new(Start.Ticks + (frame * AacFrameTicks));

    private void SendAudio(int from, int count, string codec = "AAC", int rate = 16000, int bytes = 64)
    {
        for (int i = from; i < from + count; i++)
        {
            Camera().Audio(new AudioFrame(At(i), codec, rate, new byte[bytes]));
        }
    }

    private static string FromMs(MediaTime time) => (time.Ticks / 90m).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private string Ticket(string camera = "gate", string stream = "sub/audio", string use = MediaTicket.UseLive) =>
        _tickets.Issue(camera, stream, use, TimeSpan.FromSeconds(60));

    private async Task<WebSocket> ConnectAsync(string path, string? ticket)
    {
        WebSocketClient client = _app.GetTestServer().CreateWebSocketClient();
        if (ticket is not null)
        {
            client.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + ticket;
        }

        return await client.ConnectAsync(new Uri("ws://media.test" + path), CancellationToken.None).WaitAsync(Soon);
    }

    private static string Audio(string codec = "pass", string camera = "gate", string stream = "sub") => $"/live/{camera}/{stream}/audio?codec={codec}&from={FromMs(Start)}";

    private static async Task<(WebSocketMessageType Type, byte[] Payload, WebSocketCloseStatus? Close)> ReceiveAsync(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(Soon);
        using var message = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, timeout.Token);
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage || result.MessageType == WebSocketMessageType.Close)
            {
                return (result.MessageType, message.ToArray(), result.CloseStatus);
            }
        }
    }

    private static async Task<WebSocketCloseStatus?> ClosedAsync(WebSocket socket)
    {
        while (true)
        {
            (WebSocketMessageType type, _, WebSocketCloseStatus? close) = await ReceiveAsync(socket);
            if (type == WebSocketMessageType.Close)
            {
                return close;
            }
        }
    }

    [Fact]
    public async Task A_listener_gets_the_codec_the_init_segment_and_the_cameras_audio_from_its_start_on()
    {
        SendAudio(0, 4);
        using WebSocket socket = await ConnectAsync(Audio(), Ticket());

        var text = await ReceiveAsync(socket);
        var init = await ReceiveAsync(socket);
        var fragment = await ReceiveAsync(socket);

        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"mp4a.40.2\"}", Encoding.UTF8.GetString(text.Payload));
        using var file = new MemoryStream([.. init.Payload, .. fragment.Payload]);
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(file, Start);
        Assert.Equal(("AAC", 16000, 1), (format.Codec, format.SampleRate, format.Channels));
        Assert.Equal(At(0), units.First().Time);
    }

    [Fact]
    public async Task A_stream_with_no_audio_refuses_the_audio_socket_with_4004()
    {
        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        using WebSocket noAudio = await ConnectAsync(Audio(), Ticket());
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(noAudio));

        using WebSocket noStream = await ConnectAsync(Audio(stream: "main"), Ticket(stream: "main/audio"));
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(noStream));

        using WebSocket noCamera = await ConnectAsync(Audio(camera: "yard"), Ticket(camera: "yard"));
        Assert.Equal((WebSocketCloseStatus)4004, await ClosedAsync(noCamera));
    }

    /// <summary>A-law frames of 20 ms (160 samples at 8 kHz) from <see cref="Start"/>.</summary>
    private void SendPcma(int from, int count)
    {
        for (int i = from; i < from + count; i++)
        {
            byte[] codes = new byte[160];
            Array.Fill(codes, (byte)0xD5);
            Camera().Audio(new AudioFrame(new MediaTime(Start.Ticks + (i * 20 * 90)), "PCMA", 8000, codes));
        }
    }

    [Fact]
    public async Task A_pcma_stream_asked_for_opus_is_sent_the_transcode()
    {
        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("PCMA", 8000, ReadOnlyMemory<byte>.Empty)));
        SendPcma(0, 10);
        using WebSocket socket = await ConnectAsync(Audio("opus"), Ticket());

        var text = await ReceiveAsync(socket);
        var init = await ReceiveAsync(socket);
        var fragment = await ReceiveAsync(socket);

        Assert.Equal("""{"type":"audio-init","codec":"opus"}""", Encoding.UTF8.GetString(text.Payload));
        using var file = new MemoryStream([.. init.Payload, .. fragment.Payload]);
        (AudioFormat format, IEnumerable<AudioUnit> units) = AudioFragmentReader.Read(file, Start);
        Assert.Equal(("OPUS", 48000, 1), (format.Codec, format.SampleRate, format.Channels));
        AudioUnit first = units.First();
        Assert.Equal((Start, 960), (first.Time, first.Samples));
    }

    [Fact]
    public async Task Two_listeners_of_a_pcma_stream_share_one_transcode()
    {
        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("PCMA", 8000, ReadOnlyMemory<byte>.Empty)));
        SendPcma(0, 10);
        using WebSocket one = await ConnectAsync(Audio("opus"), Ticket());
        using WebSocket two = await ConnectAsync(Audio("opus"), Ticket());
        await ReceiveAsync(one);
        await ReceiveAsync(two);

        Assert.Equal(1, _app.Services.GetRequiredService<AudioTranscodes>().Running);
    }

    [Theory]
    [InlineData("flac")]
    [InlineData("aac")]
    public async Task A_codec_the_session_cannot_give_is_refused_with_4005(string codec)
    {
        SendAudio(0, 2);
        using WebSocket transcode = await ConnectAsync(Audio(codec), Ticket());
        Assert.Equal((WebSocketCloseStatus)4005, await ClosedAsync(transcode));

        // AAC is not decoded here: it is not transcoded to Opus either.
        using WebSocket aacToOpus = await ConnectAsync(Audio("opus"), Ticket());
        Assert.Equal((WebSocketCloseStatus)4005, await ClosedAsync(aacToOpus));

        // G.726 as it is: no browser plays it.
        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("G726-32", 8000, ReadOnlyMemory<byte>.Empty)));
        using WebSocket g726 = await ConnectAsync(Audio(), Ticket());
        Assert.Equal((WebSocketCloseStatus)4005, await ClosedAsync(g726));

        // G.711 as it is: the browser decides whether it plays it.
        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, new RtspAudioTrack("PCMA", 8000, ReadOnlyMemory<byte>.Empty)));
        using WebSocket alaw = await ConnectAsync(Audio(), Ticket());
        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"alaw\"}", Encoding.UTF8.GetString((await ReceiveAsync(alaw)).Payload));
    }

    [Theory]
    [InlineData("yard", "sub/audio", MediaTicket.UseLive)]
    [InlineData("gate", "sub", MediaTicket.UseLive)]
    [InlineData("gate", "main/audio", MediaTicket.UseLive)]
    [InlineData("gate", "sub/audio", MediaTicket.UseRecordings)]
    [InlineData("gate", "sub/audio", MediaTicket.UsePreview)]
    public async Task A_live_ticket_for_another_camera_is_refused_before_the_upgrade(string camera, string stream, string use)
    {
        SendAudio(0, 2);

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(Audio(), Ticket(camera, stream, use)));

        Assert.Contains("401", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_audio_ticket_opens_no_picture()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync("/live/gate/sub", Ticket()));
    }

    [Theory]
    [InlineData("/live/gate/sub/audio?from=0")]
    [InlineData("/live/gate/sub/audio?codec=mp3&from=0")]
    [InlineData("/live/gate/sub/audio?codec=pass")]
    [InlineData("/live/gate/sub/audio?codec=pass&from=-5")]
    [InlineData("/live/gate/sub/audio?codec=pass&from=soon")]
    public async Task An_audio_socket_without_a_codec_it_knows_or_a_start_is_refused_before_the_upgrade(string path)
    {
        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(path, Ticket()));

        Assert.Contains("400", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_camera_starts_a_new_session_the_listener_is_told_to_connect_again()
    {
        SendAudio(0, 4);
        using WebSocket socket = await ConnectAsync(Audio(), Ticket());
        await ReceiveAsync(socket);

        Camera().Tracks(new RtspStreamTracks(VideoCodec.H264, AacTrack));

        Assert.Equal((WebSocketCloseStatus)4001, await ClosedAsync(socket));
    }
}
