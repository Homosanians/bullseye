using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Unit.AiHost;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// What the media core finds at the analysis feed's socket path before it listens. A socket node an earlier media core left
/// when it ended uncleanly is removed, or the feed could never listen again. Nothing else is: not a socket another process
/// still listens on, not a regular file, not a directory, and nothing but the one path. Whatever is refused costs the feed
/// alone, said in the status, and the media core starts and records. Linux behaviour, run where the machine can connect a
/// Unix socket (the CI's Linux).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class FeedStaleSocketTests : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bt-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly StandInCameras _cameras = new();
    private readonly List<IDisposable> _owned = [];
    private WebApplication? _app;

    private string Run => Path.Combine(_root, "run");

    private string SocketPath => Path.Combine(Run, "f.sock");

    private string Keys => Path.Combine(_root, "keys");

    public async ValueTask DisposeAsync()
    {
        foreach (IDisposable owned in _owned)
        {
            owned.Dispose();
        }

        await StopAsync();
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

    [LinuxSocketFact]
    public async Task A_socket_nobody_listens_on_is_removed_and_the_feed_listens()
    {
        AiLinkRig.LeaveStaleSocket(SocketPath);
        Assert.Equal(SocketError.ConnectionRefused, ConnectError(SocketPath));

        await StartAsync();

        Assert.Equal(SocketError.Success, ConnectError(SocketPath));
        await NoFeedAlertAsync();
    }

    [LinuxSocketFact]
    public async Task A_stale_socket_beside_the_feeds_own_is_not_touched()
    {
        string other = Path.Combine(Run, "other.sock");
        AiLinkRig.LeaveStaleSocket(other);
        AiLinkRig.LeaveStaleSocket(SocketPath);

        await StartAsync();

        Assert.True(File.Exists(other));
        Assert.Equal(SocketError.ConnectionRefused, ConnectError(other));
        Assert.Equal(SocketError.Success, ConnectError(SocketPath));
    }

    [LinuxSocketFact]
    public async Task A_second_start_on_the_same_path_is_harmless()
    {
        AiLinkRig.LeaveStaleSocket(SocketPath);
        await StartAsync();
        await StopAsync();

        await StartAsync();

        Assert.Equal(SocketError.Success, ConnectError(SocketPath));
        await NoFeedAlertAsync();
    }

    [LinuxSocketFact]
    public async Task A_socket_another_process_listens_on_is_kept_and_costs_the_feed_alone()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        listener.Listen(4);

        await StartAsync();
        await RecordsAsync();

        Wire.Alert alert = await FeedAlertAsync();
        Assert.Contains("already listens", alert.Message, StringComparison.Ordinal);
        Assert.Contains("BULLSEYE_MEDIA_FEED_SOCKET", alert.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(SocketPath));
        Assert.Equal(SocketError.Success, ConnectError(SocketPath));
    }

    [LinuxSocketFact]
    public async Task A_regular_file_at_the_path_is_never_deleted_and_costs_the_feed_alone()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await File.WriteAllTextAsync(SocketPath, "not a socket");

        await StartAsync();
        await RecordsAsync();

        Wire.Alert alert = await FeedAlertAsync();
        Assert.Contains("not a socket", alert.Message, StringComparison.Ordinal);
        Assert.Contains("BULLSEYE_MEDIA_FEED_SOCKET", alert.Message, StringComparison.Ordinal);
        Assert.Equal("not a socket", await File.ReadAllTextAsync(SocketPath));
    }

    [LinuxSocketFact]
    public async Task A_directory_at_the_path_is_never_deleted_and_costs_the_feed_alone()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(SocketPath);
        string inside = Path.Combine(SocketPath, "kept.txt");
        await File.WriteAllTextAsync(inside, "kept");

        await StartAsync();
        await RecordsAsync();

        Wire.Alert alert = await FeedAlertAsync();
        Assert.Contains("not a socket", alert.Message, StringComparison.Ordinal);
        Assert.Equal("kept", await File.ReadAllTextAsync(inside));
    }

    private async Task<Wire.Alert> FeedAlertAsync()
    {
        Wire.StatusReply status = await TcpClient().GetStatusAsync(new Wire.StatusRequest());
        Wire.Alert alert = Assert.Single(status.Alerts, alert => alert.Kind == "analysis-feed-unavailable");
        Assert.Equal(Wire.AlertSeverity.Warning, alert.Severity);
        return alert;
    }

    private async Task NoFeedAlertAsync()
    {
        Wire.StatusReply status = await TcpClient().GetStatusAsync(new Wire.StatusRequest());
        Assert.DoesNotContain(status.Alerts, alert => alert.Kind == "analysis-feed-unavailable");
    }

    private async Task StartAsync()
    {
        var options = new ServeOptions
        {
            RecordingsRoot = Path.Combine(_root, "recordings"),
            DataDirectory = Path.Combine(_root, "data"),
            KeyDirectory = Keys,
            ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
            FeedSocketPath = SocketPath,
            ReadPeer = _ => new PeerCredentials(1, 1, 1),
            ExpectedUid = 1,
            AiPid = () => 1,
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

    private async Task StopAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }

    /// <summary>A camera is applied, and its frames reach a segment.</summary>
    private async Task RecordsAsync()
    {
        Wire.ApplyReply reply = await TcpClient().ApplyAsync(new Wire.DesiredConfiguration
        {
            Version = 1,
            SegmentSeconds = 60,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
            Cameras =
            {
                new Wire.CameraSettings
                {
                    Id = "gate",
                    Retention = new Wire.RetentionSettings { TotalDays = 30 },
                    Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true } },
                },
            },
        });
        Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        MediaCore core = _app!.Services.GetRequiredService<MediaCore>();
        Assert.True(SpinWait.SpinUntil(() => _cameras.Began("gate/main") == 1, Soon));
        _cameras.Last("gate/main").Deliver(groups: 5);
        Assert.True(SpinWait.SpinUntil(() => core.Status().Any(stream => stream.FramesWritten > 0), Soon), "nothing was recorded");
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

    private static SocketError ConnectError(string path)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            client.Connect(new UnixDomainSocketEndPoint(path));
            return SocketError.Success;
        }
        catch (SocketException error)
        {
            return error.SocketErrorCode;
        }
    }
}
