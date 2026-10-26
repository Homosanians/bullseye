using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Host;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Component.Media;
using Bullseye.Tests.Unit.Ai;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The AI host's feed client (Task 8) on real gRPC. Most tests run against a scripted media core, which can cut a camera, end
/// the call or change a codec when the test says. One runs against the real media host and CameraSim on Linux.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class FeedClientTests(ITestOutputHelper output) : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static readonly FeedClientOptions Quick = new()
    {
        MinBackoff = TimeSpan.FromMilliseconds(100),
        MaxBackoff = TimeSpan.FromMilliseconds(400),
        ControlTick = TimeSpan.FromMilliseconds(20),
    };

    private readonly Meter _meter = new("Bullseye.Ai.Test." + Guid.NewGuid().ToString("N"));
    private readonly List<IAsyncDisposable> _owned = [];

    public async ValueTask DisposeAsync()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
        {
            await _owned[i].DisposeAsync();
        }

        _meter.Dispose();
    }

    [Fact]
    public async Task Two_cameras_on_one_call_arrive_on_their_own_feeds()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server);
        client.SetCameras(["cam1", "cam2"]);
        client.Start();

        ScriptedCall call = await server.NextCallAsync();
        Assert.Equal("Bearer test-token", call.Authorization);
        Assert.Equal(["cam1", "cam2"], (await call.AddedAsync("cam1", "cam2")).Order(StringComparer.Ordinal));
        var batch = new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("cam1"), ScriptedCall.Codec("cam2", "h265") } };
        for (ulong n = 1; n <= 30; n++)
        {
            batch.Packets.Add(ScriptedCall.Packet("cam1", n));
            batch.Packets.Add(ScriptedCall.Packet("cam2", n));
        }

        await call.SendAsync(batch);

        foreach ((string camera, string codec) in ((string, string)[])[("cam1", "h264"), ("cam2", "h265")])
        {
            List<FeedItem> items = await TakeAsync(client.Feed(camera)!, 31);
            StreamFormat format = Assert.IsType<FeedItem.Format>(items[0]).Value;
            Assert.Equal((codec, 640, 360, 2), (format.Codec, format.Width, format.Height, format.AnnexBParameterSets.Count));
            EncodedUnit[] units = [.. items[1..].Select(item => Assert.IsType<FeedItem.Unit>(item).Value)];
            Assert.Equal([.. Enumerable.Range(1, 30).Select(n => (ulong)n)], units.Select(unit => unit.Sequence));
            Assert.True(units[0].Keyframe);
            Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks((1_790_000_000_000_000 + 40_000) * 10), units[0].At);

            // Each unit kept its own bytes once copied out of the message.
            Assert.All(units, unit => Assert.All(unit.AnnexB.ToArray(), b => Assert.Equal((byte)unit.Sequence, b)));
        }

        Assert.Equal(26ul, client.Buffer("cam1")!.FromNewestKeyframe()[0].Sequence);
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task A_camera_cut_as_slow_is_added_again_and_the_others_continue()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server);
        client.SetCameras(["cam1", "cam2", "cam3"]);
        client.Start();
        ScriptedCall call = await server.NextCallAsync();
        await call.AddedAsync("cam1", "cam2", "cam3");
        await call.SendAsync(new Wire.FeedBatch
        {
            Codecs = { ScriptedCall.Codec("cam1"), ScriptedCall.Codec("cam2") },
            Packets = { ScriptedCall.Packet("cam1", 1), ScriptedCall.Packet("cam2", 1) },
            Ended = { new Wire.FeedEnded { CameraId = "cam3", Reason = "refused" } },
        });

        // cam1 is cut as slow; cam2 keeps flowing on the same call.
        long cut = TimeProvider.System.GetTimestamp();
        await call.SendAsync(new Wire.FeedBatch { Ended = { new Wire.FeedEnded { CameraId = "cam1", Reason = "slow" } }, Packets = { ScriptedCall.Packet("cam2", 2) } });
        Wire.FeedControl again = await call.NextControlAsync();
        TimeSpan after = TimeProvider.System.GetElapsedTime(cut);
        await call.SendAsync(new Wire.FeedBatch { Packets = { ScriptedCall.Packet("cam2", 3) } });

        Assert.Equal(["cam1"], again.AddCameraIds);
        Assert.True(after >= Quick.MinBackoff * 0.8, $"cam1 was added again after {after.TotalMilliseconds:F0} ms, inside its backoff");
        List<FeedItem> cam1 = await TakeAsync(client.Feed("cam1")!, 3);
        Assert.Equal("slow", Assert.IsType<FeedItem.Ended>(cam1[2]).Reason);
        List<FeedItem> cam2 = await TakeAsync(client.Feed("cam2")!, 4);
        Assert.Equal([1ul, 2, 3], cam2.OfType<FeedItem.Unit>().Select(unit => unit.Value.Sequence));
        Assert.Equal("refused", Assert.IsType<FeedItem.Ended>(Assert.Single(await TakeAsync(client.Feed("cam3")!, 1))).Reason);

        // A refused camera is not asked for again, and no second call was opened.
        await Task.Delay(Quick.MaxBackoff * 2);
        Assert.False(call.Controls.Reader.TryRead(out Wire.FeedControl? more), $"another control: {more}");
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task A_full_channel_in_the_ai_host_drops_only_that_camera()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server);
        client.SetCameras(["slow", "quick"]);
        client.Start();
        ScriptedCall call = await server.NextCallAsync();
        await call.AddedAsync("slow", "quick");

        // "quick" is read as it comes; nobody reads "slow" yet. Each batch waits for "quick" to keep up, as a camera's reader
        // does at 25 frames a second; "slow" falls further behind with every batch.
        var quickItems = new List<FeedItem>();
        using var quickLimit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task quick = Task.Run(async () =>
        {
            await foreach (FeedItem item in client.Feed("quick")!.ReadAsync(quickLimit.Token))
            {
                lock (quickItems)
                {
                    quickItems.Add(item);
                    if (quickItems.Count == 601)
                    {
                        return;
                    }
                }
            }
        });
        await call.SendAsync(new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("slow"), ScriptedCall.Codec("quick") } });
        for (ulong n = 1; n <= 600; n += 20)
        {
            var batch = new Wire.FeedBatch();
            for (ulong i = n; i < n + 20; i++)
            {
                batch.Packets.Add(ScriptedCall.Packet("slow", i));
                batch.Packets.Add(ScriptedCall.Packet("quick", i));
            }

            await call.SendAsync(batch);
            int read = (int)n + 20;
            Assert.True(await UntilAsync(() => { lock (quickItems) { return quickItems.Count >= read; } }), $"quick read only {quickItems.Count} items");
        }

        await quick;
        Assert.Equal([.. Enumerable.Range(1, 600).Select(n => (ulong)n)], quickItems.OfType<FeedItem.Unit>().Select(unit => unit.Value.Sequence));
        Assert.DoesNotContain(quickItems.OfType<FeedItem.Unit>(), unit => unit.Value.TimelineBroke);

        // "slow" held its 256 packets, then dropped until its reader made room, and starts again at a keyframe, marked broke.
        IAnalysisFeed slow = client.Feed("slow")!;
        List<FeedItem> held = await TakeAsync(slow, 257);
        Assert.Equal([.. Enumerable.Range(1, 256).Select(n => (ulong)n)], held.OfType<FeedItem.Unit>().Select(unit => unit.Value.Sequence));
        // Room again, but these two are inside a group whose keyframe was dropped: they wait for the next keyframe too.
        await call.SendAsync(new Wire.FeedBatch { Packets = { ScriptedCall.Packet("slow", 601, group: 1000), ScriptedCall.Packet("slow", 602, group: 1000) } });
        await call.SendAsync(new Wire.FeedBatch { Packets = { ScriptedCall.Packet("slow", 626), ScriptedCall.Packet("slow", 627) } });
        List<EncodedUnit> resumed = [.. (await TakeAsync(slow, 2)).Select(item => Assert.IsType<FeedItem.Unit>(item).Value)];
        Assert.Equal([626ul, 627], resumed.Select(unit => unit.Sequence));
        Assert.True(resumed[0].Keyframe && resumed[0].TimelineBroke);
        Assert.False(resumed[1].TimelineBroke);

        // The buffer kept the newest packets all along, from a keyframe.
        Assert.Equal(626ul, client.Buffer("slow")!.FromNewestKeyframe()[0].Sequence);
    }

    [Fact]
    public async Task A_new_codec_in_the_same_call_flushes_and_reopens_the_decoder()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server);
        client.SetCameras(["cam1"]);
        client.Start();
        ScriptedCall call = await server.NextCallAsync();
        await call.AddedAsync("cam1");
        var decoder = new FakeDecoder();
        var frames = new List<(ulong Sequence, int Width)>();
        using var decoding = new CameraDecoding(client.Feed("cam1")!, decoder, 320, new DecoderMetrics(_meter), TimeProvider.System, NullLogger.Instance, frame =>
        {
            lock (frames)
            {
                frames.Add((frame.Bgr.Span[0], frame.Width));
            }
        });
        decoding.Start();

        await call.SendAsync(new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("cam1") }, Packets = { ScriptedCall.Packet("cam1", 1), ScriptedCall.Packet("cam1", 2) } });
        Wire.FeedCodec h265 = ScriptedCall.Codec("cam1", "h265");
        h265.FromSequence = 26;
        await call.SendAsync(new Wire.FeedBatch { Codecs = { h265 }, Packets = { ScriptedCall.Packet("cam1", 26), ScriptedCall.Packet("cam1", 27) } });

        Assert.True(await UntilAsync(() => decoder.Frames == 4), $"{decoder.Frames} frames decoded");
        lock (decoder.Calls)
        {
            Assert.Equal(["open h264", "decode 1", "decode 2", "flush", "open h265", "decode 26", "decode 27"], decoder.Calls);
        }

        Assert.Equal(2, decoding.Opens);
        Assert.Equal([(1ul, 320), (2ul, 320), (26ul, 320), (27ul, 320)], frames);

        // The buffer forgot the old configuration's packets.
        Assert.Equal([26ul, 27], client.Buffer("cam1")!.FromNewestKeyframe().Select(unit => unit.Sequence));
    }

    [Fact]
    public async Task Disposing_the_client_ends_the_call()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server, own: false);
        client.SetCameras(["cam1"]);
        client.Start();
        ScriptedCall call = await server.NextCallAsync();
        await call.AddedAsync("cam1");
        await call.SendAsync(new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("cam1") }, Packets = { ScriptedCall.Packet("cam1", 1) } });
        Task<List<FeedItem>> reading = TakeAllAsync(client.Feed("cam1")!);

        long before = TimeProvider.System.GetTimestamp();
        await client.DisposeAsync();
        await call.Closed.Task.WaitAsync(TimeSpan.FromSeconds(1));
        output.WriteLine($"the call ended {TimeProvider.System.GetElapsedTime(before).TotalMilliseconds:F0} ms after the dispose");

        // The camera's reader is told and its feed ends; no second call is opened.
        List<FeedItem> items = await reading.WaitAsync(Soon);
        Assert.Equal("stopped", Assert.IsType<FeedItem.Ended>(items[^1]).Reason);
        await Task.Delay(Quick.MaxBackoff);
        Assert.False(server.Calls.TryRead(out _));
    }

    [Fact]
    public async Task A_call_that_ends_is_opened_again_with_its_cameras()
    {
        ScriptedFeedServer server = await ServerAsync();
        FeedClient client = Client(server);
        client.SetCameras(["cam1", "cam2"]);
        client.Start();
        ScriptedCall first = await server.NextCallAsync();
        await first.AddedAsync("cam1", "cam2");
        await first.SendAsync(new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("cam1") }, Packets = { ScriptedCall.Packet("cam1", 1) } });

        // The media core restarts: it says "stopping" and ends the call.
        await first.SendAsync(new Wire.FeedBatch { Ended = { new Wire.FeedEnded { CameraId = "cam1", Reason = "stopping" }, new Wire.FeedEnded { CameraId = "cam2", Reason = "stopping" } } });
        first.End();

        ScriptedCall second = await server.NextCallAsync();
        Assert.Equal(["cam1", "cam2"], (await second.AddedAsync("cam1", "cam2")).Order(StringComparer.Ordinal));
        await second.SendAsync(new Wire.FeedBatch { Codecs = { ScriptedCall.Codec("cam1") }, Packets = { ScriptedCall.Packet("cam1", 1) } });

        List<FeedItem> items = await TakeAsync(client.Feed("cam1")!, 5);
        Assert.IsType<FeedItem.Format>(items[0]);
        Assert.Equal(1ul, Assert.IsType<FeedItem.Unit>(items[1]).Value.Sequence);
        Assert.Equal("stopping", Assert.IsType<FeedItem.Ended>(items[2]).Reason);
        Assert.IsType<FeedItem.Format>(items[3]);
        Assert.Equal(1ul, Assert.IsType<FeedItem.Unit>(items[4]).Value.Sequence);
        Assert.Equal(2, client.Calls);

        // Removing a camera asks the media core to stop it, and its feed ends once the media core says so.
        client.SetCameras(["cam2"]);
        Assert.Equal(["cam1"], (await second.NextControlAsync()).RemoveCameraIds);
        await second.SendAsync(new Wire.FeedBatch { Ended = { new Wire.FeedEnded { CameraId = "cam1", Reason = "removed" } } });
        Assert.True(await UntilAsync(() => client.Feed("cam1") is null));
    }

    [LinuxSimulatorFact]
    public async Task Two_cameras_from_the_media_core_arrive_on_their_own_feeds_and_decode()
    {
        await using var core = new CoreRig();
        await core.StartAsync();
        string token = AiIdentity.LoadOrCreate(core.Keys).Token;
        var client = new FeedClient(() => FeedClient.OverUnixSocket(core.SocketPath, out GrpcChannel _), token, TimeProvider.System, NullLogger.Instance, _meter);
        _owned.Add(client);
        client.SetCameras(["cam1", "cam2"]);
        client.Start();

        bool ffmpeg = FfmpegLibraries.Load().Available;
        foreach ((string camera, string codec) in ((string, string)[])[("cam1", "h264"), ("cam2", "h265")])
        {
            using IDecoder decoder = ffmpeg ? new FfmpegDecoder() : new FakeDecoder();
            List<FeedItem> items = await TakeAsync(client.Feed(camera)!, 76, TimeSpan.FromSeconds(60));
            StreamFormat format = Assert.IsType<FeedItem.Format>(items[0]).Value;
            Assert.Equal(codec, format.Codec);
            decoder.Open(format, 320);
            int frames = items[1..].Count(item => decoder.Decode(Assert.IsType<FeedItem.Unit>(item).Value) is not null);
            output.WriteLine($"{camera}: {format.Codec} {format.Width}x{format.Height}, {frames} frames of 75 units ({decoder.Path})");
            Assert.True(Assert.IsType<FeedItem.Unit>(items[1]).Value.Keyframe);
            Assert.InRange(frames, 70, 75);
        }
    }

    private static async Task<List<FeedItem>> TakeAsync(IAnalysisFeed feed, int count, TimeSpan? within = null)
    {
        var items = new List<FeedItem>(count);
        using var limit = new CancellationTokenSource(within ?? Soon);
        await foreach (FeedItem item in feed.ReadAsync(limit.Token))
        {
            // The bytes are valid until the next item: keep a copy.
            items.Add(item is FeedItem.Unit unit ? new FeedItem.Unit(unit.Value with { AnnexB = unit.Value.AnnexB.ToArray() }) : item);
            if (items.Count == count)
            {
                break;
            }
        }

        return items;
    }

    private static async Task<List<FeedItem>> TakeAllAsync(IAnalysisFeed feed)
    {
        var items = new List<FeedItem>();
        await foreach (FeedItem item in feed.ReadAsync(CancellationToken.None))
        {
            items.Add(item);
        }

        return items;
    }

    private static async Task<bool> UntilAsync(Func<bool> condition)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            if (TimeProvider.System.GetElapsedTime(start) > Soon)
            {
                return condition();
            }

            await Task.Delay(10);
        }

        return true;
    }

    private async Task<ScriptedFeedServer> ServerAsync()
    {
        ScriptedFeedServer server = await ScriptedFeedServer.StartAsync();
        _owned.Add(server);
        return server;
    }

    private FeedClient Client(ScriptedFeedServer server, bool own = true)
    {
        var client = new FeedClient(server.Client, "test-token", TimeProvider.System, NullLogger.Instance, _meter, Quick);
        if (own)
        {
            _owned.Add(client);
        }

        return client;
    }

    /// <summary>The media host in this process with its feed socket, recording CameraSim's two sub streams; the AI host's pid is this process.</summary>
    private sealed class CoreRig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bfk-" + Guid.NewGuid().ToString("N")[..8]);
        private WebApplication? _app;

        public string SocketPath => Path.Combine(_root, "run", "f.sock");

        public string Keys => Path.Combine(_root, "keys");

        public async Task StartAsync()
        {
            Directory.CreateDirectory(_root);
            string pidFile = Path.Combine(_root, "ai.pid");
            await File.WriteAllTextAsync(pidFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            var options = new ServeOptions
            {
                RecordingsRoot = Path.Combine(_root, "recordings"),
                DataDirectory = Path.Combine(_root, "data"),
                KeyDirectory = Keys,
                ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
                FeedSocketPath = SocketPath,
                AiPidFile = pidFile,
            };
            _app = ServeHost.Build(options, builder => builder.Services.AddSingleton(new MediaCoreOptions { MayConnectTo = _ => true }), TextWriter.Null);
            await _app.StartAsync();

            var desired = new Wire.DesiredConfiguration { Version = 1, SegmentSeconds = 10, SpaceLimitPercent = 90, GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 } };
            foreach (string camera in (string[])["cam1", "cam2"])
            {
                var settings = new Wire.CameraSettings { Id = camera, Retention = new Wire.RetentionSettings { TotalDays = 30 } };
                settings.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = CameraSim.Address($"{camera}/sub").ToString(), SilenceSeconds = 5, Recorded = true });
                desired.Cameras.Add(settings);
            }

            using System.Security.Cryptography.X509Certificates.X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(Keys, ServeHost.IdentityFileName), TimeProvider.System);
            var handler = new SocketsHttpHandler();
            handler.SslOptions.ClientCertificates = [identity];
            handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(identity, presented);
            string address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(candidate => candidate.StartsWith("https://", StringComparison.Ordinal));
            using var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
            Wire.ApplyReply reply = await new Wire.MediaCoreControl.MediaCoreControlClient(channel).ApplyAsync(desired);
            Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }

            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A temporary folder that stays is cleaned later.
            }
        }
    }
}
