using System.Security.Cryptography.X509Certificates;
using Bullseye.Diagnostics;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Bullseye.Media.Host;

/// <summary>The saved configuration as it was read at the start: null when there was none or it could not be used.</summary>
internal sealed record SavedAtStart(CoreConfiguration? Configuration, bool Unreadable, IReadOnlyList<AppliedCamera> Cameras);

/// <summary>The media core's key as it was found at the start: <paramref name="SetAside"/> is where one that could not be used went.</summary>
internal sealed record MediaKey(byte[] Key, string? SetAside)
{
    /// <summary>
    /// The key in <paramref name="path"/>, made when there is none. A file that is not a key (another length: a bad restore,
    /// a hand edit, a disk that filled up) is moved aside to <c>media.key.unusable-&lt;ms&gt;</c> and a new key is made: the key
    /// guards only the saved configuration, which the control plane sends again at its next connect, so losing it costs
    /// a wait and never footage. A key directory that cannot be written is thrown as it is (the process exits 2).
    /// </summary>
    public static MediaKey LoadOrReplace(string path, TimeProvider time)
    {
        try
        {
            return new MediaKey(KeyFile.LoadOrCreate(path), null);
        }
        catch (InvalidDataException)
        {
            string stamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string aside = $"{path}.unusable-{stamp}";
            for (int again = 2; File.Exists(aside); again++)
            {
                aside = $"{path}.unusable-{stamp}-{again.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            }

            File.Move(path, aside);
            return new MediaKey(KeyFile.LoadOrCreate(path), aside);
        }
    }
}

/// <summary>The key media tickets are checked with, as found at the start: <paramref name="SetAside"/> is where one that could not be used went.</summary>
internal sealed record TicketKey(byte[] Key, string? SetAside)
{
    /// <summary>
    /// The key in <paramref name="path"/>, made when there is none; the control plane reads the same file to sign. A file that
    /// is not a key is moved aside to <c>media-ticket.key.unusable-&lt;ms&gt;</c> and a new key is made, all under the key
    /// file's own lock, so that two processes that find it damaged at once replace it once: a ticket lives a minute, so a new
    /// key loses nothing but the tickets signed with the old one. A key directory that cannot be written is thrown as it is.
    /// </summary>
    public static TicketKey LoadOrReplace(string path, TimeProvider time)
    {
        try
        {
            return new TicketKey(KeyFile.LoadOrCreate(path), null);
        }
        catch (InvalidDataException)
        {
            string stamp = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string? aside = null;
            KeyFile.ReplaceWhenStale(
                path,
                current =>
                {
                    if (current.Length == KeyLength)
                    {
                        return false;
                    }

                    aside = $"{path}.unusable-{stamp}";
                    for (int again = 2; File.Exists(aside); again++)
                    {
                        aside = $"{path}.unusable-{stamp}-{again.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                    }

                    File.WriteAllBytes(aside, current);
                    return true;
                },
                () => System.Security.Cryptography.RandomNumberGenerator.GetBytes(KeyLength));
            return new TicketKey(KeyFile.LoadOrCreate(path), aside);
        }
    }

    private const int KeyLength = 32;
}

/// <summary>
/// The composition root of serve mode: the media core as the control plane's partner (decision D2). It listens on one TLS
/// endpoint on the loopback, HTTP/1.1 and HTTP/2 (the live WebSocket of Task 24 is HTTP/1.1), where it presents the
/// shared identity and accepts only a caller that presents the very same one. It records from its saved configuration at
/// once; the control plane's push comes when it comes, and what it applies is saved again.
/// <para>
/// The container owns and disposes what it makes: the identity (on Windows that removes its private key from the
/// user's key store again), the index, the core and the previews. A test changes single services in <c>configure</c>,
/// which runs after the root's own registrations: the clock, <see cref="MediaCoreOptions"/> (stand-in cameras, stop
/// times) and <see cref="RetentionExecutorOptions"/>. Task 24 maps the video endpoints here.
/// </para>
/// </summary>
public static class ServeHost
{
    /// <summary>The shared identity, in the key directory; the control plane's client reads the same file.</summary>
    public const string IdentityFileName = "interprocess.pfx";

