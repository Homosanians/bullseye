using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Localization;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Localization;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Network;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Objects;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Search;
using Bullseye.Control.Host.Sharing;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Control.Host.Talk;
using Bullseye.Control.Host.Time;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;
using Bullseye.Security;
using Bullseye.Security.WebPush;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The control plane's composition root: the one place that decides which implementation is
/// behind what. A test builds the same application and swaps single services in
/// <c>configure</c>; later tasks each add their registrations and one <c>Map…</c> call.
/// <para>
/// <see cref="Build"/> does the start-up work before it returns, so that nothing listens on a box
/// that cannot run: it makes the data directory (owner only), opens the database (one process
/// only), loads or makes the camera-credential key, builds the account store (which checks that
/// the runtime normalises Unicode and hashes once), and makes the first admin from the
/// environment. A failure in any of these is logged and thrown as <see cref="ControlStartException"/>.
/// </para>
/// <para>
/// Every store is a singleton on the container's <see cref="TimeProvider"/> and on the process's
/// one <see cref="Meter"/> (<see cref="MeterName"/>), both of which the container owns and disposes,
/// as it disposes the database and the sign-in service.
/// </para>
/// </summary>
public static class ControlApp
{
    /// <summary>The process's one meter: every component of the control plane adds its instruments to it.</summary>
    public const string MeterName = "Bullseye.Control";

    /// <summary>How long a stop waits for requests in flight before the host ends anyway.</summary>
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The camera-credential key, in the key directory.</summary>
    public const string CameraKeyFileName = "control.key";

    /// <summary>The file in the key directory that holds the box's VAPID key for Web Push.</summary>
    public const string VapidKeyFileName = "push-vapid.key";

    private const string FromEnvironment = $"from {FirstAdminFromEnvironment.UserVariable} and {FirstAdminFromEnvironment.PasswordVariable}";

