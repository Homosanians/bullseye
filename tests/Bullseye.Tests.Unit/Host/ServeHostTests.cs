using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.ControlHost;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core as a process runs it in serve mode, on a loopback port of its own with real mutual TLS, spoken to
/// by the control plane's own client (<see cref="GrpcMediaCore"/>). Cameras are stand-ins; both ends run on clocks that
/// only a test moves, so no limit fires under load.
/// </summary>
public sealed class ServeHostTests : IDisposable
{
    private const string MadeUpUser = "u-3e9a-made-up-viewer";
    private const string MadeUpPassword = "p-c41f-made-up-password-y";
    // A cap for a wait on a condition, which returns the moment it holds. Generous, since a loaded machine can starve a test for seconds.
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    private readonly TempDirectory _directory = new();
    private readonly StandInCameras _cameras = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        _cameras.Dispose();
        _directory.Dispose();
    }

    private ServeOptions Options => new()
    {
        RecordingsRoot = Path.Combine(_directory.Path, "recordings"),
        DataDirectory = Path.Combine(_directory.Path, "data"),
        ListenAddress = new IPEndPoint(IPAddress.Loopback, 0),
        LogLevel = LogLevel.Trace,

        // The analysis feed's socket has tests of its own (AnalysisFeedServeTests), on a path short enough for any temp directory.
        FeedSocketOff = true,
    };

    private string IdentityFile => Path.Combine(Options.Keys, ServeHost.IdentityFileName);

    /// <summary>Waits until the condition holds, polling cheaply, for at most <see cref="Soon"/>. False if it never did.</summary>
    private static async Task<bool> UntilAsync(Func<bool> condition) => await UntilAsync(() => Task.FromResult(condition()));

    private static async Task<bool> UntilAsync(Func<Task<bool>> condition)
    {
        using var cap = new CancellationTokenSource(Soon);
        try
        {
            while (!await condition())
            {
                await Task.Delay(5, cap.Token);
            }

            return true;
        }
        catch (OperationCanceledException) when (cap.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// The kinds of the alerts the core raises, once they are the ones <paramref name="expected"/> names, or what they
    /// still were when <see cref="Soon"/> ran out: the caller's assertion then fails with the kinds it saw. An alert is
    /// raised and cleared by work that runs beside the test, so the test waits for the state and does not read it at a fixed moment.
    /// </summary>
    private static async Task<string[]> AlertKindsAsync(Func<Task<Wire.StatusReply>> status, string[] expected)
    {
        string[] seen = [];
        await UntilAsync(async () =>
        {
            seen = [.. (await status()).Alerts.Select(alert => alert.Kind).Order(StringComparer.Ordinal)];
            return seen.SequenceEqual(expected);
        });
        return seen;
    }

    // The core reads the volume into its index in the background after it starts, and answers "unavailable" to
    // a listing until it has: so a test that lists or reports on segments starts after that, however slow the machine.
    // A test whose volume cannot be listed (waitForIndex false) never gets there.
    private async Task<WebApplication> StartAsync(ILoggerProvider? logs = null, StandInCameras? cameras = null, Action<WebApplicationBuilder>? also = null, bool waitForIndex = true)
    {
        WebApplication app = Build(logs, cameras, also);
        await app.StartAsync();
        if (waitForIndex)
        {
            SegmentIndex index = app.Services.GetRequiredService<SegmentIndex>();
            Assert.True(await UntilAsync(() => index.IsComplete), "the core never finished reading the volume into its index");
        }

        return app;
    }

    private WebApplication Build(ILoggerProvider? logs = null, StandInCameras? cameras = null, Action<WebApplicationBuilder>? also = null) =>
        ServeHost.Build(
            Options,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(_time);

                // A roomy, empty volume of its own: what the real disk has free is no business of these tests, and a disk that
                // cannot hold the 90 % limit makes the retention pass add an alert at a moment that depends on the machine's speed.
                builder.Services.AddSingleton<Func<string, VolumeFigures?>>(_ => new VolumeFigures(1L << 40, 1L << 40));
                builder.Services.AddSingleton(new MediaCoreOptions { Sessions = (cameras ?? _cameras).Sessions });
                if (logs is not null)
                {
                    builder.Logging.AddProvider(logs);
                }

                also?.Invoke(builder);
            },
            TextWriter.Null);

    private static Uri Address(WebApplication app) =>
        new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

    private GrpcMediaCore Client(WebApplication app, ILoggerFactory? loggers = null, string? keys = null) =>
        new(new ControlOptions { DataDirectory = _directory.Path, KeyDirectory = keys ?? Options.Keys, MediaCoreAddress = Address(app) }, _time, loggers);

    private static Wire.DesiredConfiguration Desired(long version, string user = MadeUpUser, string password = MadeUpPassword) => new()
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
                UserName = user,
                Password = password,
                Retention = new Wire.RetentionSettings { TotalDays = 30 },
                Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true } },
            },
        },
    };

    private static Wire.MediaCoreControl.MediaCoreControlClient Stranger(Uri address, X509Certificate2 server, X509Certificate2? shown, out IDisposable owned)
    {
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(server, presented);
        if (shown is not null)
        {
            handler.SslOptions.ClientCertificates = [shown];
        }

        var channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        owned = channel;
        return new Wire.MediaCoreControl.MediaCoreControlClient(channel);
    }

    [Fact]
    public async Task The_control_planes_own_client_applies_and_reads_back_over_mutual_tls_with_the_one_identity()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);

        Wire.ApplyReply reply = await media.ApplyAsync(Desired(4), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));
        Wire.StatusReply status = await media.GetStatusAsync(CancellationToken.None);

        Assert.Equal((4L, Wire.ApplyOutcome.Applied, 1), (reply.AppliedVersion, reply.Outcome, reply.StreamsStarted));
        Assert.Equal(4, status.AppliedVersion);
        Assert.Equal("gate", Assert.Single(status.Streams).CameraId);
        Assert.Equal(Wire.ContractRevision.Current, status.ContractRevision);
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), status.StartedUnixMs);
        Assert.Equal((MadeUpUser, MadeUpPassword), (_cameras.Last("gate/main").Options.UserName, _cameras.Last("gate/main").Options.Password));
        await app.StopAsync();
    }

    [Fact]
    public async Task A_caller_with_another_identity_or_none_is_refused_and_the_client_refuses_a_server_with_another()
    {
        await using WebApplication app = await StartAsync();
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using X509Certificate2 theirs = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, "other", ServeHost.IdentityFileName), TimeProvider.System);

        Wire.MediaCoreControl.MediaCoreControlClient stranger = Stranger(Address(app), ours, theirs, out IDisposable strangerChannel);
        Wire.MediaCoreControl.MediaCoreControlClient nobody = Stranger(Address(app), ours, null, out IDisposable nobodyChannel);
        using (strangerChannel)
        using (nobodyChannel)
        {
            await Assert.ThrowsAsync<RpcException>(async () => await stranger.GetStatusAsync(new Wire.StatusRequest()));
            await Assert.ThrowsAsync<RpcException>(async () => await nobody.GetStatusAsync(new Wire.StatusRequest()));
        }

        // The control plane's client with another identity file trusts neither the server nor is trusted by it.
        using GrpcMediaCore other = Client(app, keys: Path.Combine(_directory.Path, "other"));
        await Assert.ThrowsAsync<MediaUnavailableException>(() => other.GetStatusAsync(CancellationToken.None));

        Wire.MediaCoreControl.MediaCoreControlClient member = Stranger(Address(app), ours, ours, out IDisposable memberChannel);
        using (memberChannel)
        {
            Assert.Equal(0, (await member.GetStatusAsync(new Wire.StatusRequest())).AppliedVersion);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task The_listener_speaks_http_1_too_for_the_live_websocket_with_the_same_identity()
    {
        await using WebApplication app = await StartAsync();
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [ours];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(ours, presented);
        using var http = new HttpClient(handler);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Address(app), "/nothing-here")) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        using HttpResponseMessage answer = await http.SendAsync(request);

        Assert.Equal((HttpVersion.Version11, HttpStatusCode.NotFound), (answer.Version, answer.StatusCode));
        await app.StopAsync();
    }

    [Fact]
    public async Task An_identity_long_past_its_dates_still_joins_the_two_processes()
    {
        // Ten years is the identity's life; what is trusted is that it is this certificate, not its dates. Made 11 years ago.
        using (SharedIdentity.LoadOrCreate(IdentityFile, new ManualTimeProvider(_time.GetUtcNow().AddYears(-11))))
        {
        }

        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);

        Assert.Equal(0, (await media.GetStatusAsync(CancellationToken.None)).AppliedVersion);
        await app.StopAsync();
    }

    [Fact]
    public async Task The_identity_is_disposed_with_the_host()
    {
        WebApplication app = await StartAsync();
        X509Certificate2 identity = app.Services.GetRequiredService<X509Certificate2>();
        Assert.NotEqual(IntPtr.Zero, identity.Handle);

        await app.StopAsync();
        await app.DisposeAsync();

        Assert.Equal(IntPtr.Zero, identity.Handle);
    }

    [Fact]
    public async Task A_configuration_refused_whole_comes_back_as_its_plain_reason()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        Wire.DesiredConfiguration broken = Desired(4);
        broken.SegmentSeconds = 1;

        MediaRefusedException refused = await Assert.ThrowsAsync<MediaRefusedException>(() => media.ApplyAsync(broken, CancellationToken.None));

        Assert.Equal("The segment length must be between 2 and 600 seconds.", refused.Message);
        Assert.Equal(0, (await media.GetStatusAsync(CancellationToken.None)).AppliedVersion);
        await app.StopAsync();
    }

    [Fact]
    public async Task No_line_of_either_end_holds_the_login_even_with_every_category_at_trace()
    {
        var logs = new CapturedLogs();
        await using WebApplication app = await StartAsync(logs);
        using var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        using GrpcMediaCore media = Client(app, loggers);

        await media.ApplyAsync(Desired(4), CancellationToken.None);
        await media.GetStatusAsync(CancellationToken.None);
        Wire.DesiredConfiguration refusedWhole = Desired(5);
        refusedWhole.SegmentSeconds = 0;
        await Assert.ThrowsAsync<MediaRefusedException>(() => media.ApplyAsync(refusedWhole, CancellationToken.None));
        Wire.DesiredConfiguration refusedCamera = Desired(6);
        refusedCamera.Cameras[0].Streams[0].Address = $"rtsp://{MadeUpUser}:{MadeUpPassword}@192.0.2.10/main";
        Wire.ApplyReply reply = await media.ApplyAsync(refusedCamera, CancellationToken.None);
        await media.StartPreviewAsync(
            new Wire.PreviewRequest
            {
                PreviewId = "p1",
                UserName = MadeUpUser,
                Password = MadeUpPassword,
                WaitSeconds = 5,
                LifetimeSeconds = 60,
                Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main" } },
            },
            CancellationToken.None);
        await media.StopPreviewAsync("p1", CancellationToken.None);
        await app.StopAsync();

        // Both ends' gRPC lines are there to be searched, and the core's own, or the test proves nothing.
        Assert.Contains(logs.Lines, line => line.Category.StartsWith("Grpc.Net.Client", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Category.StartsWith("Grpc.AspNetCore", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Category == "Bullseye.Media.Host" && line.Message.Contains("Preview p1 started", StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Category == "Bullseye.Media.Host" && line.Message.Contains("is refused", StringComparison.Ordinal));
        Assert.DoesNotContain(MadeUpPassword, logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(MadeUpUser, logs.Text, StringComparison.Ordinal);
        Assert.All(reply.Refused, refusal => Assert.DoesNotContain(MadeUpPassword, refusal.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_core_that_was_told_what_to_record_records_it_again_after_a_restart_with_nobody_connected()
    {
        await using (WebApplication first = await StartAsync())
        {
            using GrpcMediaCore media = Client(first);
            await media.ApplyAsync(Desired(9), CancellationToken.None);
            await first.StopAsync();
        }

        // The same stand-in cameras, whose frames go on later than the first run's, as a real camera's would.
        await using WebApplication second = await StartAsync();

        // Nobody has connected: the core runs what was saved, version and login included.
        MediaCore core = second.Services.GetRequiredService<MediaCore>();
        Assert.Equal(9, core.Configuration.Version);
        Assert.Equal("gate", Assert.Single(core.Streams).CameraId);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 2));
        Assert.Equal((MadeUpUser, MadeUpPassword), (_cameras.Last("gate/main").Options.UserName, _cameras.Last("gate/main").Options.Password));
        Assert.Empty(await AlertKindsAsync(() => Task.FromResult(second.Services.GetRequiredService<MediaControl>().Status()), []));

        // The push at the connect that follows changes nothing that runs.
        using GrpcMediaCore media2 = Client(second);
        Wire.ApplyReply reply = await media2.ApplyAsync(Desired(9), CancellationToken.None);
        Assert.Equal((Wire.ApplyOutcome.Applied, 0, 0, 0), (reply.Outcome, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted));
        Assert.Equal(2, _cameras.Began("gate/main"));
        await second.StopAsync();
    }

    [Fact]
    public async Task A_large_archive_does_not_hold_up_the_start_the_core_listens_and_records_while_the_volume_is_still_looked_over()
    {
        // 108 s of silence on a box with weeks of footage (2026-11-08): the start listed the whole volume for partial files
        // before anything listened or recorded. A synthetic archive of 14 streams by half a day of one-minute segments, and a
        // recovery held at its start: the core must listen, take a configuration and record all the same, at once.
        string recordings = Options.RecordingsRoot;
        var hour = new DateTimeOffset(2026, 10, 13, 0, 0, 0, TimeSpan.Zero);
        for (int camera = 0; camera < 7; camera++)
        {
            foreach (StreamRole stream in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
            {
                for (int minute = 0; minute < 12 * 60; minute++)
                {
                    string file = Path.Combine(recordings, SegmentPath.For(new SegmentId($"old{camera}", stream, hour.AddMinutes(minute))));
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file, []);
                }
            }
        }

        string partial = Path.Combine(recordings, SegmentPath.For(new SegmentId("old0", StreamRole.Main, hour.AddHours(12)))) + FileSegmentStore.PartialSuffix;
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        File.WriteAllBytes(partial, [0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p']);

        using var recoveryBegan = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await using WebApplication app = await StartAsync(
            also: builder => builder.Services.AddSingleton(_ => new FileSegmentStore(recordings)
            {
                RecoveryBegins = () =>
                {
                    recoveryBegan.Set();
                    release.Wait(Soon);
                },
            }),
            waitForIndex: false);
        TimeSpan started = watch.Elapsed;
        try
        {
            Assert.True(started < TimeSpan.FromSeconds(10), $"the start took {started.TotalSeconds:F1} s");
            using GrpcMediaCore media = Client(app);
            await media.ApplyAsync(Desired(9), CancellationToken.None);
            Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));
            Assert.True(recoveryBegan.IsSet);
            Assert.True(File.Exists(partial));
        }
        finally
        {
            release.Set();
        }

        Assert.True(await UntilAsync(() => !File.Exists(partial)), "the partial file was never put right");
        await app.StopAsync();
    }

    [Fact]
    public async Task A_damaged_saved_configuration_starts_the_core_empty_and_says_so_instead_of_failing_every_start()
    {
        Directory.CreateDirectory(Options.DataDirectory);
        await File.WriteAllBytesAsync(Path.Combine(Options.DataDirectory, AppliedConfigurationFile.FileName), [1, 2, 3, 4, 5]);

        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        Wire.StatusReply status = await media.GetStatusAsync(CancellationToken.None);

        Assert.Equal(0, status.AppliedVersion);
        Assert.Empty(status.Streams);
        Assert.Equal(["saved-configuration-unreadable"], await AlertKindsAsync(() => media.GetStatusAsync(CancellationToken.None), ["saved-configuration-unreadable"]));

        await media.ApplyAsync(Desired(2), CancellationToken.None);
        Assert.Empty(await AlertKindsAsync(() => media.GetStatusAsync(CancellationToken.None), []));
        Assert.Equal(2, app.Services.GetRequiredService<AppliedConfigurationFile>().Load()!.Version);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_preview_past_the_limit_reaches_the_control_plane_as_a_refusal_that_says_the_limit_was_reached()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        Wire.PreviewRequest Preview(string id) => new() { PreviewId = id, WaitSeconds = 5, LifetimeSeconds = 600, Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = $"rtsp://192.0.2.10/{id}" } } };
        for (int i = 0; i < PreviewStreams.MaxPreviews; i++)
        {
            await media.StartPreviewAsync(Preview($"p{i}"), CancellationToken.None);
        }

        MediaRefusedException refused = await Assert.ThrowsAsync<MediaRefusedException>(() => media.StartPreviewAsync(Preview("p9"), CancellationToken.None));

        Assert.True(refused.LimitReached);
        Assert.Equal(PreviewStreams.LimitMessage, refused.Message);
        Assert.Equal(PreviewStreams.MaxPreviews, app.Services.GetRequiredService<PreviewStreams>().Count);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_media_key_that_is_not_a_key_is_moved_aside_and_the_core_starts_empty_instead_of_failing_every_start()
    {
        Directory.CreateDirectory(Options.Keys);
        string key = Path.Combine(Options.Keys, ServeHost.KeyFileName);
        await File.WriteAllBytesAsync(key, [1, 2, 3, 4, 5]);

        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        Wire.StatusReply status = await media.GetStatusAsync(CancellationToken.None);

        Assert.Equal(0, status.AppliedVersion);
        Assert.Equal(["saved-configuration-unreadable"], await AlertKindsAsync(() => media.GetStatusAsync(CancellationToken.None), ["saved-configuration-unreadable"]));
        Assert.Equal(32, new FileInfo(key).Length);
        string aside = Assert.Single(Directory.GetFiles(Options.Keys, ServeHost.KeyFileName + ".unusable-*"));
        Assert.Equal([1, 2, 3, 4, 5], await File.ReadAllBytesAsync(aside));

        Wire.ApplyReply reply = await media.ApplyAsync(Desired(3), CancellationToken.None);
        Assert.Equal(Wire.ApplyOutcome.Applied, reply.Outcome);
        Assert.Empty(await AlertKindsAsync(() => media.GetStatusAsync(CancellationToken.None), []));
        Assert.Equal(3, app.Services.GetRequiredService<AppliedConfigurationFile>().Load()!.Version);
        await app.StopAsync();
    }

    [Fact]
    public async Task Segments_are_unavailable_never_empty_while_the_index_has_not_read_the_whole_volume()
    {
        // A volume that cannot be listed: the core's reconcile fails, and the index does not account for everything.
        var store = new FaultInjectingSegmentStore { FailWhen = static operation => operation == "list" };
        await using WebApplication app = await StartAsync(also: builder => builder.Services.AddSingleton<ISegmentStore>(store), waitForIndex: false);
        using GrpcMediaCore media = Client(app);
        SegmentIndex index = app.Services.GetRequiredService<SegmentIndex>();
        Assert.True(await UntilAsync(() => store.Operations.Contains("list")));
        Assert.False(index.IsComplete);

        // The control plane gives a deleted camera's id out again only on an empty answer for both streams.
        await Assert.ThrowsAsync<MediaUnavailableException>(() => media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = "gone", Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = 1_000 }, CancellationToken.None));
        Assert.True(await UntilAsync(() => app.Services.GetRequiredService<MediaCore>().IndexReconcileFailing));
        Assert.Equal(["index-incomplete"], await AlertKindsAsync(() => media.GetStatusAsync(CancellationToken.None), ["index-incomplete"]));

        index.AddMissing(new InMemorySegmentStore());
        Wire.SegmentsReply listed = await media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = "gone", Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = 1_000 }, CancellationToken.None);
        Assert.Empty(listed.Segments);
        await app.StopAsync();
    }

    [Fact]
    public async Task What_the_control_planes_builder_sends_is_applied_whole_with_nothing_refused()
    {
        // The pushes the control plane makes, not hand-written ones: every setting a user may save must pass the core.
        var created = new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);
        CameraRecord[] cameras = [new("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", created), new("yard", "Yard", "CameraSim", "H264 Dual", "192.0.2.11", null, "main", null, created)];
        CameraSecret Secret(string id) => new(MadeUpUser, MadeUpPassword, new Uri($"rtsp://192.0.2.10/{id}/main"), id == "gate" ? new Uri("rtsp://192.0.2.10/gate/sub") : null);
        var global = new SettingsLayer
        {
            SegmentLength = TimeSpan.FromSeconds(2),
            SpaceLimitPercent = 1,
            SpaceLimitBytes = 1,
            WriteQueueBudgetBytes = SettingLimits.MinWriteQueueBudgetBytes,
            SlowDiskPriority = SlowDiskPriority.ProtectHighQuality,
            RetentionTotalDays = 1,
        };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { RetentionTiered = true, RetentionHighQualityDays = 1, RetentionEventMode = RetentionEventMode.Days, RetentionEventHqDays = 400, MainSilenceTimeout = SettingLimits.MaxSilenceTimeout, SubSilenceTimeout = SettingLimits.MinSilenceTimeout },
            ["yard"] = new() { Mode = RecordingMode.Never },
        };
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);

        Wire.ApplyReply first = await media.ApplyAsync(DesiredConfigurationBuilder.Build(1, cameras, Secret, global, layers), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Total == 3));

        // The yard camera's login no longer opens: the next push keeps it as it runs.
        Wire.DesiredConfiguration second = DesiredConfigurationBuilder.Build(2, cameras, id => id == "yard" ? throw new SecretBoxException("made up") : Secret(id), global with { SegmentLength = TimeSpan.FromMinutes(10) }, layers);
        Wire.ApplyReply reply = await media.ApplyAsync(second, CancellationToken.None);

        Assert.Equal((Wire.ApplyOutcome.Applied, 3, 0), (first.Outcome, first.StreamsStarted, first.Refused.Count));
        Assert.Equal(["yard"], second.KeptCameras);
        Assert.Equal((Wire.ApplyOutcome.Applied, 0, 0, 0, 0), (reply.Outcome, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted, reply.Refused.Count));
        Assert.Equal(3, _cameras.Total);
        MediaCore core = app.Services.GetRequiredService<MediaCore>();
        Assert.Equal((2L, TimeSpan.FromMinutes(10)), (core.Configuration.Version, core.Configuration.SegmentLength));
        Assert.Equal([("gate", (long?)2), ("yard", 1)], core.Cameras.Select(camera => (camera.CameraId, camera.RunsVersion)));
        await app.StopAsync();
    }

    [Fact]
    public async Task A_camera_kept_by_the_control_plane_goes_on_recording_through_the_push()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        await media.ApplyAsync(Desired(4), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));

        var kept = new Wire.DesiredConfiguration { Version = 5, SegmentSeconds = 60, SpaceLimitPercent = 90, GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 }, KeptCameras = { "gate" } };
        Wire.ApplyReply reply = await media.ApplyAsync(kept, CancellationToken.None);
        Wire.StatusReply status = await media.GetStatusAsync(CancellationToken.None);

        Assert.Equal((Wire.ApplyOutcome.Applied, 0, 0, 0), (reply.Outcome, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted));
        Assert.False(_cameras.Last("gate/main").ToldToStop);
        Wire.CameraState gate = Assert.Single(status.Cameras);
        Assert.Equal(("gate", 4L), (gate.CameraId, gate.RunsVersion));
        Assert.Equal(5, app.Services.GetRequiredService<AppliedConfigurationFile>().Load()!.Version);
        await app.StopAsync();
        await app.DisposeAsync();

        // Started again from the saved file, with nobody connected: the camera says what it runs as it did before.
        await using WebApplication again = await StartAsync();
        Wire.CameraState restored = Assert.Single(again.Services.GetRequiredService<MediaControl>().Status().Cameras);
        Assert.Equal(("gate", 4L, WireMapping.KeptReason), (restored.CameraId, restored.RunsVersion, restored.RefusedReason));
        await again.StopAsync();
    }

    /// <summary>A signer with the key the media core checks with: the control plane's side of the ticket.</summary>
    private MediaTicketSigner Signer() => new(KeyFile.LoadOrCreate(Path.Combine(Options.Keys, ServeHost.TicketKeyFileName)), _time);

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

    [Fact]
    public async Task Live_video_reaches_the_control_planes_own_client_over_mutual_tls_and_a_camera_reconnect_closes_it_with_4001()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        await media.ApplyAsync(Desired(4), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));
        MediaTicketSigner signer = Signer();

        using WebSocket socket = await media.OpenLiveAsync("gate", "main", signer.Issue("gate", "main", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), false, CancellationToken.None);
        var description = await ReceiveAsync(socket);
        var init = await ReceiveAsync(socket);
        var fragment = await ReceiveAsync(socket);
        _cameras.Last("gate/main").Begin();
        WebSocketCloseStatus? close;
        do
        {
            close = (await ReceiveAsync(socket)).Close;
        }
        while (close is null);

        Assert.StartsWith("{\"type\":\"init\"", Encoding.UTF8.GetString(description.Payload), StringComparison.Ordinal);
        Assert.Equal("ftyp", Encoding.ASCII.GetString(init.Payload, 4, 4));
        Assert.Equal("moof", Encoding.ASCII.GetString(fragment.Payload, 4, 4));
        Assert.Equal((WebSocketCloseStatus)4001, close);

        // A ticket for another camera, or for a preview of this id, is refused before the upgrade, and
        // the control plane's client says with which status (the client reads the key again on a 401).
        MediaStreamRefusedException otherCamera = await Assert.ThrowsAsync<MediaStreamRefusedException>(() => media.OpenLiveAsync("gate", "main", signer.Issue("yard", "main", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), false, CancellationToken.None));
        MediaStreamRefusedException preview = await Assert.ThrowsAsync<MediaStreamRefusedException>(() => media.OpenLiveAsync("gate", "main", signer.Issue("gate", "main", MediaTicket.UsePreview, TimeSpan.FromSeconds(60)), false, CancellationToken.None));
        Assert.Equal((401, 401), (otherCamera.Status, preview.Status));
        await app.StopAsync();
    }

    [Fact]
    public async Task A_segment_being_written_reaches_the_control_planes_own_client_by_range_and_416_at_its_end()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        await media.ApplyAsync(Desired(4), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));
        var asked = new Wire.SegmentsRequest { CameraId = "gate", Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = 4_000_000_000_000 };
        Wire.Segment? open = null;
        Assert.True(await UntilAsync(async () => (open = (await media.ListSegmentsAsync(asked, CancellationToken.None)).Segments.SingleOrDefault()) is { DurationMs: > 0 }), "the open segment never listed a whole fragment, which is the size it is then served at");
        MediaTicketSigner signer = Signer();
        string ticket = signer.Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60));

        using HttpResponseMessage whole = await media.GetSegmentAsync("gate", "main", open!.StartUnixMs, ticket, range: null, CancellationToken.None);
        byte[] body = await whole.Content.ReadAsByteArrayAsync();
        using HttpResponseMessage part = await media.GetSegmentAsync("gate", "main", open.StartUnixMs, ticket, "bytes=4-", CancellationToken.None);
        using HttpResponseMessage atEnd = await media.GetSegmentAsync("gate", "main", open.StartUnixMs, ticket, $"bytes={open.SizeBytes}-", CancellationToken.None);
        using HttpResponseMessage refused = await media.GetSegmentAsync("gate", "main", open.StartUnixMs, signer.Issue("gate", "sub", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)), range: null, CancellationToken.None);

        Assert.True(open.Open);
        Assert.Equal((HttpStatusCode.OK, open.SizeBytes), (whole.StatusCode, (long)body.Length));
        Assert.True(whole.Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(open.SizeBytes - 4, (await part.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, atEnd.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_still_reaches_the_control_planes_own_client_as_a_place_and_as_the_bytes_of_one_fragment()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        StillFile file = StillFixtures.File([0, 2, 4], durationSeconds: 6);
        StillFixtures.Record(app.Services.GetRequiredService<SegmentIndex>(), app.Services.GetRequiredService<ISegmentStore>(), file, stream: StreamRole.Main);
        MediaTicketSigner signer = Signer();
        string ticket = signer.Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60));
        long at = StillFixtures.T0.AddSeconds(3).ToUnixTimeMilliseconds();
        byte[] expected = [.. file.Bytes.AsSpan(0, (int)file.Init), .. file.Bytes.AsSpan((int)file.Fragments[1], (int)(file.Fragments[2] - file.Fragments[1]))];

        using HttpResponseMessage head = await media.GetStillAsync("gate", "main", at, ticket, head: true, CancellationToken.None);
        using HttpResponseMessage get = await media.GetStillAsync("gate", "main", at, ticket, head: false, CancellationToken.None);
        using HttpResponseMessage gap = await media.GetStillAsync("gate", "main", StillFixtures.T0.AddHours(1).ToUnixTimeMilliseconds(), ticket, head: false, CancellationToken.None);
        using HttpResponseMessage gapHead = await media.GetStillAsync("gate", "main", StillFixtures.T0.AddHours(1).ToUnixTimeMilliseconds(), ticket, head: true, CancellationToken.None);
        using HttpResponseMessage live = await media.GetStillAsync("gate", "main", at, signer.Issue("gate", "main", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), head: true, CancellationToken.None);

        string keyframe = StillFixtures.T0.AddSeconds(2).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(keyframe, Assert.Single(head.Headers.GetValues("X-Bullseye-Still-At")));
        Assert.Equal(expected.Length, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(expected, await get.Content.ReadAsByteArrayAsync());
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (gap.StatusCode, gapHead.StatusCode));
        Assert.Equal(HttpStatusCode.Unauthorized, live.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_still_of_a_segment_being_written_is_not_yet_for_both_methods_over_the_wire()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        StillFile file = StillFixtures.File([0, 2], durationSeconds: 4);
        StillFixtures.Record(app.Services.GetRequiredService<SegmentIndex>(), app.Services.GetRequiredService<ISegmentStore>(), file, open: true, stream: StreamRole.Main);
        string ticket = Signer().Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60));
        long at = StillFixtures.T0.AddSeconds(1).ToUnixTimeMilliseconds();

        using HttpResponseMessage head = await media.GetStillAsync("gate", "main", at, ticket, head: true, CancellationToken.None);
        using HttpResponseMessage get = await media.GetStillAsync("gate", "main", at, ticket, head: false, CancellationToken.None);

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (head.StatusCode, get.StatusCode));
        await app.StopAsync();
    }

    [Fact]
    public async Task A_live_ticket_is_refused_on_the_recordings_route()
    {
        await using WebApplication app = await StartAsync();
        using GrpcMediaCore media = Client(app);
        MediaTicketSigner signer = Signer();

        using HttpResponseMessage live = await media.GetSegmentAsync("gate", "main", 0, signer.Issue("gate", "main", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), range: null, CancellationToken.None);
        using HttpResponseMessage recordings = await media.GetSegmentAsync("gate", "main", 0, signer.Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)), range: null, CancellationToken.None);

        // The same camera, stream and start: only the use differs. The right use gets past the ticket (to a segment that is not there).
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.NotFound), (live.StatusCode, recordings.StatusCode));
        await app.StopAsync();
    }

    [Fact]
    public async Task A_caller_without_the_identity_gets_no_video_whatever_ticket_it_holds()
    {
        await using WebApplication app = await StartAsync();
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(ours, presented);
        using var http = new HttpClient(handler) { BaseAddress = Address(app) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/recordings/gate/main/0");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Signer().Issue("gate", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)));

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.SendAsync(request));
        await app.StopAsync();
    }

    private async Task<(WebApplication App, GrpcMediaCore Media, WebSocket Viewer)> WatchingAsync(Action<WebApplicationBuilder>? also = null)
    {
        WebApplication app = await StartAsync(also: also);
        GrpcMediaCore media = Client(app);
        await media.ApplyAsync(Desired(4), CancellationToken.None);
        Assert.True(await UntilAsync(() => _cameras.Began("gate/main") == 1));
        WebSocket viewer = await media.OpenLiveAsync("gate", "main", Signer().Issue("gate", "main", MediaTicket.UseLive, TimeSpan.FromSeconds(60)), false, CancellationToken.None);
        Assert.Equal(WebSocketMessageType.Text, (await ReceiveAsync(viewer)).Type);
        return (app, media, viewer);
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
    public async Task A_viewer_whose_frame_does_not_fit_in_the_shared_live_budget_is_closed_with_4002()
    {
        (WebApplication app, GrpcMediaCore media, WebSocket viewer) = await WatchingAsync(builder => builder.Services.AddSingleton(new MediaCoreOptions { Sessions = _cameras.Sessions, LiveMemoryBytes = 1 }));
        await using (app)
        using (media)
        using (viewer)
        {
            _cameras.Last("gate/main").Deliver(groups: 1);

            Assert.Equal((WebSocketCloseStatus)4002, await ClosedAsync(viewer));
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task When_the_media_core_stops_its_viewers_are_closed_with_1001_before_their_streams_close()
    {
        (WebApplication app, GrpcMediaCore media, WebSocket viewer) = await WatchingAsync();
        await using (app)
        using (media)
        using (viewer)
        {
            Task stopping = app.StopAsync();

            Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await ClosedAsync(viewer));
            await stopping;
        }
    }

    [Fact]
    public async Task A_call_a_peer_holds_open_does_not_keep_the_recorder_from_completing_and_marking_its_stop()
    {
        var held = new HeldCall();
        await using WebApplication app = await StartAsync(also: builder => builder.Services.AddSingleton<IStartupFilter>(held));
        using X509Certificate2 identity = SharedIdentity.LoadOrCreate(IdentityFile, _time);
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        handler.ClientCertificates.Add(identity);
        using var client = new HttpClient(handler);
        Task<HttpResponseMessage> call = client.GetAsync(new Uri(Address(app), HeldCall.Path));
        await held.Begun.WaitAsync(Soon);

        Task stopping = app.StopAsync();
        bool marked = await UntilAsync(() =>
        {
            // The core's grace for the listener runs on the test's clock.
            _time.Advance(TimeSpan.FromMilliseconds(100));
            return RunJournalFile.Read(Path.Combine(Options.DataDirectory, RunJournalFile.FileName))?.StoppedUtc is not null;
        });
        bool stillHeld = !held.Ended.IsCompleted;
        held.Release();
        await stopping;
        await Task.WhenAny(call);

        Assert.True(marked, "the run left no stop mark, so the next start calls it unexpected");
        Assert.True(stillHeld, "the recorder's stop waited for the call to end");
    }

    [Fact]
    public async Task A_run_ends_only_with_its_stop_marked_also_when_the_host_gave_up_waiting()
    {
        var held = new HeldCall();
        await using WebApplication app = Build(also: builder =>
        {
            builder.Services.AddSingleton<IStartupFilter>(held);
            builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMilliseconds(200));
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        Task run = ServeHost.RunAsync(app);
        await started.Task.WaitAsync(Soon);
        using X509Certificate2 identity = SharedIdentity.LoadOrCreate(IdentityFile, _time);
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        handler.ClientCertificates.Add(identity);
        using var client = new HttpClient(handler);
        Task<HttpResponseMessage> call = client.GetAsync(new Uri(Address(app), HeldCall.Path));
        await held.Begun.WaitAsync(Soon);

        // The test's clock stands still, so the core is told only once the host has given up on the call.
        app.Lifetime.StopApplication();
        await run.WaitAsync(Soon);
        DateTimeOffset? marked = RunJournalFile.Read(Path.Combine(Options.DataDirectory, RunJournalFile.FileName))?.StoppedUtc;
        held.Release();
        await Task.WhenAny(call);

        Assert.NotNull(marked);
    }

    [Fact]
    public async Task A_stop_while_the_host_still_starts_ends_the_run_in_order()
    {
        await using WebApplication app = Build(also: builder => builder.Services.AddHostedService<StopsAtTheStart>());

        await ServeHost.RunAsync(app).WaitAsync(Soon);

        Assert.NotNull(RunJournalFile.Read(Path.Combine(Options.DataDirectory, RunJournalFile.FileName))?.StoppedUtc);
    }

    [Fact]
    public async Task A_call_that_meets_the_index_closed_by_the_stop_is_told_to_ask_again()
    {
        await using WebApplication app = await StartAsync();
        MediaControlService service = app.Services.GetRequiredService<MediaControlService>();
        await app.Services.GetRequiredService<MediaCore>().StopAsync();

        RpcException refused = await Assert.ThrowsAsync<RpcException>(() => service.GetExtent(new Wire.ExtentRequest { CameraId = "gate" }, null!));

        Assert.Equal(StatusCode.Unavailable, refused.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_run_ends_with_its_stop_marked_also_when_parts_of_the_host_fail_to_stop()
    {
        var logs = new CapturedLogs();
        await using WebApplication app = Build(logs, also: builder =>
        {
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(token => Task.Delay(Timeout.InfiniteTimeSpan, token)));
            builder.Services.AddSingleton<IHostedService>(new StopsBadly(_ => throw new InvalidOperationException("its stop failed")));
            builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMilliseconds(200));
        });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        Task run = ServeHost.RunAsync(app);
        await started.Task.WaitAsync(Soon);

        app.Lifetime.StopApplication();
        await run.WaitAsync(Soon);

        Assert.NotNull(RunJournalFile.Read(Path.Combine(Options.DataDirectory, RunJournalFile.FileName))?.StoppedUtc);
        Assert.Single(logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("did not stop in order", StringComparison.Ordinal));
    }

    private sealed class StopsBadly(Func<CancellationToken, Task> stop) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => stop(cancellationToken);
    }

    /// <summary>Asks the host to stop while it starts, as a SIGTERM that comes early does.</summary>
    private sealed class StopsAtTheStart(IHostApplicationLifetime lifetime) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lifetime.StopApplication();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A call that watches nothing but its own connection, as one a hung peer keeps open.</summary>
    private sealed class HeldCall : IStartupFilter
    {
        public const string Path = "/held";

        private readonly TaskCompletionSource _begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Begun => _begun.Task;

        public Task Ended => _ended.Task;

        public void Release() => _release.TrySetResult();

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, rest) =>
            {
                if (context.Request.Path != Path)
                {
                    await rest(context);
                    return;
                }

                _begun.TrySetResult();
                await Task.WhenAny(_release.Task, Task.Delay(Timeout.Infinite, context.RequestAborted));
                _ended.TrySetResult();
            });
            next(app);
        };
    }

    [Fact]
    public async Task A_segment_file_is_streamed_and_its_reading_stops_when_the_client_goes_away()
    {
        var huge = new SegmentId("yard", StreamRole.Main, new DateTimeOffset(2026, 10, 14, 8, 0, 0, TimeSpan.Zero));
        // The second read of the file waits until the test lets it go: by then the client has gone.
        var file = new CountingStream(128L * 1024 * 1024, holdAt: 64 * 1024);
        var logs = new CapturedLogs();
        await using WebApplication app = await StartAsync(logs, also: builder => builder.Services.AddSingleton<ISegmentStore>(services => new OneHugeFile(services.GetRequiredService<FileSegmentStore>(), huge, file)));
        SegmentIndex index = app.Services.GetRequiredService<SegmentIndex>();
        index.Opened(huge, 100);
        index.Grown(huge, file.Length, 600L * 90_000, new KeyframeEntry(0, 100));
        index.Closed(huge);
        using GrpcMediaCore media = Client(app);

        using (HttpResponseMessage response = await media.GetSegmentAsync("yard", "main", huge.StartUtc.ToUnixTimeMilliseconds(), Signer().Issue("yard", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60)), range: null, CancellationToken.None))
        {
            Assert.Equal(file.Length, response.Content.Headers.ContentLength);
            await using Stream body = await response.Content.ReadAsStreamAsync();
            byte[] some = new byte[64 * 1024];
            await body.ReadExactlyAsync(some);
        }

        // The core's read is held, and the core has been told its client went: a write after this may
        // finish without a word, so only the core asking for itself stops the next read.
        // On a loaded machine the core can be told its client went while it is still writing what it read, and then it
        // stops without starting another read at all: reading has stopped, which is what is asked, so that ending is a pass too.
        Task<bool> letGo = UntilAsync(() => file.Disposed);
        Task first = await Task.WhenAny(file.Holding, letGo);
        if (first == letGo)
        {
            Assert.True(await letGo, "the file was never let go");
            Assert.True(file.BytesRead < file.Length, $"all {file.BytesRead} bytes were read for a client that took 64 KiB");
            Assert.True(!logs.Lines.Any(line => line.Level >= LogLevel.Error), string.Join(" / ", logs.Lines.Where(line => line.Level >= LogLevel.Error)));
            await app.StopAsync();
            return;
        }

        CancellationToken held = await file.Holding;
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (held.Register(() => told.TrySetResult()))
        {
            await told.Task.WaitAsync(Soon);
        }

        long beforeRelease = file.BytesRead;
        file.Release();

        Assert.True(await UntilAsync(() => file.Disposed), "the file was never let go");
        Assert.True(file.ReadsAfterRelease == 0, $"{file.ReadsAfterRelease} reads ({file.BytesRead - beforeRelease} bytes) were started after the client had gone");
        Assert.True(!logs.Lines.Any(line => line.Level >= LogLevel.Error), string.Join(" / ", logs.Lines.Where(line => line.Level >= LogLevel.Error)));
        await app.StopAsync();
    }

    /// <summary>
    /// A file of zeros of a given length that counts what is read of it. With <paramref name="holdAt"/>, the read
    /// that starts at that many bytes waits for <see cref="Release"/>, and says so through <see cref="Holding"/>
    /// with the token it was given; it then answers whatever that token says, as a disk read does.
    /// </summary>
    private sealed class CountingStream(long length, long? holdAt = null, bool yields = false) : Stream
    {
        private readonly TaskCompletionSource<CancellationToken> _holding = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _position;
        private long _read;
        private int _disposed;
        private int _readsAfterRelease;

        public long BytesRead => Interlocked.Read(ref _read);

        /// <summary>Completes with the held read's token once a read is held.</summary>
        public Task<CancellationToken> Holding => _holding.Task;

        /// <summary>Reads started after the held one was let go.</summary>
        public int ReadsAfterRelease => Volatile.Read(ref _readsAfterRelease);

        public void Release() => _release.TrySetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (yields)
            {
                // A read of a file on a disk does not finish in the caller's own turn: others get theirs, the abort among them.
                await Task.Yield();
            }

            if (_release.Task.IsCompleted)
            {
                Interlocked.Increment(ref _readsAfterRelease);
            }
            else if (holdAt is { } at && _position >= at)
            {
                _holding.TrySetResult(cancellationToken);
                await _release.Task;
            }

            int n = (int)Math.Max(0, Math.Min(buffer.Length, length - _position));
            buffer.Span[..n].Clear();
            _position += n;
            Interlocked.Add(ref _read, n);
            return n;
        }

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Max(0, Math.Min(count, length - _position));
            Array.Clear(buffer, offset, n);
            _position += n;
            Interlocked.Add(ref _read, n);
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => _position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Volatile.Write(ref _disposed, 1);
            base.Dispose(disposing);
        }
    }

    /// <summary>The volume's own store, but for one segment, which is a huge file that is not on the disk.</summary>
    private sealed class OneHugeFile(ISegmentStore inner, SegmentId huge, Stream file) : ISegmentStore
    {
        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header) => inner.Begin(id, header);

        public IEnumerable<SegmentEntry> List() => inner.List();

        public Stream? OpenRead(SegmentId id) => id == huge ? file : inner.OpenRead(id);

        public bool IsWriting(SegmentId id) => inner.IsWriting(id);

        public void Delete(SegmentId id) => inner.Delete(id);
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("2.0")]
    public async Task Reading_a_segment_stops_within_a_few_megabytes_of_the_client_going_away(string version)
    {
        var huge = new SegmentId("yard", StreamRole.Main, new DateTimeOffset(2026, 10, 14, 8, 0, 0, TimeSpan.Zero));
        var file = new CountingStream(128L * 1024 * 1024, yields: true);
        await using WebApplication app = await StartAsync(also: builder => builder.Services.AddSingleton<ISegmentStore>(services => new OneHugeFile(services.GetRequiredService<FileSegmentStore>(), huge, file)));
        SegmentIndex index = app.Services.GetRequiredService<SegmentIndex>();
        index.Opened(huge, 100);
        index.Grown(huge, file.Length, 600L * 90_000, new KeyframeEntry(0, 100));
        index.Closed(huge);
        using X509Certificate2 ours = SharedIdentity.LoadOrCreate(IdentityFile, TimeProvider.System);
        using var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [ours];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(ours, presented);
        using var http = new HttpClient(handler);
        string ticket = Signer().Issue("yard", "main", MediaTicket.UseRecordings, TimeSpan.FromSeconds(60));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Address(app), $"/recordings/yard/main/{huge.StartUtc.ToUnixTimeMilliseconds()}"))
        {
            Version = Version.Parse(version),
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ticket);
        using var abort = new CancellationTokenSource();

        using (HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, abort.Token))
        {
            Assert.Equal(Version.Parse(version), response.Version);
            await using Stream body = await response.Content.ReadAsStreamAsync(abort.Token);
            await body.ReadExactlyAsync(new byte[64 * 1024], abort.Token);
            await abort.CancelAsync();
        }

        // The client cancelled its request, over either protocol. What the core read before it noticed is a few buffers
        // (measured: 0.2 to 0.6 MiB on both), where before the copy loop looked at the pipe's own word that its reader had gone it
        // was up to the whole file on HTTP/1.1 (measured: 128 MiB twice in 9 runs, 1.4 to 5.9 MiB in 4 more).
        Assert.True(await UntilAsync(() => file.Disposed), "the file was never let go");
        // 4 MiB, not 1: under a loaded CI machine the kernel buffers held 1.25 MiB once; the defect reads up to the whole 128 MiB.
        Assert.True(file.BytesRead <= 4 * 1024 * 1024, $"{file.BytesRead} bytes were read for a client that took 64 KiB");
        await app.StopAsync();
    }

    [Fact]
    public async Task A_ticket_key_that_is_not_a_key_is_set_aside_and_a_new_one_made()
    {
        Directory.CreateDirectory(Options.Keys);
        string path = Path.Combine(Options.Keys, ServeHost.TicketKeyFileName);
        await File.WriteAllBytesAsync(path, [1, 2, 3]);

        await using WebApplication app = await StartAsync();

        Assert.Equal(32, (await File.ReadAllBytesAsync(path)).Length);
        string aside = Assert.Single(Directory.GetFiles(Options.Keys, ServeHost.TicketKeyFileName + ".unusable-*"));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(aside));
        await app.StopAsync();
    }
}