    /// <summary>The media core's own key, in the key directory: it seals the saved configuration.</summary>
    public const string KeyFileName = "media.key";

    /// <summary>The key media tickets are signed with, in the key directory: the control plane signs, the media core checks.</summary>
    public const string TicketKeyFileName = "media-ticket.key";

    /// <param name="options">What the process was started with.</param>
    /// <param name="configure">Changes to the builder after the root's own registrations: the tests' seam.</param>
    /// <param name="console">Where the console logger writes; standard output when null.</param>
    public static WebApplication Build(ServeOptions options, Action<WebApplicationBuilder>? configure = null, TextWriter? console = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // An empty builder: nothing is read from appsettings files or from the environment behind the options' back.
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ServeHost).Assembly.GetName().Name,
        });
        builder.WebHost.UseKestrelCore();
        builder.Services.AddRoutingCore();

        // Loaded before anything listens, so a box that cannot have one does not start; disposed by the container.
        X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, IdentityFileName), TimeProvider.System);
        builder.Services.AddSingleton(_ => identity);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(options.ListenAddress, listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            listen.UseHttps(new HttpsConnectionAdapterOptions
            {
                ServerCertificate = identity,
                ClientCertificateMode = ClientCertificateMode.RequireCertificate,

                // The certificate is self-signed, so the chain always has errors: the answer is whether it is this one.
                ClientCertificateValidation = (presented, _, _) => SharedIdentity.IsSame(identity, presented),
            });
        }));

        // The rule-based console logger of file mode. Microsoft's and gRPC's own lines at Warning: below that they speak of every request.
        var rules = new LogRuleSource(new LogRuleSet(options.LogLevel, [new LogRule(LogLevel.Warning, CategoryPrefix: "Microsoft"), new LogRule(LogLevel.Warning, CategoryPrefix: "Grpc")]));
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        TextWriter output = console ?? Console.Out;
        builder.Services.AddSingleton<ILoggerProvider>(services => new RuleConsoleLoggerProvider(rules, output, services.GetRequiredService<TimeProvider>()));
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(9));

        // Detailed errors off: a failure the service does not turn into a status of its own says nothing of itself to the caller.
        builder.Services.AddGrpc(grpc => grpc.EnableDetailedErrors = false);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new MediaCoreOptions());
        builder.Services.AddSingleton(_ => new FileSegmentStore(options.RecordingsRoot));
        builder.Services.AddSingleton<ISegmentStore>(services => services.GetRequiredService<FileSegmentStore>());
        builder.Services.AddSingleton(services => MediaKey.LoadOrReplace(Path.Combine(options.Keys, KeyFileName), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new AppliedConfigurationFile(
            Path.Combine(options.DataDirectory, AppliedConfigurationFile.FileName),
            new SecretBox(services.GetRequiredService<MediaKey>().Key, SecretPurposes.AppliedConfiguration),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host")));
        builder.Services.AddSingleton(MediaComposition.Volume);
        builder.Services.AddSingleton(MediaComposition.Index);
        builder.Services.AddSingleton(services =>
        {
            // A key that was replaced opens nothing saved under the old one: what was saved is lost until the next push.
            MediaKey key = services.GetRequiredService<MediaKey>();
            CoreConfiguration? saved = services.GetRequiredService<AppliedConfigurationFile>().Load(out bool unreadable, out IReadOnlyList<AppliedCamera> cameras);
            return new SavedAtStart(saved, unreadable || key.SetAside is not null, cameras);
        });
        builder.Services.AddSingleton(services =>
        {
            ILoggerFactory loggers = services.GetRequiredService<ILoggerFactory>();
            ILogger logger = loggers.CreateLogger("Bullseye.Media.Host");
            SavedAtStart saved = services.GetRequiredService<SavedAtStart>();
            AppliedConfigurationFile file = services.GetRequiredService<AppliedConfigurationFile>();
            if (services.GetRequiredService<MediaKey>().SetAside is { } aside)
            {
                HostLog.MediaKeySetAside(logger, Path.Combine(options.Keys, KeyFileName), aside);
            }

            if (saved.Unreadable)
            {
                HostLog.SavedConfigurationUnreadable(logger, file.FilePath);
            }

            CoreConfiguration start = saved.Configuration ?? CoreConfiguration.Empty;
            string address = options.ListenAddress.ToString();
            HostLog.ServeStarting(logger, address, start.Version, start.Cameras.Count);
            MediaCoreOptions template = services.GetRequiredService<MediaCoreOptions>();
            return new MediaCore(
                options.RecordingsRoot,
                start,
                services.GetRequiredService<ISegmentStore>(),
                loggers,
                services.GetRequiredService<TimeProvider>(),
                workingSet: null,
                new MediaCoreOptions
                {
                    StopBudget = template.StopBudget,
                    ReceiverStopTimeout = template.ReceiverStopTimeout,
                    WriterStopTimeout = template.WriterStopTimeout,
                    Sessions = template.Sessions,
                    Index = services.GetRequiredService<SegmentIndex>(),
                    StartCameras = saved.Cameras,
                    LiveMemoryBytes = template.LiveMemoryBytes,

                    // The control plane's wizard checked each address; a name may resolve elsewhere since, so every connect is judged again.
                    MayConnectTo = template.MayConnectTo ?? CameraAddresses.MayReach,
                });
        });
        builder.Services.AddSingleton(services =>
        {
            TicketKey key = TicketKey.LoadOrReplace(Path.Combine(options.Keys, TicketKeyFileName), services.GetRequiredService<TimeProvider>());
            if (key.SetAside is { } aside)
            {
                HostLog.TicketKeySetAside(services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), Path.Combine(options.Keys, TicketKeyFileName), aside);
            }

            return new MediaTicketSigner(key.Key, services.GetRequiredService<TimeProvider>());
        });
        builder.Services.AddSingleton(services => new VideoMetrics(services.GetRequiredService<MediaCore>().Meter));
        builder.Services.AddSingleton(services => new StillReads(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(MediaComposition.Retention);
        builder.Services.AddSingleton(services => new PreviewStreams(
            services.GetRequiredService<MediaCore>().Services,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host")));
        builder.Services.AddSingleton(services =>
        {
            RetentionExecutor retention = services.GetRequiredService<RetentionExecutor>();
            return new MediaControl(
                services.GetRequiredService<MediaCore>(),
                services.GetRequiredService<AppliedConfigurationFile>(),
                services.GetRequiredService<PreviewStreams>(),
                () => retention.LastReport,
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"),
                services.GetRequiredService<TimeProvider>(),
                new ServeStart(services.GetRequiredService<SavedAtStart>().Unreadable, services.GetRequiredService<OpenedVolume>().SetAside));
        });
        builder.Services.AddSingleton(services => new MediaControlService(services.GetRequiredService<MediaControl>()));
        builder.Services.AddHostedService<MediaCoreService>();
        configure?.Invoke(builder);

        WebApplication app = builder.Build();
        app.MapGrpcService<MediaControlService>();

        // The client certificate gates every request on the listener, WebSockets included; the ticket gates each video request.
        app.UseWebSockets();
        MediaEndpoints.Map(app);

        // Read now, so a key directory that cannot be written stops the start (exit 2) instead of the first viewer.
        _ = app.Services.GetRequiredService<MediaTicketSigner>();
        WarnOfOpenSecrets(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), options);
        return app;
    }

    /// <summary>On Unix, a key directory or a key file that others may read is said at every start (Windows has no mode to look at).</summary>
    private static void WarnOfOpenSecrets(ILogger logger, ServeOptions options)
    {
        foreach (string path in (string[])[options.Keys, Path.Combine(options.Keys, IdentityFileName), Path.Combine(options.Keys, KeyFileName), Path.Combine(options.Keys, TicketKeyFileName)])
        {
            if ((File.Exists(path) || Directory.Exists(path)) && KeyFile.IsOpenToOthers(path))
            {
                HostLog.SecretOpenToOthers(logger, path);
            }
        }
    }
}
