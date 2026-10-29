using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Component;

/// <summary>
/// Phase 1e, Task 5: the simulator's cam2/main carries AAC (16 kHz mono). Its live audio reaches a listener as the audio
/// socket sends it, and listeners that come and go change nothing for the picture's viewers.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class LiveAudioTests
{
    private static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);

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

    [SimulatorFact]
    public async Task Live_aac_from_the_simulator_arrives_as_fragments_that_cover_the_time()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.Cam2Main], SegmentLength);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        await run.UntilAsync(_ => pipeline.AudioFramesReceived > 20 && pipeline.AudioHub.Format is not null, TimeSpan.FromSeconds(30), "audio from the simulator");
        AudioFormat format = pipeline.AudioHub.Format!;
        Assert.Equal(("AAC", 16000, 1), (format.Codec, format.SampleRate, format.Channels));

        // From a moment of the hub's backlog, as a viewer's video backlog would start.
        DateTimeOffset from = run.Now - TimeSpan.FromSeconds(1);
        AudioSubscription subscription = pipeline.AudioHub.Subscribe(from) ?? throw new InvalidOperationException("no audio to subscribe to");
        await using Listener listener = await Listener.ConnectAsync();
        using var stop = new CancellationTokenSource();
        Task<LiveSessionOutcome> session = AudioSession.RunAsync(listener.Server, subscription, new PassThroughAudioPipe(subscription.Format), TimeProvider.System, stop.Token);
        await Task.Delay(TimeSpan.FromSeconds(6));
        await stop.CancelAsync();
        LiveSessionOutcome outcome = await session.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(outcome.Fault);
        List<(bool IsText, byte[] Payload)> messages = listener.Messages;
        Assert.Equal("{\"type\":\"audio-init\",\"codec\":\"mp4a.40.2\"}", Encoding.UTF8.GetString(messages[0].Payload));
        Assert.DoesNotContain(messages, message => message.IsText && Encoding.UTF8.GetString(message.Payload).Contains("audio-gap", StringComparison.Ordinal));
        using var file = new MemoryStream(listener.File());
        (AudioFormat sent, IEnumerable<AudioUnit> read) = AudioFragmentReader.Read(file, subscription.From);
        List<AudioUnit> units = [.. read];
        Assert.Equal("AAC", sent.Codec);

        // About 7 s of audio from the listener's start on, frame after frame: no hole longer than the filling rule allows.
        Assert.True(units.Count > 60, $"{units.Count} units\n{run.Log}");
        Assert.InRange(units[0].Time.Ticks - subscription.From.Ticks, 0, 2 * 1024 * MediaTime.ClockRate / 16000);
        for (int i = 1; i < units.Count; i++)
        {
            long step = units[i].Time.Ticks - units[i - 1].Time.Ticks;
            Assert.True(step > 0 && step <= 2 * 1024 * MediaTime.ClockRate / 16000, $"A step of {step} ticks at unit {i}.");
        }

        TimeSpan covered = units[^1].Time.Since(units[0].Time);
        Assert.True(covered > TimeSpan.FromSeconds(5), $"Only {covered} of audio.");
    }

    [SimulatorFact]
    public async Task Video_live_sessions_are_unchanged_when_audio_listeners_come_and_go()
    {
        await using RecordingRun run = RecordingRun.Start([SimulatedStream.Cam2Main], SegmentLength);
        StreamPipeline pipeline = Assert.Single(run.Core.Streams);
        await run.UntilAsync(_ => pipeline.AudioHub.Format is not null && RecordingRun.HasFrames(pipeline), TimeSpan.FromSeconds(30), "audio and video from the simulator");
        LiveSubscription? subscription = null;
        await run.UntilAsync(_ => (subscription = pipeline.Hub.Subscribe()) is not null, TimeSpan.FromSeconds(30), "a keyframe to start a viewer from");
        using LiveSubscription viewer = subscription!;
        var fragmenter = new LiveFragmenter(viewer.Configuration);
        foreach (AccessUnit unit in viewer.Backlog)
        {
            fragmenter.Push(unit);
        }

        viewer.ReleaseBacklog();
        long breaks = pipeline.Hub.Breaks;

        // Listeners that read, that do not read (cut alone after 2 s), and that leave, for 8 s, while the viewer watches.
        using var watching = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        int frames = 0;
        var listeners = new List<AudioSubscription>();
        Task churn = Task.Run(async () =>
        {
            int round = 0;
            while (!watching.IsCancellationRequested)
            {
                AudioSubscription? listener = pipeline.AudioHub.Subscribe(run.Now);
                if (listener is not null)
                {
                    listeners.Add(listener);
                }

                if (round % 2 == 1 && listeners.Count > 0)
                {
                    listeners[0].Dispose();
                    listeners.RemoveAt(0);
                }

                round++;
                await Task.Delay(300);
            }
        });

        try
        {
            await foreach (AccessUnit unit in viewer.Frames.ReadAllAsync(watching.Token))
            {
                fragmenter.Push(unit);
                viewer.Taken(unit);
                frames++;
            }
        }
        catch (OperationCanceledException)
        {
        }

        await churn;
        foreach (AudioSubscription listener in listeners)
        {
            listener.Dispose();
        }

        Assert.Equal(LiveEnd.None, viewer.End);
        Assert.Equal(breaks, pipeline.Hub.Breaks);
        Assert.Equal(0, pipeline.Hub.SlowViewersEnded);
        Assert.True(frames > 8 * 5, $"{frames} frames in 8 s\n{run.Log}");
        Assert.True(pipeline.AudioHub.SlowListenersEnded > 0, "No listener that did not read was cut.");
        Assert.Equal(0, pipeline.AudioHub.Listeners);
    }
}
