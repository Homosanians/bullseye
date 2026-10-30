using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Concentus;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// Phase 1e, Task 8: the simulator's G.711 (cam1/main, A-law with a 440 Hz tone) and G.726 (audio726/main, 32 kbit/s
/// with a 1 kHz tone) reach a listener that asked for Opus as Opus, through the stream's one shared transcode, with the
/// camera's tone in it.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class LiveAudioTranscodeTests
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);

    [SimulatorFact]
    public Task Live_pcma_from_the_simulator_arrives_as_the_target_codec() =>
        TranscodedAsync(SimulatedStream.Cam1Main, AudioCodecs.Pcma, 440);

    [SimulatorFact]
    public Task Live_g726_arrives_as_the_target_codec() =>
        TranscodedAsync(SimulatedStream.Audio726Main, "G726-32", 1000);

    private static async Task TranscodedAsync(SimulatedStream stream, string codec, double tone)
    {
        await using RecordingRun run = RecordingRun.Start([stream], SegmentLength);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        await run.UntilAsync(_ => pipeline.AudioFramesReceived > 50 && pipeline.AudioHub.Format is not null, TimeSpan.FromSeconds(30), "audio from the simulator");
        AudioFormat format = pipeline.AudioHub.Format!;
        Assert.Equal((codec, 8000, 1), (format.Codec, format.SampleRate, format.Channels));

        using var meter = new Meter("Bullseye.Tests.LiveAudioTranscode");
        using var transcodes = new AudioTranscodes(AudioTranscodes.NewOpusEncoder, TimeProvider.System, NullLogger<AudioTranscodes>.Instance, meter);
        DateTimeOffset from = run.Now - TimeSpan.FromSeconds(1);
        using IAudioPipeLease lease = transcodes.Acquire(stream.Camera, stream.Role, pipeline.AudioHub, format, AudioTranscodes.Opus)!;
        using IAudioPipeLease second = transcodes.Acquire(stream.Camera, stream.Role, pipeline.AudioHub, format, AudioTranscodes.Opus)!;
        Assert.Equal(1, transcodes.Running);
        AudioSubscription subscription = await lease.SubscribeAsync(from) ?? throw new InvalidOperationException("no transcoded audio to subscribe to");

        await using Listener listener = await Listener.ConnectAsync();
        using var stop = new CancellationTokenSource();
        Task<LiveSessionOutcome> session = AudioSession.RunAsync(listener.Server, subscription, lease.Pipe, TimeProvider.System, stop.Token);
        await Task.Delay(TimeSpan.FromSeconds(6));
        await stop.CancelAsync();
        LiveSessionOutcome outcome = await session.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(outcome.Fault);
        List<(bool IsText, byte[] Payload)> messages = listener.Messages;
        Assert.Equal("""{"type":"audio-init","codec":"opus"}""", Encoding.UTF8.GetString(messages[0].Payload));
        using var file = new MemoryStream(listener.File());
        (AudioFormat sent, IEnumerable<AudioUnit> read) = AudioFragmentReader.Read(file, subscription.From);
        List<AudioUnit> units = [.. read];
        Assert.Equal(("OPUS", 48000, 1), (sent.Codec, sent.SampleRate, sent.Channels));

        // About 7 s of 20 ms frames from the listener's start on.
        Assert.True(units.Count > 250, $"{units.Count} units\n{run.Log}");
        Assert.InRange(units[0].Time.Ticks - subscription.From.Ticks, 0, 2 * 1800);
        TimeSpan covered = units[^1].Time.Since(units[0].Time);
        Assert.True(covered > TimeSpan.FromSeconds(5), $"Only {covered} of audio.");

        // The camera's tone, decoded back: the last 2 s of it.
        short[] pcm = Decode(units.Skip(units.Count - 100));
        double power = Goertzel.Power(pcm, 48000, tone);
        double other = Goertzel.Power(pcm, 48000, tone * 1.5);
        Assert.True(power > 100 * other, $"{tone} Hz at {power:E2}, {tone * 1.5} Hz at {other:E2}");
    }

    private static short[] Decode(IEnumerable<AudioUnit> units)
    {
        IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(48000, 1);
        var pcm = new List<short>();
        short[] frame = new short[5760];
        foreach (AudioUnit unit in units)
        {
            int samples = decoder.Decode(unit.Data.Span, frame, frame.Length, false);
            pcm.AddRange(frame.AsSpan(0, samples));
        }

        (decoder as IDisposable)?.Dispose();
        return [.. pcm];
    }

    /// <summary>A WebSocket over loopback TCP: the server end for the session, the client end the test reads.</summary>
    private sealed class Listener : IAsyncDisposable
    {
        private readonly TcpClient _server;
        private readonly TcpClient _client;
        private readonly Lock _gate = new();
        private readonly List<(bool IsText, byte[] Payload)> _messages = [];
        private readonly Task _reading;

        private Listener(TcpClient server, TcpClient client)
        {
            _server = server;
            _client = client;
            Server = WebSocket.CreateFromStream(server.GetStream(), new WebSocketCreationOptions { IsServer = true });
            Client = WebSocket.CreateFromStream(client.GetStream(), new WebSocketCreationOptions { IsServer = false });
            _reading = Task.Run(ReadAsync);
        }

        public WebSocket Server { get; }

        public WebSocket Client { get; }

        public List<(bool IsText, byte[] Payload)> Messages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _messages];
                }
            }
        }

        public static async Task<Listener> ConnectAsync()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            TcpClient server = await listener.AcceptTcpClientAsync();
            server.NoDelay = true;
            return new Listener(server, client);
        }

        public byte[] File() => [.. Messages.Where(message => !message.IsText).SelectMany(message => message.Payload)];

        public async ValueTask DisposeAsync()
        {
            Server.Dispose();
            Client.Dispose();
            _server.Dispose();
            _client.Dispose();
            await _reading.ConfigureAwait(false);
        }

        private async Task ReadAsync()
        {
            byte[] buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            try
            {
                while (true)
                {
                    WebSocketReceiveResult result = await Client.ReceiveAsync(buffer, CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await Client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        lock (_gate)
                        {
                            _messages.Add((result.MessageType == WebSocketMessageType.Text, message.ToArray()));
                        }

                        message.SetLength(0);
                    }
                }
            }
            catch (Exception error) when (error is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }
    }
}
