using System.Net;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Media.Host;
using Bullseye.Security;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Recording never depends on the analysis feed (Phase 1d Task 7, review C1 and C2): an AI key that cannot be used, a lock on it
/// that is held, or a feed socket that cannot be made, costs the feed and is said in the status, and the media core starts and
/// records as before. These need no Unix socket and run everywhere.
/// </summary>
public sealed class AnalysisFeedStartTests : IAsyncDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bs-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly StandInCameras _cameras = new();
    private readonly List<IDisposable> _owned = [];
    private WebApplication? _app;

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

    [Fact]
    public async Task An_ai_key_that_cannot_be_used_costs_the_feed_and_the_recording_goes_on()
    {
        Directory.CreateDirectory(Keys);
        await File.WriteAllBytesAsync(Path.Combine(Keys, AiIdentity.FileName), new byte[7]);

        await StartAsync(feedSocket: null);
        await RecordsAsync();

        Wire.Alert alert = await FeedAlertAsync();
        Assert.Contains("holds 7 bytes", alert.Message, StringComparison.Ordinal);
        Assert.Equal(7, new FileInfo(Path.Combine(Keys, AiIdentity.FileName)).Length);
    }

    [Fact]
    public async Task A_held_lock_on_the_ai_key_does_not_hold_up_the_start()
    {
        // The AI host is making its key and holds the lock beside it: the media core never makes that key, so never waits.
        Directory.CreateDirectory(Keys);
        using var held = new FileStream(Path.Combine(Keys, AiIdentity.FileName + ".lock"), FileMode.Create, FileAccess.Write, FileShare.None);
        long before = TimeProvider.System.GetTimestamp();

        await StartAsync(feedSocket: null);

        Assert.True(TimeProvider.System.GetElapsedTime(before) < TimeSpan.FromSeconds(10), "the start waited on the AI host's lock");
        await RecordsAsync();
        Wire.StatusReply status = await TcpClient().GetStatusAsync(new Wire.StatusRequest());
        Assert.DoesNotContain(status.Alerts, alert => alert.Kind == "analysis-feed-unavailable");
        Assert.False(File.Exists(Path.Combine(Keys, AiIdentity.FileName)));
    }

    [Fact]
    public async Task A_feed_socket_that_cannot_be_made_costs_the_feed_and_the_recording_goes_on()
    {
        // A directory where the socket would go: nothing can be bound there.
        string socket = Path.Combine(_root, "run", "f.sock");
        Directory.CreateDirectory(socket);

        await StartAsync(feedSocket: socket);
        await RecordsAsync();

        Wire.Alert alert = await FeedAlertAsync();
        Assert.Contains("cannot be listened on", alert.Message, StringComparison.Ordinal);
    }

    private async Task<Wire.Alert> FeedAlertAsync()
    {
        Wire.StatusReply status = await TcpClient().GetStatusAsync(new Wire.StatusRequest());
        Wire.Alert alert = Assert.Single(status.Alerts, alert => alert.Kind == "analysis-feed-unavailable");
        Assert.Equal(Wire.AlertSeverity.Warning, alert.Severity);
        return alert;
    }

    private async Task StartAsync(string? feedSocket)
    {
        var options = new ServeOptions
        {
            RecordingsRoot = Path.Combine(_root, "recordings"),
            DataDirectory = Path.Combine(_root, "data"),
            KeyDirectory = Keys,
            ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
            FeedSocketPath = feedSocket,
            FeedSocketOff = feedSocket is null,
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
}
