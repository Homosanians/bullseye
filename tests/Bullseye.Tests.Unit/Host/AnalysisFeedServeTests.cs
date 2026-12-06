using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Unit.AiHost;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The analysis feed as the media core serves it in serve mode: its own Unix socket with the peer check in front of HTTP,
/// the identity gate on both endpoints, and the feed itself, over stand-in cameras. The kernel's word on the peer is a
/// stand-in here (the component tests ask the real kernel on Linux); everything else is the real host.
/// </summary>
public sealed class AnalysisFeedServeTests : IAsyncDisposable
{
    private const int AiPid = 4242;
    private const uint BoxUid = 1000;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    /// <summary>The most a test waits for what a busy machine may delay but must come.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bf-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly StandInCameras _cameras = new();
    private readonly List<IDisposable> _owned = [];
    private WebApplication? _app;
    private int? _aiPid = AiPid;

    private string SocketPath => Path.Combine(_root, "run", "f.sock");

    private string Keys => Path.Combine(_root, "keys");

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

        _cameras.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A temporary folder that stays is cleaned later.
        }
    }

    [UnixSocketFact]
    public async Task The_ai_host_identity_may_open_the_feed_and_is_refused_every_other_call()
    {
        await StartAsync();
        await ApplyAsync(withSub: true);
        string ai = AiIdentity.LoadOrCreate(Keys).Token;

        // On the feed's socket: the feed with the AI host's identity, nothing else, and nothing without it.
        Wire.MediaCoreControl.MediaCoreControlClient socket = SocketClient();
        using (AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = socket.OpenAnalysisFeed(Bearer(ai)))
        {
            await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
            Wire.FeedPacket first = await FirstPacketAsync(feed);
            Assert.Equal("gate", first.CameraId);
        }

        RpcException noToken = await Assert.ThrowsAsync<RpcException>(async () => await ReadOneAsync(socket.OpenAnalysisFeed()));
        RpcException otherCall = await Assert.ThrowsAsync<RpcException>(async () => await socket.GetStatusAsync(new Wire.StatusRequest(), Bearer(ai)));
        Assert.Equal(StatusCode.Unauthenticated, noToken.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, otherCall.StatusCode);

        // On the control plane's endpoint: the shared identity works as before, the AI host's token is refused, and so is the feed.
        Wire.MediaCoreControl.MediaCoreControlClient control = TcpClient();
        Assert.Equal(1, (await control.GetStatusAsync(new Wire.StatusRequest())).AppliedVersion);
        RpcException aiOnTcp = await Assert.ThrowsAsync<RpcException>(async () => await control.GetStatusAsync(new Wire.StatusRequest(), Bearer(ai)));
        RpcException feedOnTcp = await Assert.ThrowsAsync<RpcException>(async () => await ReadOneAsync(control.OpenAnalysisFeed(Bearer(ai))));
        Assert.Equal(StatusCode.PermissionDenied, aiOnTcp.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, feedOnTcp.StatusCode);
    }

    [UnixSocketFact]
    public async Task Recorded_reads_are_the_ai_host_identitys_on_the_feed_socket_and_nobodys_on_the_control_endpoint()
    {
        await StartAsync();
        await ApplyAsync(withSub: true);
        string ai = AiIdentity.LoadOrCreate(Keys).Token;
        var window = new Wire.RecordedRead { CameraId = "gate", Role = Wire.StreamRole.Main, FromUnixMs = 1_000, ToUnixMs = 2_000 };

        // On the feed's socket the AI host's identity is answered (a window of 1970 holds nothing); nothing else is.
        Wire.RecordedBatch last = await LastAsync(SocketClient().ReadRecorded(window, Bearer(ai)));
        Assert.True(last.End);
        RpcException noToken = await Assert.ThrowsAsync<RpcException>(() => LastAsync(SocketClient().ReadRecorded(window)));
        Assert.Equal(StatusCode.Unauthenticated, noToken.StatusCode);

        // On the control plane's endpoint: refused with the AI host's token and without it.
        RpcException aiOnTcp = await Assert.ThrowsAsync<RpcException>(() => LastAsync(TcpClient().ReadRecorded(window, Bearer(ai))));
        RpcException controlOnTcp = await Assert.ThrowsAsync<RpcException>(() => LastAsync(TcpClient().ReadRecorded(window)));
        Assert.Equal(StatusCode.PermissionDenied, aiOnTcp.StatusCode);
        Assert.Equal(StatusCode.PermissionDenied, controlOnTcp.StatusCode);
    }

    private static async Task<Wire.RecordedBatch> LastAsync(AsyncServerStreamingCall<Wire.RecordedBatch> call)
    {
        using (call)
        {
            Wire.RecordedBatch? last = null;
            while (await call.ResponseStream.MoveNext(CancellationToken.None))
            {
                last = call.ResponseStream.Current;
            }

            return last ?? throw new InvalidOperationException("The read sent nothing.");
        }
    }

    [UnixSocketFact]
    public async Task A_peer_that_is_not_the_ai_host_is_refused_before_http_starts()
    {
        _aiPid = AiPid + 1;
        await StartAsync();

        Assert.True(await IsClosedBeforeHttpAsync());

        // No pid file: nobody is the AI host.
        _aiPid = null;
        Assert.True(await IsClosedBeforeHttpAsync());
    }

    [UnixSocketFact]
    public async Task The_feed_carries_only_the_sub_stream_and_lets_go_of_it_when_the_client_goes()
    {
        await StartAsync();
        await ApplyAsync(withSub: true);
        MediaCore core = _app!.Services.GetRequiredService<MediaCore>();
        Assert.True(await UntilAsync(() => core.Streams.Count == 2 && core.Streams.All(stream => stream.FramesReceived > 0)));
        LiveHub main = core.Streams.Single(stream => stream.Role == StreamRole.Main).Hub;
        LiveHub sub = core.Streams.Single(stream => stream.Role == StreamRole.Sub).Hub;

        // Nothing subscribes while no feed is open.
        Assert.Equal((0, 0), (main.Feeds, sub.Feeds));

        string ai = AiIdentity.LoadOrCreate(Keys).Token;
        using var gone = new CancellationTokenSource();
        AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = SocketClient().OpenAnalysisFeed(Bearer(ai), cancellationToken: gone.Token);
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
        await FirstPacketAsync(feed);
        Assert.Equal((0, 1), (main.Feeds, sub.Feeds));

        await gone.CancelAsync();
        feed.Dispose();
        Assert.True(await UntilAsync(() => sub.Feeds == 0, TimeSpan.FromSeconds(1)), "the sub stream's feed subscription outlived its call by a second");
        Assert.Equal(0, main.Feeds);
    }

    [UnixSocketFact]
    public async Task An_ai_host_that_stops_reading_with_its_call_open_is_cut_and_let_go_of_at_the_write_deadline()
    {
        await StartAsync(writeDeadline: TimeSpan.FromSeconds(2));
        await ApplyAsync(withSub: true);
        MediaCore core = _app!.Services.GetRequiredService<MediaCore>();
        LiveHub sub = core.Streams.Single(stream => stream.Role == StreamRole.Sub).Hub;
        string ai = AiIdentity.LoadOrCreate(Keys).Token;

        // A real HTTP/2 stream whose reader takes the first batch and then nothing: the flow-control windows fill.
        using AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = SocketClient().OpenAnalysisFeed(Bearer(ai));
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
        await FirstPacketAsync(feed);
        // Frames come until the media core ends the call, however slowly a busy machine lets either side run.
        AnalysisFeeds feeds = _app.Services.GetRequiredService<AnalysisFeeds>();
        StandInSession camera = _cameras.Last("gate/sub");
        long stalledAt = TimeProvider.System.GetTimestamp();
        while (TimeProvider.System.GetElapsedTime(stalledAt) < Patience && feeds.IsOpen)
        {
            camera.Deliver(groups: 50);
            await Task.Delay(5);
        }

        // The call is ended by the media core itself, though the client neither cancelled nor went, and holds nothing.
        // The subscriptions are let go of a moment before the call is over: the three are waited for together.
        Assert.True(
            await UntilAsync(() => sub.Feeds == 0 && core.LiveBudget.UsedBytes == 0 && !feeds.IsOpen, Patience),
            $"{sub.Feeds} feed(s), {core.LiveBudget.UsedBytes} bytes charged, the call {(feeds.IsOpen ? "still open" : "over")}");
    }

    [UnixSocketFact]
    public async Task A_camera_without_a_sub_stream_is_refused()
    {
        await StartAsync();
        await ApplyAsync(withSub: false);
        string ai = AiIdentity.LoadOrCreate(Keys).Token;

        using AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed = SocketClient().OpenAnalysisFeed(Bearer(ai));
        await feed.RequestStream.WriteAsync(new Wire.FeedControl { AddCameraIds = { "gate" } });
        using var limit = new CancellationTokenSource(Soon);
        Assert.True(await feed.ResponseStream.MoveNext(limit.Token));

        Wire.FeedEnded ended = Assert.Single(feed.ResponseStream.Current.Ended);
        Assert.Equal(("gate", "refused"), (ended.CameraId, ended.Reason));
        Assert.Empty(feed.ResponseStream.Current.Packets);
    }

    private static Metadata Bearer(string token) => new() { { "authorization", "Bearer " + token } };

    private static async Task<Wire.FeedPacket> FirstPacketAsync(AsyncDuplexStreamingCall<Wire.FeedControl, Wire.FeedBatch> feed)
    {
        using var limit = new CancellationTokenSource(Soon);
        while (await feed.ResponseStream.MoveNext(limit.Token))
        {
            if (feed.ResponseStream.Current.Packets.Count > 0)
            {
                return feed.ResponseStream.Current.Packets[0];
            }
        }

        throw new InvalidOperationException("The feed ended without a packet.");
    }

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

    private async Task StartAsync(TimeSpan? writeDeadline = null)
    {
        var options = new ServeOptions
        {
            RecordingsRoot = Path.Combine(_root, "recordings"),
            DataDirectory = Path.Combine(_root, "data"),
            KeyDirectory = Keys,
            ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
            FeedSocketPath = SocketPath,
            ReadPeer = _ => new PeerCredentials(AiPid, BoxUid, BoxUid),
            ExpectedUid = BoxUid,
            AiPid = () => _aiPid,
            FeedWriteDeadline = writeDeadline,
        };
        _app = ServeHost.Build(
            options,
            builder =>
            {
                builder.Services.AddSingleton<Func<string, VolumeFigures?>>(_ => new VolumeFigures(1L << 40, 1L << 40));
                builder.Services.AddSingleton(new MediaCoreOptions { Sessions = _cameras.Sessions });
            },
            TextWriter.Null);
        await _app.StartAsync();
    }

    private async Task ApplyAsync(bool withSub)
    {
        var camera = new Wire.CameraSettings
        {
            Id = "gate",
            Retention = new Wire.RetentionSettings { TotalDays = 30 },
            Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true } },
        };
        if (withSub)
        {
            camera.Streams.Add(new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = "rtsp://192.0.2.10/sub", SilenceSeconds = 20, Recorded = true });
        }

        Wire.ApplyReply reply = await TcpClient().ApplyAsync(new Wire.DesiredConfiguration
        {
            Version = 1,
            SegmentSeconds = 60,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
            Cameras = { camera },
        });
        Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") >= 1 && (!withSub || _cameras.Began("gate/sub") >= 1)));
    }

    private Wire.MediaCoreControl.MediaCoreControlClient TcpClient()
    {
        X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(Keys, ServeHost.IdentityFileName), TimeProvider.System);
        _owned.Add(identity);
        var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [identity];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(identity, presented);
        Uri address = new(_app!.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith("https://", StringComparison.Ordinal)));
        var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        _owned.Add(channel);
        return new Wire.MediaCoreControl.MediaCoreControlClient(channel);
    }

    private Wire.MediaCoreControl.MediaCoreControlClient SocketClient()
    {
        string socket = SocketPath;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await client.ConnectAsync(new UnixDomainSocketEndPoint(socket), cancellation);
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

    /// <summary>Speaks the first bytes of HTTP/2 on the socket: a server that took the connection answers with its settings at once.</summary>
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
