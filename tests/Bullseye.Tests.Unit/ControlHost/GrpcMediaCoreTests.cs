using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The gRPC link against a stand-in media core on a real loopback socket with real mutual TLS.</summary>
public sealed class GrpcMediaCoreTests : IDisposable
{
    private const string MadeUpUser = "u-7f3c-made-up-viewer";
    private const string MadeUpPassword = "p-91ae-made-up-password-x";

    private readonly TempDirectory _directory = new();

    private string Keys => Path.Combine(_directory.Path, "keys");

    private string IdentityFile => Path.Combine(Keys, GrpcMediaCore.IdentityFileName);

    public void Dispose() => _directory.Dispose();

    /// <summary>A client on a clock that is never advanced unless the test does it, so no limit fires under load.</summary>
    private GrpcMediaCore Client(Uri address, TimeProvider? time = null, ILoggerFactory? loggers = null) =>
        new(new ControlOptions { DataDirectory = _directory.Path, KeyDirectory = Keys, MediaCoreAddress = address }, time ?? new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)), loggers);

    private static Wire.DesiredConfiguration WithALogin(long version) => new()
    {
        Version = version,
        SegmentSeconds = 60,
        SpaceLimitPercent = 90,
        GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
        Cameras =
        {
            new Wire.CameraSettings
            {
                Id = "gate",
                UserName = MadeUpUser,
                Password = MadeUpPassword,
                Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true } },
                Retention = new Wire.RetentionSettings { TotalDays = 30 },
            },
        },
    };

    private string OwnHash()
    {
        using X509Certificate2 own = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        return own.GetCertHashString(HashAlgorithmName.SHA256);
    }

    [Fact]
    public async Task Both_ends_with_the_one_identity_talk_and_the_server_sees_that_identity()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using GrpcMediaCore media = Client(server.Address);

        Wire.StatusReply status = await media.GetStatusAsync(CancellationToken.None);
        Wire.ApplyReply reply = await media.ApplyAsync(WithALogin(4), CancellationToken.None);

        Assert.Equal(3, status.AppliedVersion);
        Assert.Equal((4L, Wire.ApplyOutcome.Applied), (reply.AppliedVersion, reply.Outcome));
        Wire.DesiredConfiguration received = Assert.Single(server.Calls.Applied);
        Assert.Equal((MadeUpUser, MadeUpPassword), (received.Cameras[0].UserName, received.Cameras[0].Password));
        Assert.All(server.Calls.ClientCertificates, hash => Assert.Equal(OwnHash(), hash));
    }

    [Fact]
    public async Task A_server_with_another_identity_is_refused_before_anything_is_sent_and_the_message_names_no_host()
    {
        string otherFile = Path.Combine(_directory.Path, "other", GrpcMediaCore.IdentityFileName);
        await using MediaCoreTestServer stranger = await MediaCoreTestServer.StartAsync(otherFile);
        using GrpcMediaCore media = Client(stranger.Address);

        MediaUnavailableException refused = await Assert.ThrowsAsync<MediaUnavailableException>(() => media.ApplyAsync(WithALogin(4), CancellationToken.None));

        Assert.Empty(stranger.Calls.Applied);
        Assert.Equal(0, stranger.Calls.Requests);
        Assert.DoesNotContain("127.0.0.1", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(stranger.Address.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_without_the_identity_is_refused_by_the_media_core()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using X509Certificate2 serverIdentity = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using var handler = new SocketsHttpHandler();

        // Knows the server, as anyone who can read its certificate could, but has no certificate to show.
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(serverIdentity, presented);
        using var channel = GrpcChannel.ForAddress(server.Address, new GrpcChannelOptions { HttpHandler = handler });
        var stranger = new Wire.MediaCoreControl.MediaCoreControlClient(channel);

        await Assert.ThrowsAsync<RpcException>(async () => await stranger.GetStatusAsync(new Wire.StatusRequest()));

        Assert.Equal(0, server.Calls.Requests);
    }

    [Fact]
    public async Task A_client_with_another_identity_is_refused_by_the_media_core()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using X509Certificate2 serverIdentity = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using X509Certificate2 other = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "other", GrpcMediaCore.IdentityFileName), TimeProvider.System);
        using var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [other];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(serverIdentity, presented);
        using var channel = GrpcChannel.ForAddress(server.Address, new GrpcChannelOptions { HttpHandler = handler });
        var stranger = new Wire.MediaCoreControl.MediaCoreControlClient(channel);

        await Assert.ThrowsAsync<RpcException>(async () => await stranger.GetStatusAsync(new Wire.StatusRequest()));

        Assert.Equal(0, server.Calls.Requests);
    }

    [Fact]
    public async Task A_media_core_that_is_not_listening_does_not_answer()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        }

        using GrpcMediaCore media = Client(new Uri($"https://127.0.0.1:{port}/"));

        MediaUnavailableException down = await Assert.ThrowsAsync<MediaUnavailableException>(() => media.GetStatusAsync(CancellationToken.None));

        Assert.DoesNotContain("127.0.0.1", down.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_media_core_that_does_not_answer_within_the_time_limit_counts_as_not_answering()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        server.Calls.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
        using GrpcMediaCore media = Client(server.Address, time);

        Task<Wire.StatusReply> asked = media.GetStatusAsync(CancellationToken.None);
        Assert.Equal(GrpcMediaCore.CallTimeout, await time.NextDelayAsync());
        time.Advance(GrpcMediaCore.CallTimeout - TimeSpan.FromTicks(1));
        Assert.False(asked.IsCompleted);
        time.Advance(TimeSpan.FromTicks(1));

        await Assert.ThrowsAsync<MediaUnavailableException>(() => asked);
        server.Calls.Hold.SetResult();
    }

    [Fact]
    public async Task A_caller_that_gives_up_gets_a_cancellation_not_an_outage()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        server.Calls.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using GrpcMediaCore media = Client(server.Address);
        using var cancel = new CancellationTokenSource();

        Task<Wire.StatusReply> asked = media.GetStatusAsync(cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        server.Calls.Hold.SetResult();
    }

    [Fact]
    public async Task A_configuration_the_media_core_refuses_whole_is_a_refusal_with_its_reason()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        server.Calls.RefuseWith = "The segment length must be 2 to 600 seconds.";
        using GrpcMediaCore media = Client(server.Address);

        MediaRefusedException refused = await Assert.ThrowsAsync<MediaRefusedException>(() => media.ApplyAsync(WithALogin(4), CancellationToken.None));

        Assert.Equal("The segment length must be 2 to 600 seconds.", refused.Message);
    }

    [Fact]
    public async Task No_line_either_end_logs_holds_the_login_even_with_grpc_logging_at_trace()
    {
        var logs = new CapturedLogs();
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile, logs);
        using var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        using GrpcMediaCore media = Client(server.Address, loggers: loggers);

        await media.ApplyAsync(WithALogin(4), CancellationToken.None);
        await media.GetStatusAsync(CancellationToken.None);
        server.Calls.RefuseWith = "Camera gate cannot be used.";
        MediaRefusedException refused = await Assert.ThrowsAsync<MediaRefusedException>(() => media.ApplyAsync(WithALogin(5), CancellationToken.None));

        // Both ends' gRPC lines are there to be searched, or the test proves nothing.
        Assert.Contains(logs.Lines, line => line.Category.StartsWith("Grpc.Net.Client", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Category.StartsWith("Grpc.AspNetCore", StringComparison.Ordinal));
        Assert.DoesNotContain(MadeUpPassword, logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(MadeUpUser, logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(MadeUpPassword, refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_segment_is_asked_for_with_the_ticket_and_the_range()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using GrpcMediaCore media = Client(server.Address);

        using HttpResponseMessage answer = await media.GetSegmentAsync("gate", "main", 1_791_878_400_250, "ticket-1", "bytes=0-3", CancellationToken.None);

        Assert.Equal([1, 2, 3, 4], await answer.Content.ReadAsByteArrayAsync());
        Assert.Equal(("gate", "main", "1791878400250", "Bearer ticket-1", "bytes=0-3"), Assert.Single(server.Calls.Segments));
        Assert.All(server.Calls.ClientCertificates, hash => Assert.Equal(OwnHash(), hash));
    }

    [Fact]
    public async Task A_live_stream_is_opened_with_the_ticket_through_the_same_identity()
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using GrpcMediaCore media = Client(server.Address);

        using WebSocket socket = await media.OpenLiveAsync("gate", "sub", "ticket-2", false, CancellationToken.None);
        byte[] buffer = new byte[256];
        WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);

        Assert.Equal("gate/sub Bearer ticket-2", Encoding.UTF8.GetString(buffer, 0, received.Count));
        Assert.All(server.Calls.ClientCertificates, hash => Assert.Equal(OwnHash(), hash));
    }

    [Theory]
    [InlineData(true, "?keyframe=asked")]
    [InlineData(false, "")]
    public async Task A_live_stream_for_which_the_camera_was_asked_for_a_keyframe_says_so_to_the_media_core(bool asked, string query)
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        string? seen = null;
        server.Calls.Live = async (context, _, _) =>
        {
            seen = context.Request.QueryString.Value;
            using WebSocket core = await context.WebSockets.AcceptWebSocketAsync();
            await core.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        };
        using GrpcMediaCore media = Client(server.Address);

        using WebSocket socket = await media.OpenLiveAsync("gate", "main", "ticket-3", asked, CancellationToken.None);
        await socket.ReceiveAsync(new byte[16], CancellationToken.None);

        Assert.Equal(query, seen);
    }

    [Theory]
    [InlineData("../gate")]
    [InlineData("Gate")]
    [InlineData("")]
    [InlineData("nul")]
    public async Task An_id_that_is_not_a_directory_name_is_refused_before_anything_is_sent(string id)
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using GrpcMediaCore media = Client(server.Address);

        await Assert.ThrowsAsync<ArgumentException>(() => media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = id, Role = Wire.StreamRole.Main }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetCoverageAsync(new Wire.CoverageRequest { CameraId = id }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetNextFootageAsync(new Wire.NextFootageRequest { CameraId = id, Role = Wire.StreamRole.Main, Count = 1 }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetPreviousFootageAsync(new Wire.PreviousFootageRequest { CameraId = id, Role = Wire.StreamRole.Main, Count = 1 }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetExtentAsync(new Wire.ExtentRequest { CameraId = id }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.StartPreviewAsync(new Wire.PreviewRequest { PreviewId = id, WaitSeconds = 1 }, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.StopPreviewAsync(id, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.OpenLiveAsync(id, "main", "ticket", false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetSegmentAsync(id, "main", 1, "ticket", null, CancellationToken.None));

        Assert.Equal(0, server.Calls.Requests);
    }

    [Theory]
    [InlineData("Main")]
    [InlineData("../main")]
    [InlineData("third")]
    public async Task A_stream_that_is_not_main_or_sub_is_refused_before_anything_is_sent(string stream)
    {
        await using MediaCoreTestServer server = await MediaCoreTestServer.StartAsync(IdentityFile);
        using GrpcMediaCore media = Client(server.Address);

        await Assert.ThrowsAsync<ArgumentException>(() => media.OpenLiveAsync("gate", stream, "ticket", false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => media.GetSegmentAsync("gate", stream, 1, "ticket", null, CancellationToken.None));

        Assert.Equal(0, server.Calls.Requests);
    }

    [Theory]
    [InlineData("https://192.0.2.10:7443/")]
    [InlineData("http://127.0.0.1:7443/")]
    public void Only_an_https_address_on_this_machine_is_spoken_to(string address)
    {
        Assert.Throws<ArgumentException>(() => Client(new Uri(address)));
    }
}
