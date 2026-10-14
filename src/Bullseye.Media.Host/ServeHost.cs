using System.Security.Cryptography.X509Certificates;
using Bullseye.Diagnostics;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Bullseye.Media.Host;

/// <summary>The saved configuration as it was read at the start: null when there was none or it could not be used.</summary>
internal sealed record SavedAtStart(CoreConfiguration? Configuration, bool Unreadable);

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
        builder.Services.AddSingleton(_ => new AppliedConfigurationFile(
            Path.Combine(options.DataDirectory, AppliedConfigurationFile.FileName),
            new SecretBox(KeyFile.LoadOrCreate(Path.Combine(options.Keys, KeyFileName)), SecretPurposes.AppliedConfiguration)));
        builder.Services.AddSingleton(MediaComposition.Volume);
        builder.Services.AddSingleton(MediaComposition.Index);
        builder.Services.AddSingleton(services =>
        {
            CoreConfiguration? saved = services.GetRequiredService<AppliedConfigurationFile>().Load(out bool unreadable);
            return new SavedAtStart(saved, unreadable);
        });
        builder.Services.AddSingleton(services =>
        {
            ILoggerFactory loggers = services.GetRequiredService<ILoggerFactory>();
            ILogger logger = loggers.CreateLogger("Bullseye.Media.Host");
            SavedAtStart saved = services.GetRequiredService<SavedAtStart>();
            AppliedConfigurationFile file = services.GetRequiredService<AppliedConfigurationFile>();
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
                });
        });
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
        WarnOfOpenSecrets(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), options);
        return app;
    }

    /// <summary>On Unix, a key directory or a key file that others may read is said at every start (Windows has no mode to look at).</summary>
    private static void WarnOfOpenSecrets(ILogger logger, ServeOptions options)
    {
        foreach (string path in (string[])[options.Keys, Path.Combine(options.Keys, IdentityFileName), Path.Combine(options.Keys, KeyFileName)])
        {
            if ((File.Exists(path) || Directory.Exists(path)) && KeyFile.IsOpenToOthers(path))
            {
                HostLog.SecretOpenToOthers(logger, path);
            }
        }
    }
}
