using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tools.GapCheck;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Component.Media;

/// <summary>
/// The analysis feed (Phase 1d Task 7) as the media host serves it, with the kernel's own word on the peer: the host in this
/// process on a socket of its own, the AI host's side a gRPC client in this process too, so the peer's user and process are
/// the test's, named in a pid file as the supervisor names the AI host. The cameras are the simulator's. Linux only: the
/// peer can be asked of the kernel there alone, and the host refuses every peer elsewhere.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class AnalysisFeedComponentTests(ITestOutputHelper results) : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(60);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bfc-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IDisposable> _owned = [];
    private WebApplication? _app;

    private string SocketPath => Path.Combine(_root, "run", "f.sock");

    private string Keys => Path.Combine(_root, "keys");

    private string Recordings => Path.Combine(_root, "recordings");

    private string AiToken => AiIdentity.LoadOrCreate(Keys).Token;

    public async ValueTask DisposeAsync()
    {
        foreach (IDisposable owned in _owned)
        {
            owned.Dispose();
        }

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

    [LinuxSimulatorFact]
    public async Task Packets_of_two_cameras_arrive_on_one_call_in_order_with_rising_times()
    {
        await StartAsync(aiPid: Environment.ProcessId);
        await ApplyAsync(withMain: false);

        using AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = SocketClient().OpenAnalysisFeed(Bearer(AiToken));
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "cam1", "cam2" } });
        var packets = new Dictionary<string, List<Wire.FeedPacket>> { ["cam1"] = [], ["cam2"] = [] };
        var codecs = new Dictionary<string, Wire.FeedCodec>();
        using var limit = new CancellationTokenSource(Soon);
        while (packets.Values.Any(list => list.Count < 100) && await feed.ResponseStream.MoveNext(limit.Token))
        {
            Wire.FeedBatch batch = feed.ResponseStream.Current;
            Assert.Empty(batch.Ended);
            foreach (Wire.FeedCodec codec in batch.Codecs)
            {
                codecs[codec.CameraId] = codec;
            }

            foreach (Wire.FeedPacket packet in batch.Packets)
            {
                Assert.True(codecs.ContainsKey(packet.CameraId), "a packet came before its codec");
                packets[packet.CameraId].Add(packet);
            }
        }

        results.WriteLine($"cam1 {packets["cam1"].Count} packets, cam2 {packets["cam2"].Count} packets");
        Assert.Equal(("h264", 2), (codecs["cam1"].Codec, codecs["cam1"].AnnexbParameterSets.Count));
        Assert.Equal(("h265", 3), (codecs["cam2"].Codec, codecs["cam2"].AnnexbParameterSets.Count));
        foreach ((string camera, List<Wire.FeedPacket> list) in packets)
        {
            Assert.Equal([.. Enumerable.Range(1, list.Count).Select(n => (ulong)n)], list.Select(packet => packet.Sequence));
            Assert.Equal(1u, list[0].Flags & 1u);
            for (int i = 1; i < list.Count; i++)
            {
                Assert.True(list[i].UnixUs > list[i - 1].UnixUs, $"{camera}: packet {list[i].Sequence} is not later than the one before it");
            }

            // Times on the box's own timeline: now, give or take the stream's delay.
            long nowUs = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).Ticks / 10;
            Assert.InRange(list[^1].UnixUs, nowUs - 30_000_000, nowUs + 5_000_000);
        }
    }

    [LinuxFact]
    public async Task A_peer_that_is_not_the_ai_host_is_refused_before_http_starts()
    {
        await StartAsync(aiPid: Environment.ProcessId + 1);

        Assert.True(await IsClosedBeforeHttpAsync());
        await Assert.ThrowsAsync<RpcException>(async () => await ReadOneAsync(SocketClient().OpenAnalysisFeed(Bearer(AiToken))));
    }

    [LinuxFact]
    public async Task The_ai_host_identity_may_open_the_feed_and_is_refused_every_other_call()
    {
        await StartAsync(aiPid: Environment.ProcessId);

        // The feed answers the AI host: a camera it does not know is refused in the first batch.
        Wire.MediaCoreControl.MediaCoreControlClient socket = SocketClient();
        using (AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = socket.OpenAnalysisFeed(Bearer(AiToken)))
        {
            await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "nowhere" } });
            using var limit = new CancellationTokenSource(Soon);
            Assert.True(await feed.ResponseStream.MoveNext(limit.Token));
            Assert.Equal("refused", Assert.Single(feed.ResponseStream.Current.Ended).Reason);
        }

        RpcException other = await Assert.ThrowsAsync<RpcException>(async () => await socket.GetStatusAsync(new Wire.StatusRequest(), Bearer(AiToken)));
        RpcException none = await Assert.ThrowsAsync<RpcException>(async () => await ReadOneAsync(socket.OpenAnalysisFeed()));
        Wire.MediaCoreControl.MediaCoreControlClient control = TcpClient();
        RpcException onTcp = await Assert.ThrowsAsync<RpcException>(async () => await control.GetStatusAsync(new Wire.StatusRequest(), Bearer(AiToken)));
        RpcException feedOnTcp = await Assert.ThrowsAsync<RpcException>(async () => await ReadOneAsync(control.OpenAnalysisFeed(Bearer(AiToken))));

        Assert.Equal(StatusCode.PermissionDenied, other.StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, onTcp.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, feedOnTcp.StatusCode);
        Assert.Equal(0, (await control.GetStatusAsync(new Wire.StatusRequest())).AppliedVersion);
    }

    [LinuxSimulatorFact]
    public async Task Killing_the_client_ends_every_subscription()
    {
        await StartAsync(aiPid: Environment.ProcessId);
        await ApplyAsync(withMain: false);
        Socket? connection = null;
        Wire.MediaCoreControl.MediaCoreControlClient client = SocketClient(socket => connection = socket);
        AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = client.OpenAnalysisFeed(Bearer(AiToken));
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "cam1", "cam2" } });
        LiveHub[] hubs = [.. Core.Streams.Select(stream => stream.Hub)];
        Assert.True(await UntilAsync(() => hubs.All(hub => hub.Feeds == 1)), "the feed never subscribed to both sub streams");

        // The AI host dies: its socket goes without a goodbye, as the kernel closes a killed process's sockets.
        connection!.LingerState = new LingerOption(true, 0);
        connection.Close();
        long before = TimeProvider.System.GetTimestamp();

        Assert.True(await UntilAsync(() => hubs.All(hub => hub.Feeds == 0), TimeSpan.FromSeconds(1)), "a subscription outlived the client by a second");
        results.WriteLine($"every subscription ended {TimeProvider.System.GetElapsedTime(before).TotalMilliseconds:F0} ms after the client");
        feed.Dispose();
    }

    [LinuxSimulatorFact]
    public async Task The_gap_checker_finds_no_gap_while_a_feed_is_open()
    {
        await StartAsync(aiPid: Environment.ProcessId);
        await ApplyAsync(withMain: true);
        Assert.True(await UntilAsync(() => Core.Streams.Count == 4 && Core.Streams.All(stream => stream.FramesReceived > 0)), "not every stream received");
        DateTimeOffset from = DateTimeOffset.UtcNow;

        using AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = SocketClient().OpenAnalysisFeed(Bearer(AiToken));
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "cam1", "cam2" } });

        // Ten seconds read as the AI host reads, then ten seconds of an AI host that reads nothing at all with its call open:
        // the call is not cancelled, so the HTTP/2 stream really stalls, and the media core ends it at its write deadline.
        int batches = 0;
        long readFrom = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(readFrom) < TimeSpan.FromSeconds(10) && await feed.ResponseStream.MoveNext(CancellationToken.None))
        {
            batches++;
        }

        LiveHub[] subs = [.. Core.Streams.Where(stream => stream.Role == StreamRole.Sub).Select(stream => stream.Hub)];
        await Task.Delay(TimeSpan.FromSeconds(10));
        Assert.All(subs, hub => Assert.Equal(0, hub.Feeds));
        DateTimeOffset to = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(2);
        StreamStatus[] streams = [.. Core.Status()];
        await _app!.StopAsync();

        // A frame the recording lost is counted where it was lost: none may be. The scan's tolerance is one frame (40 ms at
        // 25 fps): the simulator's H.265 clips show seams of 5 to 39 ms on the timeline with no feed open at all (review I2:
        // 6 runs in 24 without the feed call, 8 in 24 with it, cam2 alone in both), which lose no frame. A stalled recording
        // shows as seconds, and as dropped frames.
        Assert.All(streams, stream => Assert.Equal(0, stream.FramesDropped));
        GapReport report = GapScanner.Scan(Recordings, TimeSpan.FromMilliseconds(40), from, to);
        results.WriteLine($"{batches} batches read; {report.Coverage.Count} streams covered; gaps: {string.Join(", ", report.Gaps.Select(gap => $"{gap.CameraId}/{gap.Stream} {gap.Length.TotalMilliseconds:F0} ms"))}");
        Assert.True(batches > 100, $"only {batches} batches came in ten seconds");
        Assert.Equal(4, report.Coverage.Count);
        Assert.Empty(report.Gaps);
        Assert.Empty(report.TruncatedFiles);
    }

    private MediaCore Core => _app!.Services.GetRequiredService<MediaCore>();

    private static Metadata Bearer(string token) => new() { { "authorization", "Bearer " + token } };

    private static async Task ReadOneAsync(AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> call)
    {
        using (call)
        {
            using var limit = new CancellationTokenSource(Soon);
            await call.ResponseStream.MoveNext(limit.Token);
        }
    }

    private static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan? within = null)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            if (TimeProvider.System.GetElapsedTime(start) > (within ?? Soon))
            {
                return condition();
            }

            await Task.Delay(10);
        }

        return true;
    }

    private async Task StartAsync(int aiPid)
    {
        Directory.CreateDirectory(_root);
        string pidFile = Path.Combine(_root, "ai.pid");
        await File.WriteAllTextAsync(pidFile, aiPid.ToString(CultureInfo.InvariantCulture));
        var options = new ServeOptions
        {
            RecordingsRoot = Recordings,
            DataDirectory = Path.Combine(_root, "data"),
            KeyDirectory = Keys,
            ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
            FeedSocketPath = SocketPath,
            AiPidFile = pidFile,
        };
        _app = ServeHost.Build(
            options,
            builder => builder.Services.AddSingleton(new MediaCoreOptions { MayConnectTo = _ => true }),
            TextWriter.Null);
        await _app.StartAsync();
    }

    private async Task ApplyAsync(bool withMain)
    {
        var desired = new Wire.DesiredConfiguration
        {
            Version = 1,
            SegmentSeconds = 10,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
        };
        foreach (string camera in (string[])["cam1", "cam2"])
        {
            var settings = new Wire.CameraSettings { Id = camera, Retention = new Wire.RetentionSettings { TotalDays = 30 } };
            if (withMain)
            {
                settings.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = CameraSim.Address($"{camera}/main").ToString(), SilenceSeconds = 5, Recorded = true });
            }

            settings.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = CameraSim.Address($"{camera}/sub").ToString(), SilenceSeconds = 5, Recorded = true });
            desired.Cameras.Add(settings);
        }

        Wire.ApplyReply reply = await TcpClient().ApplyAsync(desired);
        Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        Assert.True(await UntilAsync(() => Core.Streams.Count > 0 && Core.Streams.All(stream => stream.FramesReceived > 0)), "the simulator's streams never delivered");
    }

    private Wire.MediaCoreControl.MediaCoreControlClient TcpClient()
    {
        X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(Keys, ServeHost.IdentityFileName), TimeProvider.System);
        _owned.Add(identity);
        var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [identity];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(identity, presented);
        Uri address = new(_app!.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(candidate => candidate.StartsWith("https://", StringComparison.Ordinal)));
        var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        _owned.Add(channel);
        return new Wire.MediaCoreControl.MediaCoreControlClient(channel);
    }

    private Wire.MediaCoreControl.MediaCoreControlClient SocketClient(Action<Socket>? connected = null)
    {
        string path = SocketPath;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await client.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellation);
                    connected?.Invoke(client);
                    return new NetworkStream(client, ownsSocket: true);
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            },
        };
        var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        _owned.Add(channel);
        return new Wire.MediaCoreControl.MediaCoreControlClient(channel);
    }

    private async Task<bool> IsClosedBeforeHttpAsync()
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), timeout.Token);
        try
        {
            await socket.SendAsync("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8.ToArray(), timeout.Token);
            byte[] answer = new byte[64];
            return await socket.ReceiveAsync(answer, timeout.Token) == 0;
        }
        catch (SocketException)
        {
            return true;
        }
    }
}

/// <summary>A test that needs the Linux kernel's <c>SO_PEERCRED</c>; skipped elsewhere with the reason.</summary>
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "SO_PEERCRED exists on Linux only; the media core refuses every peer of the feed's socket where the kernel cannot be asked.";
        }
    }
}

/// <summary>A test that needs the Linux kernel's <c>SO_PEERCRED</c> and the simulator; skipped with the reason when either is missing.</summary>
internal sealed class LinuxSimulatorFactAttribute : FactAttribute
{
    public LinuxSimulatorFactAttribute()
    {
        Skip = !OperatingSystem.IsLinux()
            ? "SO_PEERCRED exists on Linux only; the media core refuses every peer of the feed's socket where the kernel cannot be asked."
            : CameraSim.SkipReason;
    }
}