    /// <summary>
    /// Starts the host and runs it until it is told to stop and has stopped. Returns the exit code: 0 when it stopped in order, 1 when a part
    /// of it failed to stop or took longer than <see cref="ShutdownTimeout"/>. The host throws when a part failed, and an exception that
    /// nobody catches would abort the process instead of ending it; it says nothing when the time only ran out.
    /// </summary>
    /// <exception cref="ControlStartException">The host cannot listen; the reason is logged too.</exception>
    public static async Task<int> RunAsync(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        CancellationToken stopping = app.Lifetime.ApplicationStopping;
        try
        {
            await ListenSetup.StartAsync(app).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Told to stop while it still started: the wait below stops what had started, in order.
        }

        StopTimes times = app.Services.GetRequiredService<StopTimes>();
        times.ListenLast(app.Lifetime);
        try
        {
            await app.WaitForShutdownAsync().ConfigureAwait(false);
            return times.RanOut(ShutdownTimeout) ? NotInOrder(null) : 0;
        }
        catch (Exception error) when (stopping.IsCancellationRequested)
        {
            return NotInOrder(error);
        }

        int NotInOrder(Exception? error)
        {
            ILogger log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory);
            ControlLog.StopNotInOrder(log, ShutdownTimeout.TotalSeconds, times.Longest(app.Services.GetServices<IHostedService>()), error);
            return 1;
        }
    }

    /// <param name="options">What the process was started with.</param>
    /// <param name="configure">Changes to the builder after the root's own registrations: the tests' seam.</param>
    /// <param name="console">Where the console logger writes; standard output when null.</param>
    /// <exception cref="ControlStartException">The host cannot start; the reason is logged too.</exception>
    public static WebApplication Build(ControlOptions options, Action<WebApplicationBuilder>? configure = null, TextWriter? console = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // An empty builder: nothing is read from appsettings files or from the environment behind the options' back.
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ControlApp).Assembly.GetName().Name,
        });
        builder.WebHost.UseKestrelCore();
        builder.Services.AddRoutingCore();

        // The rule-based console logger of the media core, so both processes log the same way.
        var rules = new LogRuleSource(new LogRuleSet(options.LogLevel, [new LogRule(LogLevel.Warning, CategoryPrefix: "Microsoft")]));
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        TextWriter output = console ?? Console.Out;
        builder.Services.AddSingleton<ILoggerProvider>(services => new RuleConsoleLoggerProvider(rules, output, services.GetRequiredService<TimeProvider>()));

        builder.Services.AddSingleton(options);

        // A stop that fits the container's: Docker's 10 s default, beside the media core's 9 s.
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = ShutdownTimeout);
        builder.Services.AddSingleton(TimeProvider.System);

        // The modules, read and checked at start; a manifest that does not pass turns off its own module, logged, and nothing else.
        builder.Services.AddSingleton(services => ModuleRegistry.Builtin(services.GetRequiredService<ILoggerFactory>().CreateLogger<ModuleRegistry>()));
        builder.Services.AddSingleton(_ => new Meter(new MeterOptions(MeterName)));
        builder.Services.AddSingleton(_ => ControlDatabase.Open(Path.Combine(options.DataDirectory, ControlDatabase.FileName)));
        builder.Services.AddSingleton(_ => CameraKey(options));
        builder.Services.AddSingleton(services => new CameraStore(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<SecretBox>(),
            services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services =>
        {
            var store = new SettingsStore(
                services.GetRequiredService<ControlDatabase>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<Meter>());
            if (store.KeepStoredDays())
            {
                ILogger log = services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory);
                ControlLog.RetentionKeptOnDays(log);
            }

            return store;
        });
        builder.Services.AddSingleton(services => new AccountStore(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<Meter>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            SessionLimitsSource.Follow(services.GetRequiredService<SettingsStore>())));
        builder.Services.AddSingleton(services => new SignInThrottle(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(_ => new SetupCode());
        builder.Services.AddSingleton(_ => new UpdateToken());
        builder.Services.AddSingleton(services => new SignInService(
            services.GetRequiredService<AccountStore>(),
            services.GetRequiredService<SignInThrottle>(),
            services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton(services => new ApiMeasurements(services.GetRequiredService<Meter>()));

        // The media core: the gRPC client (a test swaps in its fake in configure), and the link that keeps it at this configuration.
        builder.Services.AddSingleton<IMediaCore>(services => new GrpcMediaCore(
            services.GetRequiredService<ControlOptions>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        // Which streams write their recordings, from each status the link reads: the events socket tells the browsers.
        builder.Services.AddSingleton<RecordingWatch>();
        builder.Services.AddSingleton(services => new MediaLink(
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Meter>(),
            services.GetRequiredService<CaseStore>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<RecordingWatch>(),
            services.GetRequiredService<EventRules>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<MediaLink>());
        // The video relay: the tickets it hands the media core, signed with the key file the core checks them with.
        builder.Services.AddSingleton(services => new MediaTickets(
            Path.Combine(options.Keys, MediaTickets.FileName),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(services => new VideoMeasurements(services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton(_ => new RecordingRelayLimit());
        // Stills for search: a picture of a recorded keyframe, made by a short ffmpeg run, kept in a capped folder.
        builder.Services.AddSingleton(_ => new StillRelayLimit());
        builder.Services.AddSingleton(_ => new KeyframeRelayLimit());
        builder.Services.AddSingleton(services => new StillCache(
            options.DataDirectory,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(services => new StillMeasurements(services.GetRequiredService<Meter>(), () => services.GetRequiredService<StillCache>().Bytes));
        builder.Services.AddSingleton(services => new FfmpegStillEncoder(
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton<IStillEncoder>(services => services.GetRequiredService<FfmpegStillEncoder>());
        builder.Services.AddSingleton(services => new StillService(
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<MediaTickets>(),
            services.GetRequiredService<IStillEncoder>(),
            services.GetRequiredService<StillCache>(),
            services.GetRequiredService<StillMeasurements>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<PrivacyMasks>()));
        // Every picture the box makes is made with the cameras' privacy masks over it.
        builder.Services.AddSingleton(services => new PrivacyMasks(services.GetRequiredService<ZoneStore>()));
        builder.Services.AddSingleton(services => new MaskedPictures(services.GetRequiredService<PrivacyMasks>(), services.GetRequiredService<IStillEncoder>()));
        // Exports of a camera with privacy masks are encoded again with the masks burned in; copies a stopped box left go at the first use.
        builder.Services.AddSingleton<IClipMasker>(services => new FfmpegClipMasker(services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(services =>
        {
            var masking = new ClipMasking(services.GetRequiredService<PrivacyMasks>(), services.GetRequiredService<IClipMasker>(), options.DataDirectory);
            masking.Sweep();
            return masking;
        });
        // A camera event's notice asks whether its still can be made before it carries the picture's address.
        builder.Services.AddSingleton<IStillReadiness>(services => services.GetRequiredService<StillService>());
        builder.Services.AddHostedService<StillSweeper>();
        // What the open live sockets have done, and the box's own CPU, for the stats overlay.
        builder.Services.AddSingleton(services => new RelayRegistry(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new CpuMeter(services.GetRequiredService<TimeProvider>()));
        // The system page: the figures over time, the file that keeps their minutes over a restart, the latest facts, and the
        // sampler that fills them every five seconds.
        builder.Services.AddSingleton(_ => new MetricHistory());
        builder.Services.AddSingleton(services => new HistoryFile(
            Path.Combine(options.DataDirectory, "system-metrics.bin"),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<HistoryFile>>()));
        builder.Services.AddSingleton(_ => new SystemFacts());
        builder.Services.AddSingleton(services => new ModuleWorkers(services.GetRequiredService<SystemFacts>()));
        builder.Services.AddSingleton(services => new SystemSampler(
            services.GetRequiredService<MetricHistory>(),
            services.GetRequiredService<HistoryFile>(),
            services.GetRequiredService<SystemFacts>(),
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<CpuMeter>(),
            services.GetRequiredService<ControlOptions>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<SystemSampler>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<SystemSampler>());

        // The AI load (2026-11-15): the modules' own figures as they come back with their jobs, the day's history in a fixed-size file,
        // and the sampler that reads the system sampler's AI status every 10 s.
        builder.Services.AddSingleton(services => new AiLoad.ModuleFigureIntake(
            services.GetRequiredService<ModuleRegistry>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<AiLoad.ModuleFigureIntake>>()));
        builder.Services.AddSingleton(services => new AiLoad.AiLoadRing(
            Path.Combine(options.DataDirectory, "ai-load.bin"),
            services.GetRequiredService<ILogger<AiLoad.AiLoadRing>>()));
        builder.Services.AddSingleton(services => new AiLoad.AiLoadSampler(
            services.GetRequiredService<SystemFacts>(),
            services.GetRequiredService<AiLoad.AiLoadRing>(),
            services.GetRequiredService<ModuleRegistry>(),
            services.GetRequiredService<AiLoad.ModuleFigureIntake>(),
            () => services.GetRequiredService<Tier2.Tier2JobStore>().Backlog()
                .GroupBy(row => row.Module, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Sum(row => row.Count), StringComparer.Ordinal),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<AiLoad.AiLoadSampler>>(),
            module => services.GetRequiredService<Tier2.Tier2Dispatcher>().DroppedOf(module),
            // The second look at skipped moments, while some camera has it on: where it stands and the detector time its jobs took.
            () => services.GetRequiredService<Tier2.RecheckSweep>().Cameras?.Invoke().Count > 0
                ? new AiLoad.AiLoadRecheckReading(
                    services.GetRequiredService<Tier2.RecheckStore>().Status(TimeSpan.FromMinutes(1)),
                    services.GetRequiredService<Tier2.Tier2Dispatcher>().RecheckDetectorSeconds)
                : null));
        builder.Services.AddHostedService(services => services.GetRequiredService<AiLoad.AiLoadSampler>());
        builder.Services.AddSingleton(_ => new ViewAuditThrottle());
        builder.Services.AddSingleton(_ => new RefusedSignInFold());
        // Keyframe requests to cameras when a picture hands over to a stream.
        builder.Services.AddSingleton(services => new KeyframeRequests(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<VideoMeasurements>(),
            // The stream's measured group of pictures, from the media core's last status: a short one is never asked.
            (camera, stream) => KeyframeRequests.GopSecondsOf(services.GetRequiredService<MediaLink>().LastStatus, camera, stream)));
        builder.Services.AddSingleton(services => new CameraStates(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new HealthReport(
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<PtzStopAlerts>(),
            services.GetRequiredService<CameraClockWatch>(),
            services.GetRequiredService<CaseStore>(),
            services.GetRequiredService<CameraEventPaths>(),
            services.GetRequiredService<CameraStates>(),
            services.GetRequiredService<MailFailureAlerts>(),
            services.GetRequiredService<AiLoad.AiLoadSampler>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<LogDatabase>()));

        // Made at the first request over plain HTTP, so a server that never serves it has no such key.
        builder.Services.AddSingleton(_ => new PlainHttpCookies(new SecretBox(KeyFile.LoadOrCreate(Path.Combine(options.Keys, PlainHttpCookies.KeyFileName)), SecretPurposes.PlainHttpCookie)));

        // Cases: the cases and clips, and the reader that copies their segments into the archive.
        builder.Services.AddSingleton(services => new CaseStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new SegmentReader(services.GetRequiredService<IMediaCore>(), services.GetRequiredService<MediaTickets>()));

        // Share links: the box's own key signs the tokens; the devices, the tickets and the guard against guessing.
        builder.Services.AddSingleton(_ => new ShareTokens(KeyFile.LoadOrCreate(Path.Combine(options.Keys, ShareTokens.KeyFileName))));
        builder.Services.AddSingleton(services => new ShareLinkStore(services.GetRequiredService<ControlDatabase>()));
        builder.Services.AddSingleton(services => new ShareViewers(services.GetRequiredService<ShareLinkStore>()));
        builder.Services.AddSingleton(services => new DownloadTickets(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(_ => new ShareGuard());
        builder.Services.AddSingleton(services => new ShareLinkPurge(services.GetRequiredService<ShareLinkStore>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<ILoggerFactory>()));

        // The adoption wizard: discovery, the ONVIF reader and the adoptions in progress. A test swaps
        // CameraDiscovery and OnvifConnector in configure, so no test sends to the network.
        builder.Services.AddSingleton<HostResolver>(_ => Dns.GetHostAddressesAsync);
        // Every HTTPS connection to a camera's ONVIF service is judged by the pins.
        builder.Services.AddSingleton(services => new CameraCertificates(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AdoptionCategory),
            services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton<OnvifConnector>(services =>
        {
            HostResolver resolve = services.GetRequiredService<HostResolver>();
            CameraCertificates certificates = services.GetRequiredService<CameraCertificates>();
            return deviceService =>
            {
                // The camera's pin and trust are read here, once; the handshake itself reads nothing.
                CameraCertificates.CameraStanding standing = certificates.Standing(deviceService);
                return CameraNetwork.Handler(resolve, (_, certificate, _, errors) => certificates.Judge(standing, deviceService, certificate, errors));
            };
        });
        builder.Services.AddSingleton(services => new WsDiscoveryClient(services.GetRequiredService<ILoggerFactory>().CreateLogger<WsDiscoveryClient>()));
        builder.Services.AddSingleton<CameraDiscovery>(services => services.GetRequiredService<WsDiscoveryClient>().DiscoverAsync);
        builder.Services.AddSingleton(services => new DiscoveryCache(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new OnvifCameraReader(
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<CameraCertificates>()));
        builder.Services.AddSingleton<OnvifPortCheck>(services => services.GetRequiredService<OnvifCameraReader>().CheckPortAsync);
        builder.Services.AddSingleton(services => new CameraCertificateWatch(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<CameraCertificates>(),
            services.GetRequiredService<OnvifPortCheck>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AdoptionCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<CameraCertificateWatch>());

        // The scans the wizard offers when discovery and the known ports find nothing.
        // A test swaps PortOpener, UnicastDiscovery and ScanNetworkFacts, so no test scans a network.
        builder.Services.AddSingleton(services => CameraScanner.TcpOpener(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<UnicastDiscovery>(services => services.GetRequiredService<WsDiscoveryClient>().ProbeUnicastAsync);
        builder.Services.AddSingleton(_ => new ScanNetworkFacts(
            ScanRange.OwnAddresses,
            string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase),
            ScanRange.OwnInterfaces));
        builder.Services.AddSingleton(services =>
        {
            OnvifCameraReader reader = services.GetRequiredService<OnvifCameraReader>();
            AdoptionService adoptions = services.GetRequiredService<AdoptionService>();
            return new CameraScanner(
                services.GetRequiredService<PortOpener>(),
                services.GetRequiredService<OnvifPortCheck>(),
                services.GetRequiredService<UnicastDiscovery>(),
                async (deviceService, cancellation) =>
                {
                    try
                    {
                        DeviceInformation? information = await reader.IdentifyAsync(deviceService, cancellation).ConfigureAwait(false);
                        return information is null ? null : $"{information.Manufacturer} {information.Model}".Trim();
                    }
                    catch (OnvifException)
                    {
                        return null;
                    }
                },
                services.GetRequiredService<DiscoveryCache>(),
                deviceService => adoptions.IsDeviceAlready(deviceService, null),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AdoptionCategory));
        });
        builder.Services.AddSingleton(services => new AdoptionService(
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AdoptionCategory),
            services.GetRequiredService<CameraClockWatch>()));

        // A camera stream's encoder over ONVIF: through the connector that judges certificates, at most one set per camera every two seconds.
        builder.Services.AddSingleton(services => new StreamTuning(
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new StreamTuneLimit(services.GetRequiredService<TimeProvider>()));

        // A camera's audio over ONVIF: read at adoption and at each refresh, and the audio encoder of each stream.
        builder.Services.AddSingleton(services => new AudioFactsReader(
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new CameraRefresh(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<AudioFactsReader>(),
            services.GetRequiredService<StreamTuning>(),
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<IAuditLog>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<TalkCheck>()));

        // Talk: the check at adoption, by the backchannel probe and the built-in talk profiles.
        builder.Services.AddSingleton(_ => TalkProfiles.Builtin());
        builder.Services.AddSingleton(services => new TalkCheck(
            services.GetRequiredService<IMediaCore>().ProbeBackchannelAsync,
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TalkProfiles>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));

        // PTZ: leases, one open session per camera driven, moves held to ten a second, the self-test and the presets.
        builder.Services.AddSingleton(new PtzOptions());
        builder.Services.AddSingleton<PtzStopAlerts>();
        builder.Services.AddSingleton<PtzRoundTrips>();
        builder.Services.AddSingleton(services => new PtzLeases(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<PtzConnect>(services =>
        {
            OnvifConnector connect = services.GetRequiredService<OnvifConnector>();
            TimeProvider clock = services.GetRequiredService<TimeProvider>();
            ILoggerFactory factory = services.GetRequiredService<ILoggerFactory>();
            return async (target, token) =>
            {
                HttpClient http = CameraNetwork.Client(connect(target.DeviceService));
                try
                {
                    var client = new OnvifClient(http, target.DeviceService, clock, factory.CreateLogger<OnvifClient>());

                    // The clock is read every time: a login signed with an old offset is refused once either clock was stepped.
                    await client.SyncClockAsync(token).ConfigureAwait(false);
                    client.SetCredentials(target.UserName, target.Password);
                    if (target.Reuse is { } plan)
                    {
                        // Opened before: the service, the profile and the node are not asked again; the first command shows whether they hold.
                        return new OpenedPtz(client.UsePtz(plan.Service, plan.ProfileToken, plan.Node), http) { Plan = plan };
                    }

                    OnvifPtz? opened = await client.OpenPtzAsync(target.ProfileToken, token).ConfigureAwait(false);
                    if (opened is null)
                    {
                        http.Dispose();
                        return null;
                    }

                    return new OpenedPtz(opened, http) { Plan = new PtzPlan(opened.Service, opened.ProfileToken, opened.Node) };
                }
                catch
                {
                    http.Dispose();
                    throw;
                }
            };
        });
        builder.Services.AddSingleton(services => new PtzSessions(services.GetRequiredService<PtzConnect>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<PtzOptions>()));
        builder.Services.AddSingleton(services => new PtzReadGate(services.GetRequiredService<TimeProvider>(), services.GetRequiredService<PtzOptions>()));
        builder.Services.AddSingleton(services => new PtzStore(services.GetRequiredService<ControlDatabase>()));
        // Each camera's zones.
        // The alert rules, their matches, the zone editor's write-through to them, and day one, which runs before the
        // configuration pusher and the dispatcher start.
        builder.Services.AddSingleton(services => new AlertRuleStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new AlertMatchStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));

        // "Mute this rule for 1 h" and the preview of a drafted rule over what is stored.
        builder.Services.AddSingleton(services => new RuleMuteStore(services.GetRequiredService<ControlDatabase>()));

        // The Alerts feed, its reviewed marks, the wrong-detection dataset of "False alarm" and the users' own views.
        builder.Services.AddSingleton(services => new FeedStore(services.GetRequiredService<LogDatabase>(), () =>
        {
            FilterPaths paths = services.GetRequiredService<FilterPaths>();
            return paths.Rules == RulePath.FilterRules ? paths.SwitchedAt : null;
        }));
        builder.Services.AddSingleton(services => new AlertMarkStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new FeedViewStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new WrongDetectionStore(
            services.GetRequiredService<LogDatabase>(), services.GetRequiredService<BestFrameStore>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new RulePreview(
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<ZoneStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetService<CameraAlarmsState>()));
        builder.Services.AddSingleton(services => new AlertRuleInputs(
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<AccountStore>(),
            services.GetRequiredService<NotificationStore>()));
        // Zones are places: saving them never makes, changes or removes a filter or a rule.
        builder.Services.AddSingleton(services => new ZoneStore(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));

        // A zone of more than 24 points, drawn before the limit, is simplified to 24 at start, each one audited.
        builder.Services.AddSingleton(services => new ZonePointsMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<ZoneStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<IAuditLog>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<ZonePointsMigration>());
        builder.Services.AddSingleton(services => new DayOneMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<ZoneStore>(),
            services.GetRequiredService<AlertRuleStore>(),
            services.GetRequiredService<AlertRuleInputs>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<DayOneMigration>());

        // The filters, and the one-shot copy of today's rules and views into them, after day one.
        builder.Services.AddSingleton(services => new FilterStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new FilterQuery(services.GetRequiredService<LogDatabase>()));
        // The filter groups: the core's four, each module's from its manifest, and any registered beside them (an additive extension point). Made anew
        // each time they are asked for: a module a person adds has its group from then on.
        builder.Services.AddTransient(services => new FilterListGroups(
            [
                .. services.GetRequiredService<ModuleRegistry>().FilterGroups,
                .. services.GetRequiredService<Modules.Added.AddedModules>().FilterGroups,
                .. services.GetServices<FilterListGroup>(),
            ]));
        builder.Services.AddSingleton<FilterPreviewGate>();
        builder.Services.AddSingleton(services => new FilterMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<LogDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<FilterMigration>());

        // The rule filters get the facts they lacked, once, right after the copy.
        builder.Services.AddSingleton(services => new FilterFactsBackfill(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<FilterFactsBackfill>());

        // The subscriptions, and the one-shot move of today's matrix, mutes and rule pushes into them, right after the backfill.
        builder.Services.AddSingleton(services => new SubscriptionStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new NoticeLogStore(services.GetRequiredService<LogDatabase>()));
        builder.Services.AddSingleton(services => new SubscriptionMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<NotificationStore>(),
            services.GetRequiredService<IAuditLog>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<SubscriptionMigration>());

        // Delivery settings: the subscriptions' quiet hours become each user's own, once, after the subscriptions are made.
        builder.Services.AddSingleton(services => new QuietHoursMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<QuietHoursMigration>());

        // The rules on filters, the one-shot move of today's rules' priority, and footage keeping into them (mutes stay notifications only), right after the
        // subscriptions; and their reader, which stays on today's path (RulePaths.Live) until the switch below.
        builder.Services.AddSingleton(services => new FilterRuleStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new FilterRuleMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<FilterRuleMigration>());

        // The switch. The re-run of the subscription and rule copies, right after them, writes the keys that let the box take the new paths
        // (NotificationPaths.Live, RulePaths.Live); a test's choice of path is taken as it is. The filters, subscriptions and rules are
        // cached by their stamp; the rules' verdicts are kept in the log database.
        builder.Services.AddSingleton(services => new Switchover(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<Switchover>());

        // The Alert column and the built-in camera events rule become the "Camera alarms" filters, once, right after the switch;
        // events.counted is taken first, before anything can drop it. A test may hold the conversion back (CameraAlarmsChoice).
        builder.Services.AddSingleton(services => new CameraAlarmsMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetService<CameraAlarmsChoice>()?.Hold ?? services.GetService<NotificationPathChoice>()?.Path == NotificationPath.Matrix,
            DeliveryApi.ChannelsOf(services.GetServices<INotificationChannel>())));
        builder.Services.AddHostedService(services => services.GetRequiredService<CameraAlarmsMigration>());
        builder.Services.AddSingleton(services => services.GetRequiredService<FilterPaths>().Alarms);

        // Delivery settings: the subscriptions' channels become each user's channels for each level, with every
        // subscription that differs keeping its own as a visible override; once, after the switchover's re-run and the Camera alarms filters made the subscriptions.
        builder.Services.AddSingleton(services => new DeliveryChannelsMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetService<DeliveryChannelsChoice>()?.Hold ?? false,
            !(services.GetService<CameraAlarmsChoice>()?.Hold ?? services.GetService<NotificationPathChoice>()?.Path == NotificationPath.Matrix)));
        builder.Services.AddHostedService(services => services.GetRequiredService<DeliveryChannelsMigration>());

        // One urgency scale: the priority rules become the filters' urgency, and every subscription from before a nudge of
        // it that keeps its level; once, waiting for nothing (a subscription without a nudge goes at its own level until then).
        builder.Services.AddSingleton(services => new UrgencyMigration(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<IAuditLog>(),
            !(services.GetService<CameraAlarmsChoice>()?.Hold ?? services.GetService<NotificationPathChoice>()?.Path == NotificationPath.Matrix)));
        builder.Services.AddHostedService(services => services.GetRequiredService<UrgencyMigration>());

        // The detector's old system filters never fire (every alert names its rule); once, they go with their
        // subscriptions and places. Nothing makes them again, so it waits for nothing.
        builder.Services.AddSingleton(services => new RetiredSystemFilters(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<IAuditLog>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<RetiredSystemFilters>());

        // Camera and recording health: a box that moved to subscriptions before the health notices existed gets their system filters and
        // its admins' default subscriptions, once, after that move.
        builder.Services.AddSingleton(services => new HealthSystemFilters(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<IAuditLog>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<HealthSystemFilters>());

        // The quieter health defaults: an admin subscribed by the older ones to a sub-stream-only recording or to a camera's own recovery,
        // and never since changed, is unsubscribed, once, after the health filters were made.
        builder.Services.AddHostedService(services => new QuietHealthPushes(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));

        // Home and Away: the Mode changed row's system filter on a box that moved to subscriptions before it existed.
        builder.Services.AddHostedService(services => new HomeAway.ModeSystemFilter(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));

        // Access tokens: the same for the row of one about to expire, its admins subscribed, once.
        builder.Services.AddHostedService(services => new TokenExpirySystemFilter(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<IAuditLog>()));

        // The lists without a filter get one at start: those made before lists had one, and those whose filter was deleted; idempotent.
        builder.Services.AddSingleton(services => new Modules.ListFilterBackfill(
            services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<Modules.ListFilterBackfill>());
        // 2026-11-15: the watch-list entries saved before the script look-alikes get the key a new entry gets; idempotent.
        builder.Services.AddSingleton(services => new Modules.MemberKeyRefresh(
            services.GetRequiredService<IdentityStore>(), services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<Modules.MemberKeyRefresh>());
        builder.Services.AddSingleton(services => new FilterPaths(
            services.GetRequiredService<ControlDatabase>(),
            services.GetService<NotificationPathChoice>()?.Path ?? NotificationPaths.Live,
            services.GetService<NotificationPathChoice>() is not null,
            services.GetService<RulePathChoice>()?.Path ?? RulePaths.Live,
            services.GetService<RulePathChoice>() is not null));
        builder.Services.AddSingleton(services => new FilterCache(services.GetRequiredService<ControlDatabase>()));
        builder.Services.AddSingleton(services => new VerdictStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new EventRules(
            services.GetRequiredService<FilterPaths>(),
            services.GetRequiredService<FilterCache>(),
            services.GetRequiredService<VerdictStore>(),
            services.GetService<ObjectStore>(),
            services.GetService<ZoneStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<TimeProvider>())
        {
            Vectors = FilterVectors.From(services),
            Events = services.GetService<EventStore>(),
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<EventRules>());

        // The AI host, local on its socket or remote over mutual TLS, dialled only while a camera uses the
        // detector; the marker that has the supervisor run a local one; the pusher that keeps it at the configuration (a test swaps in its fake).
        builder.Services.AddSingleton(services => new AnalysisSupervisorMarker(
            options.AiAddress is null ? options.AiMarker : null,
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory)));
        builder.Services.AddSingleton<IAiHost>(services => new AiHostClient(
            options,
            services.GetRequiredService<AnalysisSupervisorMarker>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Meter>()));
        // Analysis replay: the box's one replay at a time, its call to the AI host and the queue its socket sends.
        builder.Services.AddSingleton(services => new ReplaySessions(
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<AnalysisSupervisorMarker>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions));
        // The results of the pusher's one watch become events, objects, links and best frames; the best frames are swept.
        builder.Services.AddSingleton(services => new AnalysisResultsIngest(
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<BestFrameStore>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<ControlDatabase>().SiteId(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            AlertingOf(services.GetRequiredService<ZoneStore>(), services.GetRequiredService<SettingsStore>(), services.GetRequiredService<AlertRuleStore>()),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<AlertMatchStore>())
        {
            Skipped = span => services.GetRequiredService<Tier2.RecheckSweep>().Take(span),

            // A vehicle's plate jobs are queued as its track is stored. An ended track's direction is written.
            // A newly confirmed track is a scene trigger.
            Tracks = new TrackListeners([
                services.GetRequiredService<Tier2.Tier2Enqueuer>(), .. services.GetRequiredService<IReadOnlyList<AppearanceIngest>>(), services.GetRequiredService<Tier2.SceneScheduler>()]),
        });
        // The stays rules' clock, each second.
        AddOnLogs(builder.Services, services => new Alerts.StaysSweep(services.GetRequiredService<AnalysisResultsIngest>(), services.GetRequiredService<TimeProvider>()));
        // The camera's own motion and objects wake the detector of a camera that takes the camera's word; started with the logs' services.
        builder.Services.AddSingleton(services => new CameraEventWake(
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        AddOnLogs(builder.Services, services => new BestFrameSweep(
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<BestFrameStore>(),
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        // The scenes of the module whose manifest declares them, the encoded queries, and the sweep that follows the
        // footage and the module's vector_days setting. None when no module declares scenes.
        builder.Services.AddSingleton<IReadOnlyList<SceneStore>>(services =>
            services.GetRequiredService<ModuleRegistry>().All.FirstOrDefault(module => module.Scenes is not null) is { } withScenes
                ? [new SceneStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>(), withScenes.Id)]
                : []);
        builder.Services.AddSingleton(services => new TextVectorCache(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<IHostedService>(services => services.GetRequiredService<IReadOnlyList<SceneStore>>() is [{ } scenes]
            ? OnLogs(services, () => new SceneSweep(
                scenes,
                services.GetRequiredService<LogDatabase>(),
                services.GetRequiredService<SettingsStore>(),
                services.GetRequiredService<IMediaCore>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>())
            {
                Index = services.GetRequiredService<IReadOnlyList<VectorSearch>>() is [{ } index] ? index : null,

                // The host's one clock, as the best frames' sweep it follows.
                Pace = services.GetRequiredService<TimeProvider>(),
            })
            : new NothingToRun());
        // The vector index of the module whose tier-2 answers are image vectors (its manifest's tier2.kind), built on
        // its first query while the module is on; the events purge and a source's deletion drop the objects they delete. None when no
        // manifest declares that kind.
        builder.Services.AddSingleton<IReadOnlyList<VectorSearch>>(services =>
        {
            ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
            if (registry.All.FirstOrDefault(module => module.Tier2?.Kind == AppearanceIngest.Tier2Kind) is not { } images)
            {
                return [];
            }

            var search = new VectorSearch(services.GetRequiredService<LogDatabase>(), images.Id, () => ModuleGate.IsOn(services, registry, images));
            // The rows in memory on the AI load, when the module's manifest declares the figure.
            services.GetRequiredService<AiLoad.ModuleFigureIntake>().Watch(images.Id, VectorSearch.ResidentRowsFigure, () => search.ResidentRows);
            services.GetRequiredService<EventStore>().ObjectsGone += ids =>
            {
                try
                {
                    search.Remove(QuantizedVectorIndex.ObjectOwner, ids);
                }
                catch (Microsoft.Data.Sqlite.SqliteException)
                {
                    // Reading whether the module is on failed: the purge has committed all the same, and the index is rebuilt at the next start.
                }
            };
            // A switch turned off, or the cameras it was on for gone: the index goes now, not at its next use. The handlers only take
            // note (they run on the saving thread); the check runs on the pool.
            void Recheck()
            {
                if (search.IsBuilt)
                {
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            search.Recheck();
                        }
                        catch (Microsoft.Data.Sqlite.SqliteException)
                        {
                            // The next query or write checks again.
                        }
                    });
                }
            }

            services.GetRequiredService<SettingsStore>().Changed += Recheck;
            services.GetRequiredService<CameraStore>().Changed += Recheck;
            return [search];
        });
        // What a filter's describes condition reads, for the module that contributes the kind and whose image vectors the
        // index searches: a sentence's kept vectors with its model's bands, and an object's best score. None when no module contributes it.
        builder.Services.AddSingleton<IReadOnlyList<FilterVectors>>(services =>
            services.GetRequiredService<ModuleRegistry>().All
                    .FirstOrDefault(module => module.Contributes.FilterConditions.Contains(DescribesCondition.Name, StringComparer.Ordinal)) is { } describes
                && services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == describes.Id) is { } index
                ? [new FilterVectors(describes.Id, services.GetRequiredService<TextVectorCache>(), index, services.GetRequiredService<Library.ModelLibrary>().Catalogue.ScoreBands)
                {
                    StoredAttributes = objectId => AppearanceAttributes.Stored(services.GetRequiredService<EnrichmentStore>().ForObject(objectId, describes.Id)),
                    AttributeLeast = camera => describes.Tier2 is { } tier2
                        ? Tier2.Tier2Enqueuer.LeastConfidence(tier2, services.GetRequiredService<SettingsStore>().Resolve(camera).Settings)
                        : 1,
                }]
                : []);
        // The one reader of sentences, for the ranked search and for a filter's describes when it is saved, over the same
        // module's vectors. The worker is the AI host's link, unless a runner of its own is registered (tests).
        builder.Services.AddSingleton<IReadOnlyList<SentenceReader>>(services =>
            services.GetRequiredService<IReadOnlyList<FilterVectors>>() is [{ } vectors]
                && services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == vectors.Module) is { } searched
                ? [new SentenceReader(
                    vectors.Module,
                    services.GetRequiredService<TextVectorCache>(),
                    searched,
                    // 2026-11-16: only the text model in use is asked; the other set's hours read not_indexed until re-indexed.
                    () => TextModelsInUse(services.GetRequiredService<Library.ModelLibrary>(), services.GetRequiredService<ModuleRegistry>(), services.GetRequiredService<SettingsStore>()),
                    () => services.GetService<ITier2Runner>() ?? services.GetRequiredService<IAiHost>() as ITier2Runner,
                    // A fresh install has no text model: a search says so and where to install it, never that the worker is away.
                    () => TextModelOf(services.GetRequiredService<Library.ModelLibrary>()))]
                : []);
        builder.Services.AddSingleton(services => new AnalysisConfigurationPusher(
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<AnalysisResultsIngest>(),
            services.GetRequiredService<AnalysisSupervisorMarker>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<ZoneStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<PtzStore>(),
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory),
            services.GetRequiredService<ModuleRegistry>(),
            services.GetRequiredService<Library.ModelLibrary>().Catalogue)
        {
            Autotrack = services.GetRequiredService<Autotrack.AutotrackSignals>(),
            Models = services.GetRequiredService<Library.ModelLibrary>(),
            Parking = services.GetRequiredService<PtzParking>(),
        });
        builder.Services.AddHostedService(services => services.GetRequiredService<AnalysisConfigurationPusher>());

        // The model library: this host owns <data>/models and sends the AI host each model over its link.
        builder.Services.AddSingleton(_ => new Library.ModelLibrary(Path.Combine(options.DataDirectory, "models"), Library.ModelCatalogue.Builtin()));
        builder.Services.AddSingleton(services => new Library.ModelSender(
            services.GetRequiredService<Library.ModelLibrary>(),
            services.GetRequiredService<IAiHost>(),
            () => services.GetRequiredService<SettingsStore>().Snapshot().ResolveGlobal().Settings.DetectionModel,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(Library.LibraryLog.Category))
        {
            // A module's models go only while it is on somewhere (off costs nothing).
            TaskNeeded = task => TaskNeededFor(services.GetRequiredService<ModuleRegistry>(), services.GetRequiredService<SettingsStore>().Snapshot(), task),
            // 2026-11-16: only the module models used go, so the AI host loads the one the admin chose.
            NotUsed = () => NotUsedByModules(services.GetRequiredService<Library.ModelLibrary>(), services.GetRequiredService<ModuleRegistry>(), services.GetRequiredService<SettingsStore>()),
        });
        builder.Services.AddSingleton(services => new Library.ModelSync(
            services.GetRequiredService<Library.ModelSender>(),
            services.GetRequiredService<Library.ModelLibrary>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<AnalysisConfigurationPusher>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(Library.LibraryLog.Category)));
        builder.Services.AddHostedService(services => services.GetRequiredService<Library.ModelSync>());
        builder.Services.AddSingleton(services => new Library.ModelDownloads(
            services.GetRequiredService<Library.ModelLibrary>(),
            Library.ModelDownloads.PlatformHandler(),
            services.GetService<Audit.IAuditLog>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(Library.LibraryLog.Category)));
        builder.Services.AddSingleton(_ => new BoxMemory(BoxMemory.Read));
        builder.Services.AddSingleton<IPtzPresetUsers>(services => new HomePresetUsers(services.GetRequiredService<SettingsStore>()));
        builder.Services.AddSingleton<IPtzPresetUsers>(services => new Autotrack.AutotrackPresetUsers(services.GetRequiredService<SettingsStore>()));
        builder.Services.AddSingleton<IPtzQuirkProfiles, NoPtzQuirkProfiles>();
        builder.Services.AddSingleton<PtzParking>();
        builder.Services.AddSingleton<PtzService>();
        builder.Services.AddSingleton<IPtzSessionEnds>(services => services.GetRequiredService<PtzService>());
        builder.Services.AddSingleton<PtzIdleHome>();
        // Hosted services stop in the reverse order: the move home and the stops of the clock end first, then the cameras are stopped.
        builder.Services.AddHostedService(services => new PtzShutdown(services.GetRequiredService<PtzService>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<PtzIdleHome>());

        // Whether each PTZ camera is at home and moving, for the AI host.
        builder.Services.AddSingleton(services => new PtzHomeTracker(
            services.GetRequiredService<PtzService>(),
            services.GetRequiredService<PtzStore>(),
            services.GetRequiredService<PtzLeases>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory)));
        builder.Services.AddHostedService(services => services.GetRequiredService<PtzHomeTracker>());

        // PTZ controls switched off away from home: home first, fixed then.
        builder.Services.AddSingleton<PtzSwitchWatch>();
        builder.Services.AddHostedService(services => services.GetRequiredService<PtzSwitchWatch>());

        // Autotrack, one loop per followed camera, fed the AI host's target boxes by the pusher's watch through its signals.
        builder.Services.AddSingleton<Autotrack.AutotrackSignals>();
        builder.Services.AddSingleton(services => new Autotrack.AutotrackService(
            services.GetRequiredService<PtzService>(),
            services.GetRequiredService<PtzLeases>(),
            services.GetRequiredService<PtzStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<IAiHost>(),
            services.GetRequiredService<Autotrack.AutotrackSignals>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<AccountStore>(),
            services.GetRequiredService<IAuditLog>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<Autotrack.AutotrackService>());

        // A filter's follow rule starts a follow of the track it matched on its PTZ camera.
        builder.Services.AddSingleton(services => new Autotrack.AutotrackRuleStarter(
            services.GetRequiredService<FilterCache>(),
            services.GetService<ObjectStore>(),
            services.GetService<ZoneStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<Autotrack.AutotrackService>(),
            services.GetService<IEventBus>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetService<CameraStore>())
        {
            Vectors = FilterVectors.From(services),
            Events = services.GetService<EventStore>(),
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Autotrack.AutotrackRuleStarter>());

        // The box's time and the cameras' clocks. A test swaps NtpQuery, so no test sends to a network.
        builder.Services.AddSingleton(services => new SntpClient(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<NtpQuery>(services =>
        {
            SntpClient client = services.GetRequiredService<SntpClient>();
            return (server, cancellation) => client.QueryAsync(server, BoxTimeService.QueryLimit, cancellation);
        });
        builder.Services.AddSingleton(services => new BoxTimeService(
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<NtpQuery>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new CameraClockWatch(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddHostedService<ClockServices>();

        // The event log, the event bus, the system events and the audit writer: logs.sqlite, beside the control database.
        builder.Services.AddSingleton(services => LogDatabase.Open(
            Path.Combine(options.DataDirectory, LogDatabase.FileName),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        // The one owner of <data>/objects/, whose files the purge deletes after it commits.
        builder.Services.AddSingleton(services => new BestFrameStore(options.DataDirectory, services.GetRequiredService<ILoggerFactory>()));
        // The one owner of <data>/crops/, a folder per module, each capped by its manifest's tier2.cropCapMiB; every
        // delete of an enrichment's or a sample's row deletes its crop through it after the commit, and its sweep takes the files no row names.
        builder.Services.AddSingleton(services => new EnrichmentCropStore(options.DataDirectory, services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<ModuleRegistry>().All
                .Where(module => module.Tier2 is { CropCapMiB: > 0 })
                .ToDictionary(module => module.Id, module => (long)module.Tier2!.CropCapMiB << 20, StringComparer.Ordinal)));
        builder.Services.AddSingleton<IEnrichmentCrops>(services => services.GetRequiredService<EnrichmentCropStore>());
        // Plates precision, stage 1: the static places of the modules that learn them (tier2.staticPlaces), aged out beside the crops' sweep.
        builder.Services.AddSingleton(services => new StaticPlaceStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        AddOnLogs(builder.Services, services => new Tier2.EnrichmentCropSweep(
            services.GetRequiredService<EnrichmentCropStore>(),
            services.GetRequiredService<LogDatabase>(),
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            Places = services.GetRequiredService<StaticPlaceStore>(),
        });
        // The purge deletes the crops of the enrichments it removes through IEnrichmentCrops.
        builder.Services.AddSingleton(services => new EventStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<BestFrameStore>(),
            services.GetService<IEnrichmentCrops>()));
        builder.Services.AddSingleton(services => new AuditStore(services.GetRequiredService<LogDatabase>()));
        builder.Services.AddSingleton(services => new AuditRenderer(services.GetRequiredService<IdentityStore>(), services.GetRequiredService<Modules.ListReaders>()));
        // Detection's data is our source's rows in the core's tables, deleted by its own owner.
        builder.Services.AddSingleton<IModuleDataOwner>(services => new DetectionData(services.GetRequiredService<EventStore>(), services.GetRequiredService<WrongDetectionStore>())
        {
            // The modules' events of our source (their tier2.event, and those they retired) go with ours, counted as theirs.
            ModuleKinds = services.GetRequiredService<ModuleRegistry>().All
                .SelectMany(module => module.RetiredEventKinds.Select(RetiredEventKinds.Parts)
                    .Concat(module.Tier2?.Event is null ? Array.Empty<(string Source, string Kind)>() : [module.Tier2.EventParts])
                    .Where(parts => parts.Source == Domain.Analysis.AnalysisSources.ServerAnalytics)
                    .Select(parts => (parts.Kind, module.Id)))
                .ToDictionary(pair => pair.Kind, pair => pair.Id, StringComparer.Ordinal),
        });
        builder.Services.AddSingleton(services => new ModuleData(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<LogDatabase>(), services.GetService<IEnrichmentCrops>(),
            services.GetServices<IModuleDataOwner>())
        {
            EnrichmentDeleted = key => services.GetRequiredService<OpenEvents>().DropEnrichment(key),
        });
        builder.Services.AddSingleton(services => new SeenKindStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        // The modules' enrichments, identities and lists, one schema for plates and faces.
        builder.Services.AddSingleton(services => new EnrichmentStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>(), services.GetService<IEnrichmentCrops>()));
        builder.Services.AddSingleton(services => new IdentityStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new ListStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new ListCooldowns(services.GetRequiredService<ControlDatabase>()));
        builder.Services.AddSingleton(services => new TextReadStore(services.GetRequiredService<LogDatabase>()));
        // The reads there were before the trigram index of read keys go into it after the box is open (log migration 22).
        AddOnLogs(builder.Services, services => ActivatorUtilities.CreateInstance<TextIndexFill>(services));
        // The vectors of objects and scenes, the face data of sightings, and the faces module's galleries.
        builder.Services.AddSingleton(services => new EmbeddingStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        // Its deletes take only files in the faces module's own crop folder.
        builder.Services.AddSingleton(services => new FaceSightingStore(services.GetRequiredService<LogDatabase>(), services.GetService<IEnrichmentCrops>(),
            FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>())));
        // Unknown faces and face vectors per camera, hourly; nothing when no module owns the galleries (its manifest failed).
        builder.Services.AddSingleton<IHostedService>(services => FaceSampleStore.OwnerOf(services.GetRequiredService<ModuleRegistry>()) is null
            ? new NothingToRun()
            : OnLogs(services, () => new Faces.FaceRetentionSweep(services.GetRequiredService<FaceSightingStore>(),
            services.GetRequiredService<FaceSampleStore>(), services.GetRequiredService<SettingsStore>(), services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<CaseStore>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<ILoggerFactory>())));
        builder.Services.AddSingleton(services => new FaceSampleStore(services.GetRequiredService<ControlDatabase>(),
            FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>()), services.GetRequiredService<TimeProvider>(),
            services.GetService<IEnrichmentCrops>(), services.GetRequiredService<LogDatabase>(), services.GetRequiredService<IdentityStore>()));
        // The enrolled galleries in memory, read again on every gallery change.
        builder.Services.AddSingleton(services => new Faces.FaceIndex(services.GetRequiredService<FaceSampleStore>()));
        builder.Services.AddSingleton(services => new FaceCalibrationStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        // One naming of a group of unknown faces at a time, and the groups just named, so a double submit makes one person.
        builder.Services.AddSingleton<Faces.FaceGroupNaming>();
        builder.Services.AddSingleton<Faces.FacePhotoHolds>();
        // A person's samples and enrolment from a sighting, behind the people API.
        builder.Services.AddSingleton(services => new Faces.FacePeople(FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>()),
            services.GetRequiredService<IdentityStore>(), services.GetRequiredService<FaceSampleStore>()));
        // A person's delete across both databases, and its finish at start when a stop cut it short. The finish runs
        // as the host starts, in its own start-up step, before the tier-2 enqueuer below queues new face jobs; nothing runs
        // when no module owns the galleries (its manifest failed). Later it tries every minute a delete whose logs a reader kept busy.
        // The face decisions and the delete's last pass share one gate (FaceDecisionGate), so no name of a deleted person is written after.
        builder.Services.AddSingleton<Faces.FaceDecisionGate>();
        builder.Services.AddSingleton(services =>
        {
            Domain.Modules.ModuleManifest module = services.GetRequiredService<ModuleRegistry>().Find(FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>()))!;
            return new Faces.IdentityDeletion(module.Id, module.Name, module.Tier2?.EventParts ?? (string.Empty, string.Empty),
                services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<IdentityStore>(), services.GetRequiredService<FaceSampleStore>(),
                services.GetRequiredService<FaceSightingStore>(), services.GetRequiredService<EventStore>(), services.GetRequiredService<IEventBus>(),
                services.GetRequiredService<IAuditLog>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<Faces.FaceDecisionGate>());
        });
        // Merging two people, under the same gate for its whole run; a person being deleted is not merged.
        builder.Services.AddSingleton(services =>
        {
            Domain.Modules.ModuleManifest module = services.GetRequiredService<ModuleRegistry>().Find(FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>()))!;
            return new Faces.IdentityMerge(module.Id, module.Name, module.Tier2?.EventParts ?? (string.Empty, string.Empty),
                services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<IdentityStore>(), services.GetRequiredService<FaceSampleStore>(),
                services.GetRequiredService<FaceSightingStore>(), services.GetRequiredService<EventStore>(), services.GetRequiredService<IEventBus>(),
                services.GetRequiredService<IAuditLog>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<Faces.FaceDecisionGate>(),
                services.GetRequiredService<Faces.IdentityDeletion>());
        });
        builder.Services.AddSingleton<IHostedService>(services => FaceSampleStore.OwnerOf(services.GetRequiredService<ModuleRegistry>()) is null
            ? new NothingToRun()
            : OnLogs(services, () => new Faces.IdentityDeletionResume(services.GetRequiredService<Faces.IdentityDeletion>(), services.GetRequiredService<ILoggerFactory>(),
                services.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton(services =>
        {
            string module = FaceSampleStore.ModuleOf(services.GetRequiredService<ModuleRegistry>());
            return new Faces.FaceGallery(module, services.GetRequiredService<Faces.FacePeople>(), services.GetRequiredService<FaceSampleStore>(),
                services.GetRequiredService<ObjectStore>(), services.GetRequiredService<EnrichmentStore>(), services.GetRequiredService<EmbeddingStore>(),
                services.GetRequiredService<SettingsStore>(), new Faces.FaceCropStore(services.GetRequiredService<EnrichmentCropStore>(), module),
                services.GetRequiredService<TimeProvider>());
        });

        // The persistent tier-2 queue, its dispatcher, and the read grants it sends with each job (key rotated at start).
        builder.Services.AddSingleton(services => new Tier2.Tier2JobStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services =>
        {
            var grants = new Tier2.ReadGrants(
                options.Keys, services.GetRequiredService<TimeProvider>(), services.GetRequiredService<IAuditLog>(), services.GetRequiredService<Meter>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory));
            grants.TryRotate();
            return grants;
        });
        // The modules with tier-2 work (their manifests' tier2): their tracks' jobs are queued, and their reads stored.
        // A module whose tier-2 kind is appearance has its answers stored as vectors and attributes, told on the object's own
        // event, and its ended tracks get their direction. None when no manifest declares that kind.
        builder.Services.AddSingleton<IReadOnlyList<AppearanceIngest>>(services =>
            services.GetRequiredService<ModuleRegistry>().All.FirstOrDefault(module => module.Tier2?.Kind == AppearanceIngest.Tier2Kind) is { } smartSearch
                ? [new AppearanceIngest(
                    smartSearch,
                    services.GetRequiredService<EnrichmentStore>(),
                    services.GetRequiredService<ObjectStore>(),
                    services.GetRequiredService<OpenEvents>(),
                    services.GetRequiredService<SettingsStore>(),
                    services.GetRequiredService<TimeProvider>(),
                    services.GetRequiredService<ILoggerFactory>())
                {
                    ModuleOn = (camera, module) => ModuleOnFor(services, camera, module),
                    Index = services.GetRequiredService<IReadOnlyList<VectorSearch>>() is [{ } index] ? index : null,
                    // Scene jobs' answers make or extend the module's scenes.
                    Scenes = services.GetRequiredService<IReadOnlyList<SceneStore>>().FirstOrDefault(scenes => scenes.Module == smartSearch.Id),
                    Embeddings = services.GetRequiredService<EmbeddingStore>(),
                    SceneOrigins = services.GetRequiredService<Tier2.SceneJobOrigins>(),
                    SceneExtendOf = services.GetRequiredService<Library.ModelLibrary>().Catalogue.SceneExtendOf,
                    MaskRevision = camera => services.GetRequiredService<PrivacyMasks>().Set(camera).Revision,
                    // A scene added or extended is read into the vector index again, across its new span.
                    SceneChanged = AppearanceIngest.RefreshScene(
                        services.GetRequiredService<IReadOnlyList<VectorSearch>>() is [{ } sceneIndex] ? sceneIndex : null,
                        services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory)),
                }]
                : []);
        builder.Services.AddSingleton<IHostedService>(services =>
        {
            if (services.GetRequiredService<IReadOnlyList<AppearanceIngest>>() is not [{ } appearance])
            {
                return new NothingToRun();
            }

            // The scenes extended on the AI load, when the module's manifest declares the figure.
            services.GetRequiredService<AiLoad.ModuleFigureIntake>().Watch(appearance.ModuleId, AppearanceIngest.ScenesExtendedFigure, () => appearance.ScenesExtended);
            return OnLogs(services, () => appearance);
        });
        // A privacy mask drawn, changed or removed later takes what the module made under it, and queues a re-index.
        builder.Services.AddSingleton<IHostedService>(services =>
        {
            if (services.GetRequiredService<IReadOnlyList<AppearanceIngest>>() is not [{ } ingest])
            {
                return new NothingToRun();
            }

            // Made, and told of mask changes, only while the logs are in use: a refused log takes no change.
            return OnLogs(services, () =>
            {
                var handler = new MaskChangeHandler(ingest, services.GetRequiredService<LogDatabase>(), services.GetRequiredService<PrivacyMasks>().Set,
                    services.GetRequiredService<TimeProvider>(), services.GetRequiredService<ILoggerFactory>())
                {
                    Scenes = services.GetRequiredService<IReadOnlyList<SceneStore>>().FirstOrDefault(scenes => scenes.Module == ingest.ModuleId),
                    Index = services.GetRequiredService<IReadOnlyList<VectorSearch>>() is [{ } index] ? index : null,
                    Reindex = services.GetRequiredService<Tier2.ReindexJobs>(),
                    ModuleOn = camera => ModuleOnFor(services, camera, ingest.ModuleId),
                    Cameras = () => [.. services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)],
                    Sizes = camera => services.GetRequiredService<MediaLink>().LastStatus?.Streams is { } streams
                        && streams.FirstOrDefault(stream => stream.CameraId == camera && stream.Role == Bullseye.Contracts.Media.StreamRole.Sub) is { Width: > 0, Height: > 0 } sub
                        && streams.FirstOrDefault(stream => stream.CameraId == camera && stream.Role == Bullseye.Contracts.Media.StreamRole.Main) is { Width: > 0, Height: > 0 } main
                            ? new Domain.Tier2.PictureSizes(sub.Width, sub.Height, main.Width, main.Height)
                            : null,
                };
                services.GetRequiredService<PrivacyMasks>().Changed += handler.Changed;
                return handler;
            });
        });
        // The face coverage measurement: its measure jobs' answers are only counted, never stored. One per module whose
        // tier-2 kind is a face, so a missing or failed faces manifest leaves none (a bad manifest disables only its module).
        builder.Services.AddSingleton<IReadOnlyList<Faces.FaceCoverageRuns>>(services =>
        [
            .. services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2?.Kind == FaceSightingStore.Kind).Select(module => new Faces.FaceCoverageRuns(
                module,
                services.GetRequiredService<ObjectStore>(),
                services.GetRequiredService<EnrichmentStore>(),
                services.GetRequiredService<SettingsStore>(),
                services.GetRequiredService<Tier2.Tier2JobStore>(),
                services.GetRequiredService<TimeProvider>(),
                camera => services.GetRequiredService<MediaLink>().LastStatus?.Streams
                    .FirstOrDefault(stream => stream.CameraId == camera && stream.Role == Bullseye.Contracts.Media.StreamRole.Main) is { Width: > 0, Height: > 0 } main
                        ? (main.Width, main.Height)
                        : null)),
        ]);
        // The body matching measurement: it reads named tracks and their stored vectors, queues nothing and writes nothing. One per
        // module whose tier-2 kind is a face, as the coverage measurement.
        builder.Services.AddSingleton<IReadOnlyList<Faces.BodyMatchingRuns>>(services =>
        [
            .. services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2?.Kind == FaceSightingStore.Kind).Select(module => new Faces.BodyMatchingRuns(
                module,
                services.GetRequiredService<ObjectStore>(),
                services.GetRequiredService<EnrichmentStore>(),
                services.GetRequiredService<IdentityStore>(),
                services.GetRequiredService<FaceCalibrationStore>(),
                services.GetRequiredService<FaceSightingStore>(),
                services.GetRequiredService<EmbeddingStore>(),
                services.GetRequiredService<TimeProvider>(),
                camera => services.GetRequiredService<MediaLink>().LastStatus?.Streams
                    .FirstOrDefault(stream => stream.CameraId == camera && stream.Role == Bullseye.Contracts.Media.StreamRole.Main) is { Height: > 0 } main
                        ? (main.Height, main.HasFramesPerSecond ? main.FramesPerSecond : null)
                        : null,
                loggers: services.GetRequiredService<ILoggerFactory>())),
        ]);
        builder.Services.AddSingleton<IReadOnlyList<Tier2.ITier2Results>>(services =>
        [
            .. services.GetRequiredService<IReadOnlyList<AppearanceIngest>>(),
            // The module whose tier-2 kind is a face (by its manifest) matches its crops against the enrolled galleries.
            .. services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2?.Kind == FaceSightingStore.Kind).Select(module => new Faces.FaceIngest(
                module,
                services.GetRequiredService<FaceSightingStore>(),
                services.GetRequiredService<EnrichmentStore>(),
                services.GetRequiredService<EmbeddingStore>(),
                new Faces.FaceCropStore(services.GetRequiredService<EnrichmentCropStore>(), module.Id),
                services.GetRequiredService<ObjectStore>(),
                services.GetRequiredService<EventStore>(),
                services.GetRequiredService<OpenEvents>(),
                services.GetRequiredService<SettingsStore>(),
                services.GetRequiredService<Faces.FaceIndex>(),
                services.GetRequiredService<IdentityStore>(),
                services.GetRequiredService<ListStore>(),
                services.GetRequiredService<FaceCalibrationStore>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>(),
                services.GetRequiredService<Faces.FaceDecisionGate>())),
            .. services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2 is not null && module.Tier2.Kind != AppearanceIngest.Tier2Kind
                && module.Tier2.Kind != FaceSightingStore.Kind).Select(module => new Tier2.EnrichmentIngest(
                module,
                services.GetRequiredService<EnrichmentStore>(),
                services.GetRequiredService<EnrichmentCropStore>(),
                services.GetRequiredService<ObjectStore>(),
                services.GetRequiredService<EventStore>(),
                services.GetRequiredService<OpenEvents>(),
                services.GetRequiredService<SettingsStore>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>())
            {
                // A module with identities matches its reads against its lists and the identities themselves.
                Lists = module.Identities is not null ? services.GetRequiredService<ListStore>() : null,
                Identities = module.Identities is not null ? services.GetRequiredService<IdentityStore>() : null,
                Places = module.Tier2!.StaticPlaces ? services.GetRequiredService<StaticPlaceStore>() : null,
            }),
        ]);
        builder.Services.AddSingleton(services => new Tier2.Tier2Enqueuer(
            services.GetRequiredService<ModuleRegistry>().All,
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<EnrichmentStore>(),
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            ModuleOn = (camera, module) => ModuleOnFor(services, camera, module),
            ModelsPresent = module => ModelsPresentFor(services.GetRequiredService<Library.ModelLibrary>(), module),
            // A track on a camera some live filter with the module's condition kinds covers is alert work.
            RulesOn = (camera, module) => RulesOnFor(services.GetRequiredService<ModuleRegistry>(), services.GetRequiredService<FilterCache>().Current(), camera, module,
                services.GetRequiredService<TimeProvider>().GetUtcNow()),
            // A module whose answers have their own rule of when a track is settled (faces) decides whether its second pass is queued.
            ModuleSettles = (module, objectId) => services.GetRequiredService<IReadOnlyList<Tier2.ITier2Results>>()
                .FirstOrDefault(results => results.ModuleId == module)?.Settles(objectId),
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.Tier2Enqueuer>());
        // The scene jobs of every module whose manifest declares scenes: a review item's start (ours or the camera's), a
        // confirmed track, a server-motion episode's end, a changed picture at a tick, and the interval floor.
        builder.Services.AddSingleton(_ => new Tier2.SceneJobOrigins());
        builder.Services.AddSingleton(services =>
        {
            var scheduler = new Tier2.SceneScheduler(
                services.GetRequiredService<ModuleRegistry>().All,
                services.GetRequiredService<Tier2.Tier2JobStore>(),
                services.GetRequiredService<SettingsStore>(),
                services.GetRequiredService<Tier2.SceneJobOrigins>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>())
            {
                ModuleAvailable = module => !services.GetRequiredService<ModuleRegistry>().IsFailed(module)
                    && ModulesApi.Available(services.GetRequiredService<Library.ModelLibrary>(), module),
                ModelsPresent = module => ModelsPresentFor(services.GetRequiredService<Library.ModelLibrary>(), module),
                Cameras = () => [.. services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)],
                CameraLive = camera => CameraLiveFor(services, camera),
                Picture = (camera, cancellation) => services.GetRequiredService<IAiHost>().PictureAsync(camera, cancellation),
                Bus = services.GetRequiredService<IEventBus>(),
                // The camera's newest scene bounds a re-index's walk, after a restart too.
                NewestScene = (module, camera) => services.GetRequiredService<IReadOnlyList<AppearanceIngest>>()
                    .FirstOrDefault(each => each.ModuleId == module)?.Scenes?.NewestStart(camera),
            };
            ObjectStore objects = services.GetRequiredService<ObjectStore>();
            objects.ItemStarted = scheduler.ItemStarted;
            objects.Logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.AiCategory);
            return scheduler;
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.SceneScheduler>());
        builder.Services.AddSingleton(services => new Tier2.StreamOffsetRecorder(new StreamOffsetStore(services.GetRequiredService<ControlDatabase>()), services.GetRequiredService<TimeProvider>()));
        // The sub-to-main offset is measured on every camera a tier-2 module is on for (the reads its jobs make on the main stream are what it aligns).
        builder.Services.AddSingleton(services => new Tier2.StreamOffsetSweep(
            services.GetRequiredService<Tier2.StreamOffsetRecorder>(),
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            Cameras = () => [.. services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)
                .Where(camera => services.GetRequiredService<ModuleRegistry>().All
                    .Any(module => module.Tier2 is not null && !module.ComingLater && ModuleOnFor(services, camera, module.Id)))],
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.StreamOffsetSweep>());
        // The re-index runs; their jobs go through the dispatcher with the run's audited wide grant.
        builder.Services.AddSingleton(services => new Tier2.ReindexJobs(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<LogDatabase>(),
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<Tier2.ReadGrants>(),
            services.GetRequiredService<ModuleRegistry>().All,
            services.GetRequiredService<TimeProvider>())
        {
            ModuleOn = (camera, module) => ModuleOnFor(services, camera, module),
            UserName = user => services.GetRequiredService<AccountStore>().FindUser(user)?.Name,
            // A module's reads are the rows of its results' kind; a module with scenes has its interval moments walked
            // again (each answer replaces its slot's older interval scenes), and its scenes of an older model counted.
            KindOf = module => services.GetRequiredService<IReadOnlyList<Tier2.ITier2Results>>()
                .FirstOrDefault(results => results.ModuleId == module)?.ReadKind,
            Walk = services.GetRequiredService<Tier2.SceneScheduler>().Walk,
            SceneVersions = module => services.GetRequiredService<IReadOnlyList<AppearanceIngest>>()
                .FirstOrDefault(each => each.ModuleId == module)?.Scenes?.Versions() ?? [],
            // Its scenes no walk makes again (events', motion's, picture changes') are read again at their own moments.
            Rescenes = (module, camera, from, to) => services.GetRequiredService<IReadOnlyList<AppearanceIngest>>()
                .FirstOrDefault(each => each.ModuleId == module)?.Scenes?.NotIntervalIn(camera, from, to) ?? [],
            // A module's hours are stale against the set its model choice uses now, not its newest read: right after a switch, all of them.
            Chosen = module => ChosenSetOf(services, module),
        });
        // The catch-up: every module whose manifest declares it, on the model its search reads with.
        builder.Services.AddSingleton(services => new Tier2.CatchUpStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new Tier2.CatchUpSweep(
            [.. services.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2 is { CatchUp: true }).Select(module => CatchUpSourceFor(services, module))],
            services.GetRequiredService<Tier2.CatchUpStore>(),
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            Cameras = () => [.. services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)],
            ModuleOn = (camera, module) => ModuleOnFor(services, camera, module),
            ModelsPresent = module => ModelsPresentFor(services.GetRequiredService<Library.ModelLibrary>(), module),
            LiveMoment = services.GetRequiredService<Tier2.SceneScheduler>().LiveMoment,
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.CatchUpSweep>());

        // The second look at frames the detector had no time for (detection.recheck_skipped): off unless a camera asks for it.
        builder.Services.AddSingleton(services => new Tier2.RecheckStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new Tier2.RecheckResults(
            services.GetRequiredService<Tier2.RecheckStore>(),
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<LogDatabase>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<BestFrameStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            CatchUp = services.GetRequiredService<Tier2.CatchUpSweep>(),
            Active = () => services.GetRequiredService<Tier2.RecheckSweep>().Cameras?.Invoke().Count > 0,
        });
        builder.Services.AddSingleton(services => new Tier2.RecheckSweep(
            services.GetRequiredService<Tier2.RecheckStore>(),
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>())
        {
            Cameras = () => [.. services.GetRequiredService<CameraStore>().List().Select(camera => camera.Id)
                .Where(camera => RecheckOnFor(services, camera))],
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.RecheckSweep>());
        builder.Services.AddSingleton(services => new Tier2.Tier2Dispatcher(
            services.GetRequiredService<Tier2.Tier2JobStore>(),
            services.GetRequiredService<IAiHost>() as ITier2Runner ?? new Tier2.NoTier2Runner(),
            services.GetRequiredService<Tier2.ReadGrants>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<Tier2.Tier2Dispatcher>>(),
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<Tier2.StreamOffsetRecorder>(),
            services.GetRequiredService<AnalysisSupervisorMarker>())
        {
            ModuleOn = (camera, module) => ModuleOnFor(services, camera, module),
            CameraKnown = camera => services.GetRequiredService<CameraStore>().Find(camera) is not null,
            ModuleSettings = (camera, module) => services.GetRequiredService<ModuleRegistry>().Find(module) is { } manifest
                ? Domain.Modules.ModuleSettingValues.For(manifest, services.GetRequiredService<SettingsStore>().Resolve(camera).Settings)
                : new Dictionary<string, string>(StringComparer.Ordinal),
            Results = services.GetRequiredService<IReadOnlyList<Tier2.ITier2Results>>(),
            Measures = [.. services.GetRequiredService<IReadOnlyList<Faces.FaceCoverageRuns>>()],
            Reindex = services.GetRequiredService<Tier2.ReindexJobs>(),
            CatchUp = services.GetRequiredService<Tier2.CatchUpSweep>(),
            Recheck = services.GetRequiredService<Tier2.RecheckResults>(),
            RecheckCamera = camera => services.GetRequiredService<AnalysisConfigurationPusher>().CameraOf(camera),
            RecheckAway = job => services.GetRequiredService<Tier2.RecheckStore>().Away(job),
            RecheckOn = camera => RecheckOnFor(services, camera),
            SubFallback = module => services.GetRequiredService<ModuleRegistry>().Find(module)?.Tier2?.SubFallback == true,
            Figures = (module, figures) => services.GetRequiredService<AiLoad.ModuleFigureIntake>().Take(module, figures),
            Objects = id => services.GetRequiredService<ObjectStore>().Find(id),
            Masks = camera => services.GetRequiredService<PrivacyMasks>().Set(camera),
            StaticPlaces = (camera, module) => services.GetRequiredService<ModuleRegistry>().Find(module)?.Tier2?.StaticPlaces == true
                ? services.GetRequiredService<StaticPlaceStore>().Learned(module, camera)
                : [],
            IgnoredHits = (camera, module, ids) => services.GetRequiredService<StaticPlaceStore>().Seen(module, camera, ids,
                services.GetRequiredService<TimeProvider>().GetUtcNow()),
            SubSize = camera => services.GetRequiredService<MediaLink>().LastStatus?.Streams
                .FirstOrDefault(stream => stream.CameraId == camera && stream.Role == Bullseye.Contracts.Media.StreamRole.Sub) is { Width: > 0, Height: > 0 } sub
                    ? (sub.Width, sub.Height)
                    : null,
        });
        AddOnLogs(builder.Services, services => services.GetRequiredService<Tier2.Tier2Dispatcher>());

        // Search: it only reads. The footage state of a result is asked of the media core once per camera in 30 s.
        builder.Services.AddSingleton(services => new EventSearchStore(services.GetRequiredService<LogDatabase>()));
        builder.Services.AddSingleton(services => new FootageExtents(services.GetRequiredService<IMediaCore>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new SearchMeasurements(services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton(services => new EventSearch(
            services.GetRequiredService<EventSearchStore>(),
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<FootageExtents>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<SearchMeasurements>()));
        builder.Services.AddSingleton(services => new EventBus(services.GetRequiredService<ILoggerFactory>(), services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton<IEventBus>(services => services.GetRequiredService<EventBus>());
        builder.Services.AddSingleton(services => new OpenEvents(
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));

        // Home and Away: the stored schedule and switch, and the clock that keeps the active mode, logs each change and
        // stamps each new event with it.
        builder.Services.AddSingleton(services => new ModeStore(services.GetRequiredService<ControlDatabase>()));
        builder.Services.AddSingleton(services =>
        {
            var tokens = new Tokens.AccessTokens(
                services.GetRequiredService<ControlDatabase>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory));

            // Joined where the tokens are made, so no one can listen for their end and miss those that go with their admin.
            services.GetRequiredService<AccountStore>().TokensRevoked += tokens.RaiseEnded;
            return tokens;
        });
        builder.Services.AddSingleton(services =>
        {
            var modules = new Modules.Added.AddedModuleStore(
                services.GetRequiredService<ControlDatabase>(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<IAuditLog>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory));
            services.GetRequiredService<AccountStore>().ModuleKeysEnded += modules.KeysEnded;

            // A camera that is added or deleted leaves the modules' lists in the camera store's own transaction.
            services.GetRequiredService<CameraStore>().Changed += modules.Tell;
            return modules;
        });
        builder.Services.AddSingleton(services =>
        {
            // One that failed to load is a built-in module too: no added one takes its id.
            ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
            return new Modules.Added.AddedModules(
                services.GetRequiredService<Modules.Added.AddedModuleStore>(),
                registry.All.Select(module => module.Id).Concat(registry.Failed.Select(module => module.Id)).ToHashSet(StringComparer.Ordinal),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory));
        });
        builder.Services.AddSingleton<Modules.Added.ModulePresence>();
        builder.Services.AddSingleton<Modules.Added.ModuleStates>();
        builder.Services.AddSingleton<Modules.Added.ModuleChannel>();
        builder.Services.AddKeyedSingleton(Modules.Added.ModuleChannel.PingKey, Modules.Added.ModuleChannel.Ping);
        builder.Services.AddSingleton(services => new Tokens.RefusedRights(services.GetRequiredService<Tokens.AccessTokens>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new Api.TokenGuard(services.GetRequiredService<TimeProvider>()));

        // A key file of its own, made for the first program: a cursor is sealed with every message, and the cameras' key is not worn by that.
        builder.Services.AddSingleton(services => Integration.EventCursors.Load(
            Path.Combine(options.Keys, Integration.EventCursors.KeyFileName),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(Integration.StreamPing.Default);
        builder.Services.AddSingleton(services => Integration.ProgramLimits.Follow(services.GetRequiredService<SettingsStore>()));
        builder.Services.AddSingleton<Integration.TokenBudget>();
        builder.Services.AddSingleton<Integration.ProgramStreams>();
        builder.Services.AddSingleton<Integration.IntegrationStream>();
        builder.Services.AddSingleton<Integration.ProgramPictures>();
        builder.Services.AddSingleton<Integration.ProgramReads>();

        // Who or what a module recognised, for programs. Which module that is, is found by what it declares and never by its id. The code that reads
        // a face's name is the faces' own, though, and is named here, where the host is put together: the API itself knows neither. A module of
        // read text that declares no feature has no rule for who is told, and registers nothing.
        builder.Services.AddSingleton(services =>
        {
            ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
            return new Integration.EventSubjects([.. registry.All.SelectMany(module =>
                (module.Tier2?.Kind == FaceSightingStore.Kind ? new Faces.FaceSubjects(module, services.GetRequiredService<IdentityStore>())
                    : module is { Tier2: { Text: true, Event: not null }, UserAccess: { } access } ? new Tier2.ReadSubjects(module, access.ToFeature())
                    : (Integration.IEventSubjects?)null) is { } subjects
                    ? new[] { new Integration.RegisteredSubjects(subjects, () => ModuleGate.IsOn(services, registry, module)) }
                    : [])]);
        });
        builder.Services.AddSingleton(services => new HomeAway.ModeClock(
            services.GetRequiredService<ModeStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<IAuditLog>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<HomeAway.ModeClock>());

        // An object and a review item for each Profile M event that names an object class. Started with the logs' services.
        builder.Services.AddSingleton(services => new ObjectStore(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new ProfileMObjects(
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new OutageRecorder(
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        // Recording health: per-stream facts from the media link's status, and each camera's one problem as a system event.
        builder.Services.AddSingleton(services => new Bullseye.Control.Host.Health.StreamFactsTracker(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new Bullseye.Control.Host.Health.CameraHealthPass(
            services.GetRequiredService<Bullseye.Control.Host.Health.StreamFactsTracker>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        // The health alerts kept as system events, run with the log services.
        builder.Services.AddSingleton(services => new Bullseye.Control.Host.Health.AlertSourcesKnown(
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<CameraClockWatch>(),
            services.GetRequiredService<MailFailureAlerts>(),
            services.GetRequiredService<PtzRoundTrips>(),
            () => services.GetRequiredService<AnalysisConfigurationPusher>().Last,
            camera => services.GetRequiredService<CameraStore>().Find(camera) is not null));
        builder.Services.AddSingleton(services => new Bullseye.Control.Host.Health.HealthAlertEvents(
            services.GetRequiredService<HealthReport>(),
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<OpenEvents>(),
            () => services.GetRequiredService<AnalysisConfigurationPusher>().Last,
            services.GetRequiredService<Bullseye.Control.Host.Health.AlertSourcesKnown>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            new Bullseye.Control.Host.Health.ClockRateEntries(
                () => services.GetRequiredService<MediaLink>().Snapshot.Status?.Streams ?? (IReadOnlyList<Bullseye.Contracts.Media.StreamStatus>)[],
                camera => services.GetRequiredService<CameraStore>().Find(camera)?.Name,
                services.GetRequiredService<EventStore>(),
                services.GetRequiredService<OpenEvents>(),
                services.GetRequiredService<TimeProvider>())));
        builder.Services.AddSingleton(services => new SystemEventWatch(
            services.GetRequiredService<MediaLink>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<OutageRecorder>(),
            services.GetRequiredService<Bullseye.Control.Host.Health.CameraHealthPass>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new Bullseye.Control.Host.Health.RecordingGapsWatch(
            services.GetRequiredService<IMediaCore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services =>
        {
            SettingsStore settings = services.GetRequiredService<SettingsStore>();
            return new Tokens.TokenExpiryWatch(
                services.GetRequiredService<Tokens.AccessTokens>(),
                services.GetRequiredService<OpenEvents>(),
                () => settings.ResolveGlobal().Settings.TimeZone,
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>());
        });
        // The UI text catalogs: the shipped layer only; a language pack or an admin override is one more ICatalogLayer.
        builder.Services.AddSingleton<ICatalogLayer>(_ => ShippedCatalogs.Builtin());
        builder.Services.AddSingleton(services => new CatalogChain(services.GetServices<ICatalogLayer>()));
        builder.Services.AddSingleton<ILocalizer, MessageFormatLocalizer>();
        builder.Services.AddSingleton(services => new CatalogResponses(services.GetRequiredService<CatalogChain>()));
        // Camera events by PullPoint. Events are dated by the offsets the camera clock watch measures; a camera whose offset is
        // not known yet has its events dated by their arrival, and their data says so.
        builder.Services.AddSingleton(TopicMaps.Builtin());
        builder.Services.AddSingleton(new CameraEventOptions());
        builder.Services.AddSingleton(services => new CameraEventPaths(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<ICameraClockOffsets>(services => new CameraClockOffsets(services.GetRequiredService<CameraClockWatch>()));
        builder.Services.AddSingleton(services => new OnvifCameraEvents(
            services.GetRequiredService<OnvifConnector>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton<CameraEventsConnect>(services => services.GetRequiredService<OnvifCameraEvents>().OpenAsync);

        // Basic Notification for a camera with no PullPoint: cameras post to the plain-HTTP port, which takes them when the box is
        // reached directly. Behind a proxy the plain port serves the proxy alone, so there is none.
        builder.Services.AddSingleton(_ => new BasicNotificationSubscriptions(
            () => options.Listen && !options.ProxyMode ? options.HttpPort : null,
            BasicNotificationSubscriptions.FindRouteAsync,
            behindProxy: options.ProxyMode));
        builder.Services.AddSingleton(services => new CameraEventWatch(
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<OpenEvents>(),
            services.GetRequiredService<CameraEventsConnect>(),
            services.GetRequiredService<TopicMap>(),
            services.GetRequiredService<ICameraClockOffsets>(),
            services.GetRequiredService<CameraEventPaths>(),
            services.GetRequiredService<CameraEventOptions>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Meter>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<SeenKindStore>(),
            services.GetRequiredService<BasicNotificationSubscriptions>()));
        builder.Services.AddSingleton(services => new EventJournalMark(
            services.GetRequiredService<ControlDatabase>(),
            services.GetRequiredService<LogDatabase>(),
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton(services => new EventLogPurge(
            services.GetRequiredService<EventStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<CameraStore>(),
            services.GetService<CameraAlarmsState>(),
            camera => EventLogPurge.OldestIn(services.GetService<MediaLink>()?.LastStatus, camera)));
        builder.Services.AddSingleton(services => new AuditLog(
            services.GetRequiredService<AuditStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Meter>()));
        builder.Services.AddSingleton<IAuditLog>(services => services.GetRequiredService<AuditLog>());

        // The notification core. The channels (e-mail, push) register themselves as INotificationChannel; the
        // dispatcher is started with the logs' services, after the audit writer and before the system event watch.
        builder.Services.AddSingleton(services => new NotificationStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new LiveViewStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new PushSubscriptionStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        // The delivery pipeline: the built-in steps and every module's declared ones (IModuleDeliveryPolicy services).
        builder.Services.AddSingleton(services => new DeliveryPipeline(
            services.GetServices<IModuleDeliveryPolicy>(),
            services.GetRequiredService<ModuleRegistry>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(services => new DeliverySettingsStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new UserPreferencesStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<SubscriptionTestGate>();
        // PR 458 review: who reads a module's lists beyond its feature; the faces module decides it in FaceReaders (its feature and the camera).
        builder.Services.AddSingleton(services => new Modules.ListReaders([.. services.GetRequiredService<ModuleRegistry>().All
            .Where(module => module.Tier2?.Kind == FaceSightingStore.Kind)
            .Select(module => new Faces.FaceReaders(module, services.GetRequiredService<ObjectStore>(), services.GetRequiredService<CameraStore>(),
                services.GetRequiredService<IdentityStore>(), services.GetRequiredService<FaceSampleStore>(), services.GetRequiredService<FaceSightingStore>()))]));
        builder.Services.AddSingleton(services => new NotificationDispatcher(
            services.GetRequiredService<IEventBus>(),
            services.GetRequiredService<NotificationStore>(),
            services.GetRequiredService<AccountStore>(),
            services.GetRequiredService<CameraStore>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<EventStore>(),
            services.GetServices<INotificationChannel>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetRequiredService<Meter>(),
            services.GetRequiredService<IStillReadiness>(),
            services.GetRequiredService<AlertRuleStore>(),
            services.GetRequiredService<AlertMatchStore>(),
            services.GetRequiredService<RuleMuteStore>(),
            services.GetService<NotificationPathChoice>()?.Path ?? NotificationPaths.Live,
            services.GetRequiredService<SubscriptionStore>(),
            services.GetRequiredService<NoticeLogStore>(),
            services.GetRequiredService<FilterStore>(),
            services.GetRequiredService<ZoneStore>(),
            services.GetRequiredService<ObjectStore>(),
            services.GetRequiredService<FilterPaths>(),
            services.GetRequiredService<FilterCache>(),
            services.GetRequiredService<EventRules>(),
            services.GetRequiredService<DeliverySettingsStore>(),
            services.GetRequiredService<DeliveryPipeline>(),
            // Asked anew each time: a module may be switched off between two events.
            module => ModuleFilters.On(services)(module))
        {
            // A read on a module's list, told through the filters with its list_match, held by the list's own cooldown.
            Lists = services.GetRequiredService<ListStore>(),
            Identities = services.GetRequiredService<IdentityStore>(),
            Cooldowns = services.GetRequiredService<ListCooldowns>(),
            Registry = services.GetRequiredService<ModuleRegistry>(),
            ListReaders = services.GetRequiredService<Modules.ListReaders>(),
            Vectors = FilterVectors.From(services),
        });
        AddOnLogs(builder.Services, services => ActivatorUtilities.CreateInstance<LogServices>(services));

        // The network page. One named client for the connectivity check: 15 s to connect, 60 s a request, no redirect, no cookie.
        builder.Services.AddHttpClient(ConnectivityCheck.ClientName, client => client.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), AllowAutoRedirect = false, UseCookies = false })
            .RemoveAllLoggers();

        // The version check and the updater's shared folder. One named client, "github": no cookie, no
        // credentials, 15 s to connect, 30 s a request. It sends a plain User-Agent with the version and nothing else.
        builder.Services.AddHttpClient(Updates.UpdateCheck.ClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.Clear();
            })
            .ConfigurePrimaryHttpMessageHandler(Updates.UpdateCheck.CreateHandler)
            .RemoveAllLoggers();
        builder.Services.AddSingleton(services => Updates.UpdateCheck.Create(services, ProductVersion.Current));
        builder.Services.AddHostedService<Updates.UpdateCheckSchedule>();
        builder.Services.AddSingleton(services =>
        {
            var link = new Updates.UpdaterLink(options.UpdatesDirectory, services.GetRequiredService<TimeProvider>());
            link.RemoveLeftovers();
            return link;
        });

        // Automatic updates, off unless an admin turns on updates.auto; in its window it writes the same request as Update now.
        builder.Services.AddSingleton(Updates.AutoUpdate.Create);
        builder.Services.AddHostedService(services => services.GetRequiredService<Updates.AutoUpdate>());

        // The mail server, its sender and the e-mail channel. The mail check connects only after the host and the addresses
        // it resolves to are judged by MailTargets (the host is an admin's choice). A test swaps MailTargets, IMailSender or the channel.
        builder.Services.AddSingleton(services => new MailServerStore(services.GetRequiredService<ControlDatabase>(), services.GetRequiredService<TimeProvider>(), MailKey(options)));
        builder.Services.AddSingleton(_ => new MailTargets());
        builder.Services.AddSingleton<MailFailureAlerts>();
        builder.Services.AddSingleton<IMailSender>(services => new SmtpMailSender(
            services.GetRequiredService<MailServerStore>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            services.GetRequiredService<MailTargets>()));
        builder.Services.AddSingleton<INotificationChannel>(services => new MailChannel(
            services.GetRequiredService<IMailSender>(),
            services.GetRequiredService<SettingsStore>(),
            services.GetRequiredService<MailFailureAlerts>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory)));
        builder.Services.AddSingleton(services =>
        {
            MailServerStore mail = services.GetRequiredService<MailServerStore>();
            MailTargets targets = services.GetRequiredService<MailTargets>();
            return new ConnectivityCheck(
                services.GetRequiredService<IHttpClientFactory>(),
                services.GetRequiredService<TimeProvider>(),
                () => mail.Read() is { } settings ? new MailEndpoint(settings.Host, settings.Port) : null,
                async (host, port, cancellation) =>
                {
                    using Socket socket = await targets.ConnectAsync(host, port, cancellation).ConfigureAwait(false);
                });
        });

        // Browser push. The box's VAPID key is made once (push-vapid.key) and kept. One named client, "push": 5 s to connect,
        // 10 s in all, no redirect, no cookie, so a hung push service cannot stall the notifications behind it.
        builder.Services.AddSingleton(services => new VapidSigner(VapidKey(options), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddHttpClient(WebPushSender.ClientName, client => client.Timeout = WebPushSender.Limit)
            .ConfigurePrimaryHttpMessageHandler(WebPushSender.CreateHandler)
            .RemoveAllLoggers();
        builder.Services.AddSingleton(new PushHosts(PushEndpoints.ExtraHostsFromEnvironment()));
        builder.Services.AddSingleton(services => new PushContact(() => WebPushSender.ContactOf(
            services.GetRequiredService<AccountStore>().ListUsers().FirstOrDefault(user => user.Role == Bullseye.Control.Domain.Access.Role.Admin && !string.IsNullOrEmpty(user.Email))?.Email,
            services.GetRequiredService<MailServerStore>().Read()?.FromAddress)));
        builder.Services.AddSingleton<IPushSender>(services => new WebPushSender(
            services.GetRequiredService<IHttpClientFactory>(),
            services.GetRequiredService<VapidSigner>(),
            () => services.GetRequiredService<PushContact>().Current,
            services.GetRequiredService<PushHosts>().Extra,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));
        builder.Services.AddSingleton<INotificationChannel>(services => new PushChannel(
            services.GetRequiredService<PushSubscriptionStore>(),
            services.GetRequiredService<IPushSender>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>()));

        builder.Services.AddProblemDetails(problems => problems.CustomizeProblemDetails = context =>
        {
            // What the framework writes itself (a 500, an empty 404) gets a type of ours too.
            ProblemDetails problem = context.ProblemDetails;
            if (problem.Type?.StartsWith("urn:bullseye:problem:", StringComparison.Ordinal) != true)
            {
                problem.Type = problem.Status switch
                {
                    >= 500 => Problems.Internal,
                    404 => Problems.NotFound,
                    _ => problem.Type,
                };
            }
        });
        builder.Services.AddExceptionHandler<RequestFailureHandler>();
        builder.Services.AddOpenApi("v1", DescribeApi);
        builder.Services.AddOpenApi(Integration.IntegrationApi.DocumentName, openApi =>
        {
            DescribeApi(openApi);
            Integration.IntegrationDocument.Describe(openApi);
        });
        builder.Services.AddOpenApi(Modules.Added.ModuleAddresses.DocumentName, openApi =>
        {
            DescribeApi(openApi);
            Integration.IntegrationDocument.DescribePreview(openApi);
        });
        builder.Services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
            json.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
            json.SerializerOptions.Converters.Add(new UtcMillisecondsConverter());
        });
        ListenSetup.Configure(builder, options);
        configure?.Invoke(builder);
        StopTimes.AddTo(builder.Services);

        WebApplication app = builder.Build();
        try
        {
            app.Services.GetRequiredService<StopTimes>().ListenFirst(app.Lifetime);
            Prepare(app, options);
        }
        catch
        {
            // Let go of the database's lock and the rest before the failure goes on.
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }

        app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => true });
        app.UseStatusCodePages();

        // First, so that the answers ListenSetup writes itself carry them too. The base path is not
        // stripped yet here, so an API path under it is looked for below it.
        app.Use((context, next) =>
        {
            SecurityHeaders.Add(context, options);
            PathString path = context.Request.Path;
            if (options.BasePath.Length > 0 && path.StartsWithSegments(options.BasePath, StringComparison.Ordinal, out PathString below))
            {
                path = below;
            }

            if (path.StartsWithSegments("/api"))
            {
                context.Response.Headers.CacheControl = "no-store";
            }

            return next(context);
        });

        // Forwarded headers, the Host allow-list, the base path and the redirect to HTTPS: before
        // anything below reads the scheme, the host, the path or the client's address.
        ListenSetup.Use(app, options);
        app.UseWebSockets();
        app.UseSessions();
        app.UsePasswordChangeGate();
        if (Directory.Exists(options.WebRoot))
        {
            var files = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath(options.WebRoot));
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            // The web app manifest is not a type the server knows; without this it is a 404.
            var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            types.Mappings[".webmanifest"] = "application/manifest+json";
            // Talk's AI noise removal: the model, and ONNX Runtime's WebAssembly, which a browser
            // compiles as it downloads only when it comes as application/wasm.
            types.Mappings[".onnx"] = "application/octet-stream";
            types.Mappings[".wasm"] = "application/wasm";
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = files,
                ContentTypeProvider = types,
                OnPrepareResponse = context =>
                {
                    // A new service worker, and a new page after a deploy, must be found at once: the
                    // browser asks again every time. The page names the bundles, so a page kept from
                    // before keeps the old app; a phone's Home Screen app would keep it for hours.
                    // The routes are the hash, so the page is only ever reached as / or by its name.
                    if (string.Equals(context.File.Name, "sw.js", StringComparison.Ordinal)
                        || string.Equals(context.File.Name, "index.html", StringComparison.Ordinal))
                    {
                        context.Context.Response.Headers.CacheControl = "no-cache";
                    }
                    // Vite names every file it writes under assets/ by its content hash, so a file there never changes.
                    else if (context.Context.Request.Path.StartsWithSegments("/assets", StringComparison.Ordinal))
                    {
                        context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                    }
                },
            });
        }

        app.UseRouting();
        app.UseTokens();
        app.UseSessionGate();
        app.UseModuleGate();
        if (options.ExposeOpenApi)
        {
            // The whole route map, admin and share routes included: for an admin only, refused and audited like any route.
            if (app.MapOpenApi("openapi/{documentName}.json") is not RouteHandlerBuilder document)
            {
                throw new InvalidOperationException("The OpenAPI document is no longer a route handler: its access filter would not run.");
            }

            document.RequireAccess(AccessAction.ChangeSystemSettings);
        }

        RouteGroupBuilder api = app.MapApi();
        SessionApi.Map(api);
        UsersApi.Map(api);
        InvitesApi.Map(api);
        DeviceApi.Map(api);
        HealthApi.Map(api);
        DeletedCamerasApi.Map(api);
        MediaApi.Map(api);
        DiscoveryApi.Map(api);
        AdoptionApi.Map(api);
        StreamTuneApi.Map(api);
        AudioEncoderApi.Map(api);
        PtzApi.Map(api);
        Autotrack.AutotrackApi.Map(api);
        SettingsApi.Map(api);
        PrivacyPresetsApi.Map(api);
        VideoApi.Map(api);
        Talk.TalkApi.Map(api);
        FootageSearchApi.Map(api);
        ZonesApi.Map(api);
        AlertRulesApi.Map(api);
        FiltersApi.Map(api);
        SubscriptionNoticesApi.Map(api);
        FeedApi.Map(api);
        IntelligenceApi.Map(api);
        ModelsApi.Map(api);
        SystemMetricsApi.Map(api);
        AiLoad.AiLoadApi.Map(api);
        StreamStatsApi.Map(api);
        EventsApi.Map(api);
        ExplainEventApi.Map(api);
        CameraEventsApi.Map(api);
        CameraHealthApi.Map(api);
        CameraNotifyApi.Map(api);
        LogsApi.Map(api);
        NotificationsApi.Map(api);
        MailApi.Map(api);
        PushApi.Map(api);
        DeliveryApi.Map(api);
        PreferencesApi.Map(api);
        NetworkApi.Map(api);
        SearchApi.Map(api);
        CasesApi.Map(api);
        ObjectsApi.Map(api);
        SharedApi.Map(api);
        ClipApi.Map(api);
        TimeApi.Map(api);
        UpdatesApi.Map(api);
        ModesApi.Map(api);
        AccessTokensApi.Map(api);
        ModulesApi.Map(api);
        ModuleListsApi.Map(api, app.Services.GetRequiredService<ModuleRegistry>());
        Faces.FacesApi.Map(api, app.Services.GetRequiredService<ModuleRegistry>());
        Tier2.Tier2Api.Map(api);
        Tier2.StaticPlacesApi.Map(api, app.Services.GetRequiredService<ModuleRegistry>());
        Tier2.ReindexApi.Map(api);
        Faces.FaceCoverageApi.Map(api, app.Services.GetRequiredService<ModuleRegistry>());
        Faces.BodyMatchingApi.Map(api, app.Services.GetRequiredService<ModuleRegistry>());
        SmartSearchApi.Map(api, app.Services);
        ReplayApi.Map(api);
        I18nApi.Map(api);
        Integration.IntegrationApi.Map(app);
        Modules.Added.ModuleAddresses.Map(app);

        // Whatever under api/ matches no route is a problem in JSON, never the web app's page;
        // also a path with a dot in it, and a version that does not exist.
        app.MapFallback("api/{**rest}", () => Problems.Missing("The API route"))
            .WithMetadata(new Access.FallbackMetadata())
            .ExcludeFromDescription();
        return app;
    }

    /// <summary>What every OpenAPI document of this host is written with, the app's and the programs'.</summary>
    private static void DescribeApi(Microsoft.AspNetCore.OpenApi.OpenApiOptions openApi)
    {
        openApi.AddDocumentTransformer((document, _, _) =>
        {
            // The same document whatever address it was asked at, so the checked-in copy is stable.
            document.Info.Title = "Bullseye API";
            document.Info.Version = "v1";
            document.Servers = [];
            return Task.CompletedTask;
        });
        openApi.AddSchemaTransformer((schema, context, _) =>
        {
            // Times are written by UtcMillisecondsConverter, which the generator cannot see into: still ISO 8601 strings.
            Type type = context.JsonTypeInfo.Type;
            if (type == typeof(DateTimeOffset) || type == typeof(DateTimeOffset?))
            {
                schema.Type = type == typeof(DateTimeOffset) ? Microsoft.OpenApi.JsonSchemaType.String : Microsoft.OpenApi.JsonSchemaType.String | Microsoft.OpenApi.JsonSchemaType.Null;
                schema.Format = "date-time";
            }

            return Task.CompletedTask;
        });
        openApi.AddOperationTransformer(async (operation, context, cancellation) =>
        {
            if (context.Description.ActionDescriptor.EndpointMetadata.OfType<JsonBody.BodyMetadata>().FirstOrDefault() is { } body)
            {
                operation.RequestBody = new Microsoft.OpenApi.OpenApiRequestBody
                {
                    Required = body.Required,
                    Content = new Dictionary<string, Microsoft.OpenApi.OpenApiMediaType>
                    {
                        ["application/json"] = new() { Schema = await context.GetOrCreateSchemaAsync(body.Type, null, cancellation).ConfigureAwait(false) },
                    },
                };
            }

            // The old alert rules and feed views routes answer for one release, marked deprecated.
            if (context.Description.ActionDescriptor.EndpointMetadata.OfType<Deprecation.Metadata>().Any())
            {
                operation.Deprecated = true;
            }

            // A request header a route reads itself (the PTZ client of round 2), documented as an optional parameter.
            foreach (OptionalHeaderMetadata header in context.Description.ActionDescriptor.EndpointMetadata.OfType<OptionalHeaderMetadata>())
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(new Microsoft.OpenApi.OpenApiParameter
                {
                    Name = header.Name,
                    In = Microsoft.OpenApi.ParameterLocation.Header,
                    Required = false,
                    Description = header.Description,
                    Schema = new Microsoft.OpenApi.OpenApiSchema { Type = Microsoft.OpenApi.JsonSchemaType.String },
                });
            }
        });
    }

    /// <summary>
    /// A hosted service built on <c>logs.sqlite</c>: made and started only while the logs database is in use (<see cref="NeedsLogs{TService}"/>),
    /// so a refused one (architecture review, 2026-12-02) leaves the host up and the file untouched.
    /// </summary>
    private static void AddOnLogs<TService>(IServiceCollection services, Func<IServiceProvider, TService> make)
        where TService : class, IHostedService =>
        services.AddHostedService(provider => OnLogs(provider, () => make(provider)));

    /// <summary>The same for a hosted service registered behind a condition (one module's): its place, made only while the logs are in use.</summary>
    private static NeedsLogs<TService> OnLogs<TService>(IServiceProvider services, Func<TService> make)
        where TService : class, IHostedService =>
        new(services.GetRequiredService<LogDatabase>(), make);

    /// <summary>The start-up work that must succeed before anything listens.</summary>
    private static void Prepare(WebApplication app, ControlOptions options)
    {
        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory);
        string mediaCore = options.MediaCoreAddress.GetLeftPart(UriPartial.Authority);
        string productVersion = ProductVersion.Current.ToString();
        ControlLog.Starting(logger, productVersion, options.DataDirectory, options.Keys, mediaCore);
        try
        {
            CreateOwnerOnly(options.DataDirectory);
            app.Services.GetRequiredService<ControlDatabase>();

            // The modules, read and checked now: a manifest that does not pass is logged at start, its module off and failed.
            app.Services.GetRequiredService<ModuleRegistry>();

            // The event journal against its mark, before anything can write an event: a copy put back takes another name now.
            app.Services.GetRequiredService<EventJournalMark>().Settle();

            // The logs database and the events left open by the last run, now: a lock held by another process stops the start.
            app.Services.GetRequiredService<OpenEvents>();
            app.Services.GetRequiredService<SecretBox>();
            WarnWhenOpen(logger, options.Keys);
            WarnWhenOpen(logger, Path.Combine(options.Keys, CameraKeyFileName));

            // Loads or makes the shared identity now, so a key directory it cannot be kept in stops the start.
            app.Services.GetRequiredService<IMediaCore>();
            WarnWhenOpen(logger, Path.Combine(options.Keys, GrpcMediaCore.IdentityFileName));

            // The media ticket key, made or set aside now, so a key directory it cannot be kept in stops the start.
            app.Services.GetRequiredService<MediaTickets>();
            WarnWhenOpen(logger, Path.Combine(options.Keys, MediaTickets.FileName));

            // Built now, not at the first request: it hashes once and checks Unicode normalisation.
            AccountStore accounts = app.Services.GetRequiredService<AccountStore>();
            app.Services.GetRequiredService<SignInService>();

            // Listens from now on: a key that ends with its maker is told and logged, though no module was asked for yet.
            // And the list of them hears of each change before anyone else does.
            app.Services.GetRequiredService<Modules.Added.AddedModules>();

            // Existing Full and editor sets gain Talk, once, each with an audit note (queued until the writer starts).
            TalkAudit.GrantToExistingUsers(accounts, app.Services.GetRequiredService<IAuditLog>());

            // Then admins and editors gain Ptz, once, the same way: after Talk, whose grant matches stored sets exactly.
            PtzGrant.GrantToExistingUsers(accounts, app.Services.GetRequiredService<IAuditLog>());

            // The reviewed marks of users deleted while the log database was not told go now. A refused logs database is
            // not told either: its marks go at the first start that uses it.
            if (app.Services.GetRequiredService<LogDatabase>().Problem is null)
            {
                AlertMarkStore marks = app.Services.GetRequiredService<AlertMarkStore>();
                accounts.UserDeleted += marks.ForgetUser;
                marks.ForgetUsersExcept(accounts.ListUsers().Select(user => user.Id).ToHashSet(StringComparer.Ordinal));
            }
            MakeFirstAdmin(logger, accounts, options);
            ArmSetupCode(logger, accounts, app.Services.GetRequiredService<SetupCode>(), options);
            WriteUpdateToken(logger, app.Services.GetRequiredService<UpdateToken>(), options);
            DescribeListeners(logger, app, options);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException)
        {
            ControlLog.CannotStart(logger, error.Message);
            throw new ControlStartException(error.Message, error);
        }
    }

    /// <summary>
    /// Writes this start's update token for the update gate. One that cannot be written does not stop the start: the gate then gets no
    /// answer and an update fails safe, rolled back or never begun.
    /// </summary>
    private static void WriteUpdateToken(ILogger logger, UpdateToken token, ControlOptions options)
    {
        try
        {
            token.WriteTo(options.DataDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.UpdateTokenNotWritten(logger, UpdateToken.PathIn(options.DataDirectory), error.Message);
        }
    }

    /// <summary>Loads the HTTPS certificate now, so that a bad one stops the start, and says where the host listens.</summary>
    private static void DescribeListeners(ILogger logger, WebApplication app, ControlOptions options)
    {
        if (options.ProxyMode && options.Hostnames.Count == 0)
        {
            ControlLog.ProxyWithoutHostnames(logger);
        }

        foreach (string proxy in options.TrustedProxies)
        {
            if (ListenSetup.IsWide(proxy))
            {
                ControlLog.WideTrustedNetwork(logger, proxy);
            }
        }

        if (!options.Listen)
        {
            return;
        }

        if (options.ProxyMode)
        {
            string proxies = string.Join(", ", options.TrustedProxies);
            ControlLog.ListeningBehindProxy(logger, options.HttpPort, proxies, options.BasePath.Length > 0 ? options.BasePath : "(none)");
            return;
        }

        ServingCertificate serving = app.Services.GetRequiredService<ServingCertificate>();
        X509Certificate2 certificate = serving.Certificate;
        string thumbprint = certificate.Thumbprint;
        DateTime notAfter = certificate.NotAfter.ToUniversalTime();
        if (serving.Authority is { } authority)
        {
            if (serving.Notes.ReplacedForeign)
            {
                ControlLog.CertificateReissued(logger, authority.Subject);
            }

            if (serving.Notes.AuthorityReplaced)
            {
                ControlLog.LocalAuthorityReplaced(logger, authority.Subject);
            }

            DateTime authorityEnds = authority.NotAfter.ToUniversalTime();
            string fingerprint = LocalAuthority.Fingerprint(authority);
            ControlLog.LocalAuthorityInUse(logger, authority.Subject, LocalAuthority.FileName, authorityEnds, fingerprint);
            if (authorityEnds - app.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime < LocalAuthority.WarnWithin)
            {
                ControlLog.LocalAuthorityEndsSoon(logger, authority.Subject, authorityEnds);
            }
        }

        foreach (string leftOut in serving.Notes.LeftOut)
        {
            ControlLog.CertificateNameLeftOut(logger, leftOut);
        }

        ControlLog.Certificate(logger, thumbprint, serving.Supplied ? "from BULLSEYE_TLS_CERT" : $"made by the server, {TlsSetup.FileName} in the key directory, issued by its local CA ({LocalAuthority.FileName})", notAfter);
        if (serving.Supplied && TlsSetup.NeedsRenewal(certificate, app.Services.GetRequiredService<TimeProvider>().GetUtcNow()))
        {
            ControlLog.CertificateEndsSoon(logger, thumbprint, notAfter);
        }

        if (options.PlainHttp)
        {
            ControlLog.ListeningWithPlainHttp(logger, options.HttpsPort, options.HttpPort, options.PublicHttpsPort);
        }
        else
        {
            ControlLog.ListeningDirect(logger, options.HttpsPort, options.HttpPort, options.PublicHttpsPort);
        }
    }

    /// <summary>
    /// A box still without an account gets this start's setup code, which the first-run screen asks for. A made code is printed
    /// here, once; a preset one (<see cref="SetupCode.Variable"/>) is not. Warning, so that a quieter log level still shows it.
    /// </summary>
    private static void ArmSetupCode(ILogger logger, AccountStore accounts, SetupCode code, ControlOptions options)
    {
        if (accounts.AnyUser())
        {
            code.Retire();
            return;
        }

        if (code.Arm(options.SetupCode) is { } shown)
        {
            ControlLog.SetupCodeMade(logger, shown);
        }
        else
        {
            ControlLog.SetupCodePreset(logger, SetupCode.Variable);
            if (code.PresetIsWeak)
            {
                ControlLog.SetupCodePresetWeak(logger, SetupCode.Variable, SetupCode.Length);
            }
        }
    }

    /// <summary>The first account from the environment, when there is none yet. A later start with other values changes nothing.</summary>
    private static void MakeFirstAdmin(ILogger logger, AccountStore accounts, ControlOptions options)
    {
        FirstAdminResult result = FirstAdminFromEnvironment.Apply(accounts, options.AdminUser, options.AdminPassword);
        switch (result.Outcome)
        {
            case FirstAdminOutcome.Created:
                ControlLog.FirstAdmin(logger, result.User!.Name, FromEnvironment);
                break;
            case FirstAdminOutcome.AccountExists:
                ControlLog.AdminPasswordStillSet(logger, FirstAdminFromEnvironment.PasswordVariable);
                break;
            case FirstAdminOutcome.Refused:
                // Going on would leave a box its operator believes claimed open to the first-run screen.
                foreach (string problem in result.Problems)
                {
                    ControlLog.FirstAdminRefused(logger, problem);
                }

                throw new ControlStartException(result.Problems);
            case FirstAdminOutcome.NotAsked:
            default:
                break;
        }
    }

    /// <summary>The box's VAPID key (a P-256 key, PKCS#8), made the first time and kept in the key directory.</summary>
    private static byte[] VapidKey(ControlOptions options)
    {
        string path = Path.Combine(options.Keys, VapidKeyFileName);
        KeyFile.CreateOnce(path, () =>
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return key.ExportPkcs8PrivateKey();
        });
        return File.ReadAllBytes(path);
    }

    private static SecretBox CameraKey(ControlOptions options)
    {
        byte[] key = KeyFile.LoadOrCreate(Path.Combine(options.Keys, CameraKeyFileName));
        try
        {
            return new SecretBox(key, SecretPurposes.CameraCredential);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Whether the library has a present model of every task the module's manifest names (its jobs need them on the AI host). An
    /// optional model (<see cref="Library.CatalogueModel.Optional"/>) does not count: it cannot do its task alone.
    /// </summary>
    internal static bool ModelsPresentFor(Library.ModelLibrary library, Domain.Modules.ModuleManifest module)
    {
        // Ready when every task has a model the module can use (2026-11-16): a set of a model choice counts only when complete, whichever is chosen.
        IReadOnlyList<Library.LibraryEntry> entries = library.List();
        return Library.ModelUsage.Ready(Library.ModelUsage.Of(entries, [module], null, _ => null), entries, module);
    }

    /// <summary>
    /// The text model as the library holds it: the family of the catalogue's text task (<see cref="Domain.Modules.ModuleContributions.TextModelTask"/>)
    /// and whether a model of it is installed; null when the catalogue has none.
    /// </summary>
    internal static TextModelState? TextModelOf(Library.ModelLibrary library)
    {
        Library.LibraryEntry[] text = [.. library.List().Where(entry => entry.Model.Task == Domain.Modules.ModuleContributions.TextModelTask && !entry.Model.Optional)];
        return text.Length == 0 ? null : new TextModelState(text[0].Model.Family, text.Any(entry => entry.Present));
    }

    /// <summary>
    /// The catalogue's text models a sentence is read with: those in use (2026-11-16), so a set the admin switched away from is not asked and
    /// its hours read not_indexed until re-indexed. With none of the catalogue's in use (none installed, or an image whose towers are its own
    /// test ones), every one is asked as before.
    /// </summary>
    internal static IReadOnlyList<(string Model, string ModelVersion)> TextModelsInUse(Library.ModelLibrary library, ModuleRegistry registry, SettingsStore settings) =>
        TextModelsInUse(library, registry.All, Api.ModelsApi.SettingOf(settings));

    internal static IReadOnlyList<(string Model, string ModelVersion)> TextModelsInUse(Library.ModelLibrary library, IEnumerable<Domain.Modules.ModuleManifest> modules, Func<string, string?> setting)
    {
        IReadOnlyDictionary<string, Library.ModelRole> roles = Library.ModelUsage.Of(library.List(), modules, null, setting);
        IReadOnlyList<(string Model, string ModelVersion)> used = library.Catalogue.TextModels(name => roles.TryGetValue(name, out Library.ModelRole? role) && role.Usage == Library.ModelUsage.InUse);
        return used.Count > 0 ? used : library.Catalogue.TextModels();
    }

    /// <summary>The set a module's model choice uses now, as its vectors name it (<see cref="Library.ModelUsage.ChosenSet"/>); null for none.</summary>
    internal static (string Model, string Version)? ChosenSetOf(IServiceProvider services, string moduleId)
    {
        if (services.GetService<Library.ModelLibrary>() is not { } library)
        {
            return null;
        }

        IReadOnlyList<Domain.Modules.ModuleManifest> modules = services.GetRequiredService<ModuleRegistry>().All;
        if (modules.FirstOrDefault(module => module.Id == moduleId) is not { ModelChoice: not null } manifest)
        {
            return null;
        }

        IReadOnlyList<Library.LibraryEntry> entries = library.List();
        IReadOnlyDictionary<string, Library.ModelRole> roles = Library.ModelUsage.Of(entries, modules, null, Api.ModelsApi.SettingOf(services.GetRequiredService<SettingsStore>()));
        return Library.ModelUsage.ChosenSet(roles, entries, manifest);
    }

    /// <summary>The present module models no module uses now, as the settings choose (<see cref="Library.ModelUsage.NotUsedByModules"/>).</summary>
    internal static IReadOnlySet<string> NotUsedByModules(Library.ModelLibrary library, ModuleRegistry registry, SettingsStore settings)
    {
        IReadOnlyList<Library.LibraryEntry> entries = library.List();
        Func<string, string?> setting = Api.ModelsApi.SettingOf(settings);
        // A failed module's tasks are left out: its models stay as they were on the AI host, never taken out for it.
        IEnumerable<string> named = registry.All.SelectMany(module => module.Models);
        return Library.ModelUsage.NotUsedByModules(Library.ModelUsage.Of(entries, registry.All, null, setting), entries, named);
    }

    /// <summary>
    /// Whether the AI host needs a module task's models now (off costs nothing): a working module whose manifest names the task
    /// is on, globally or for some camera. A task no module names is needed as before. Core code names no module: the tasks are the manifests'.
    /// </summary>
    internal static bool TaskNeededFor(ModuleRegistry registry, StoredSettings stored, string task)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(stored);
        Domain.Modules.ModuleManifest[] naming = [.. registry.All.Where(module => module.Models.Contains(task, StringComparer.Ordinal))];
        bool namedByAny = naming.Length > 0
            || registry.Failed.Any(failed => failed.Manifest?.Models.Contains(task, StringComparer.Ordinal) == true);
        return !namedByAny || naming.Any(module => Domain.Modules.ModuleState.IsOnIn(module, stored.ResolveGlobal().Settings)
            || stored.Cameras.Keys.Any(camera => Domain.Modules.ModuleState.IsOnIn(module, stored.Resolve(camera).Settings)));
    }

    /// <summary>
    /// Whether a live filter could fire on a module's read on a camera: the filter of a subscription not paused, or of a rule
    /// that acts now, holds a condition kind the module contributes (its manifest's <c>contributes.filterConditions</c>) and covers the
    /// camera. Its tier-2 work there is then alert work, first in the queue. Core code names no module: the kinds are the manifest's.
    /// </summary>
    internal static bool RulesOnFor(ModuleRegistry registry, FilterSnapshot snapshot, string camera, string module, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (registry.Find(module) is not { Contributes.FilterConditions: { Count: > 0 } kinds })
        {
            return false;
        }

        IEnumerable<string> live = snapshot.Subscriptions.Where(subscription => !subscription.Paused(now)).Select(subscription => subscription.FilterId)
            .Concat(snapshot.Rules.Where(rule => rule.Acts(now)).Select(rule => rule.FilterId));
        return live.Distinct(StringComparer.Ordinal).Any(id => snapshot.Filters.TryGetValue(id, out Filter? filter) && filter.Conditions is { } conditions
            && conditions.Covers(camera) && ModuleGate.KindsOf(conditions).Any(kind => kinds.Contains(kind, StringComparer.Ordinal)));
    }

    /// <summary>What the catch-up needs of a module: its model in use, its scenes' interval and store, how long its vectors are kept.</summary>
    private static Tier2.CatchUpSource CatchUpSourceFor(IServiceProvider services, Domain.Modules.ModuleManifest module)
    {
        SettingsStore settings = services.GetRequiredService<SettingsStore>();
        return new Tier2.CatchUpSource(
            module,
            SceneStore.VectorKind,
            () => TextModelsInUse(services.GetRequiredService<Library.ModelLibrary>(), services.GetRequiredService<ModuleRegistry>(), settings) is [var first, ..] ? first : null,
            camera => module.Scenes is { } scenes ? Tier2.SceneScheduler.IntervalOf(scenes, settings.Resolve(camera).Settings) : TimeSpan.Zero,
            camera => module.Tier2!.KeptDays is { } days && Domain.Settings.SettingsCodec.ValueOf(settings.Resolve(camera).Settings, days) is int kept && kept > 0
                ? TimeSpan.FromDays(kept)
                : TimeSpan.Zero,
            (camera, model, version, from, to) => services.GetRequiredService<IReadOnlyList<SceneStore>>().FirstOrDefault(store => store.Module == module.Id)
                ?.SpansOf(camera, model, version, from, to) ?? []);
    }

    /// <summary>Whether a camera's main or sub stream is arriving now; true while the media core has not said, so nothing stops for not knowing.</summary>
    private static bool CameraLiveFor(IServiceProvider services, string camera)
    {
        if (services.GetRequiredService<MediaLink>().LastStatus?.Streams is not { } streams)
        {
            return true;
        }

        Bullseye.Contracts.Media.StreamStatus[] own = [.. streams.Where(stream => stream.CameraId == camera)];
        return own.Length == 0 || own.Any(stream => stream.State == Bullseye.Contracts.Media.StreamStatusState.Receiving);
    }

    /// <summary>Whether a camera asks for second looks at its skipped frames: its detector and <c>detection.recheck_skipped</c> both on.</summary>
    private static bool RecheckOnFor(IServiceProvider services, string camera) =>
        services.GetRequiredService<SettingsStore>().Resolve(camera).Settings is { DetectionEnabled: true, DetectionRecheckSkipped: true };

    /// <summary>The control host's word on whether a module is on for a camera: its switch, not failed and available; the core always.</summary>
    private static bool ModuleOnFor(IServiceProvider services, string camera, string module)
    {
        if (module == Domain.Modules.ModuleTableRules.Core)
        {
            return true;
        }

        ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
        return registry.Find(module) is { } manifest && !registry.IsFailed(manifest)
            && ModulesApi.Available(services.GetRequiredService<Library.ModelLibrary>(), manifest)
            && Domain.Modules.ModuleState.IsOnIn(manifest, services.GetRequiredService<SettingsStore>().Resolve(camera).Settings);
    }

    /// <summary>What the alert rules read of a camera when one of its tracks could alert: the rules, its zones, its detector's switch and labels, and the box's zone.</summary>
    private static Func<string, CameraAlerting?> AlertingOf(ZoneStore zones, SettingsStore settings, AlertRuleStore rules) => camera =>
    {
        Domain.Settings.EffectiveSettings resolved = settings.Resolve(camera).Settings;
        return new CameraAlerting(rules.List(), new Domain.Alerts.CameraZones(zones.List(camera), resolved.DetectionEnabled, resolved.DetectionLabels), settings.ResolveGlobal().Settings.TimeZone);
    };

    /// <summary>The box for the mail password: the same key file as the cameras' box, a purpose of its own.</summary>
    private static SecretBox MailKey(ControlOptions options)
    {
        byte[] key = KeyFile.LoadOrCreate(Path.Combine(options.Keys, CameraKeyFileName));
        try
        {
            return new SecretBox(key, SecretPurposes.MailCredential);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Makes the directory for its owner only (0700) when it is not there; one that is there is left as it is.</summary>
    private static void CreateOwnerOnly(string directory)
    {
        if (Directory.Exists(directory))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        if (Path.GetDirectoryName(Path.GetFullPath(directory)) is { Length: > 0 } parent)
        {
            Directory.CreateDirectory(parent);
        }

        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void WarnWhenOpen(ILogger logger, string path)
    {
        if (Path.Exists(path) && KeyFile.IsOpenToOthers(path))
        {
            ControlLog.OpenToOthers(logger, path);
        }
    }

    /// <summary>A hosted service with nothing to do: the place of one whose module the box does not have.</summary>
    private sealed class NothingToRun : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
