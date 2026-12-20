using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Ai.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;
using Bullseye.Security;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The composition root of the AI host in serve mode: Kestrel on the control link (a Unix socket in a directory for its
/// owner only, or, for a remote AI box, a TCP port with mutual TLS), the peer check in front of HTTP, the control host's
/// identity on every call, the service, the result queue and the meter, and the analysis: the feed client, the decoders, the
/// detector families and their factory, the inference worker and one runner per camera. A test changes single services in
/// <c>configure</c>, which runs after the root's own registrations.
/// </summary>
public static class AiComposition
{
    /// <summary>How long the VA-API codec probe may take before its result is given up for the run.</summary>
    private static readonly TimeSpan CodecProbeBound = TimeSpan.FromSeconds(10);

    /// <summary>The name of the AI host's log file in the logs folder: ai.jsonl.</summary>
    public const string LogSource = "ai";

    private const UnixFileMode OwnerOnlyDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <param name="options">What the process was started with.</param>
    /// <param name="configure">Changes to the builder after the root's own registrations: the tests' seam.</param>
    /// <param name="console">Where the console logger writes; standard output when null.</param>
    /// <exception cref="PlatformNotSupportedException">The local socket is asked for where the peer cannot be checked (not Linux) and no other way to read the peer was named.</exception>
    public static WebApplication Build(AiHostOptions options, Action<WebApplicationBuilder>? configure = null, TextWriter? console = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AiComposition).Assembly.GetName().Name,
        });
        builder.WebHost.UseKestrelCore();
        builder.Services.AddRoutingCore();

        var rules = new LogRuleSource(new LogRuleSet(options.LogLevel, [new LogRule(LogLevel.Warning, CategoryPrefix: "Microsoft"), new LogRule(LogLevel.Warning, CategoryPrefix: "Grpc")]));
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        TextWriter output = console ?? Console.Out;
        builder.Services.AddSingleton<ILoggerProvider>(services => new RuleConsoleLoggerProvider(rules, output, services.GetRequiredService<TimeProvider>()));
        // The same lines, by the same rules, as JSON lines in <data>/logs/ai.jsonl; the container disposes the writer last.
        builder.Services.AddSingleton(services => new JsonLinesFileWriter(HostLogFolder.In(options.DataDirectory), LogSource, services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<ILoggerProvider>(services => new JsonLinesFileLoggerProvider(rules, services.GetRequiredService<JsonLinesFileWriter>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(3));
        builder.Services.AddGrpc(grpc => grpc.EnableDetailedErrors = false);

        // The identity the control host presents in every call, from the file both processes share.
        string controlToken = SharedIdentity.ControlToken(Path.Combine(options.Keys, SharedIdentity.FileName), TimeProvider.System);
        byte[] controlDigest = SHA256.HashData(Encoding.UTF8.GetBytes(controlToken));

        // The AI host's own key is made now, so that the media core finds it when the feed is first dialled.
        _ = AiIdentity.LoadOrCreate(options.Keys);

        string listen;
        if (options.TcpListen is { } endpoint)
        {
            listen = endpoint.ToString();

            // The AI host presents its own certificate, which the control host pins by its public part; the caller it accepts is
            // the one that presents the box's shared identity, the same file the control token is made from.
            X509Certificate2 shared = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, SharedIdentity.FileName), TimeProvider.System);
            X509Certificate2 own = AiIdentity.LoadOrCreateCertificate(options.Keys, TimeProvider.System);
            builder.Services.AddSingleton(_ => new TlsIdentities(own, shared));
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(endpoint, local =>
            {
                local.Protocols = HttpProtocols.Http2;
                local.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = own,
                    ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                    ClientCertificateValidation = (presented, _, _) => SharedIdentity.IsSame(shared, presented),
                });
            }));
        }
        else
        {
            listen = options.Socket;
            Func<System.Net.Sockets.Socket, PeerCredentials> read = options.ReadPeer ?? PeerCredentials.Read;
            uint uid = options.ExpectedUid ?? PeerCredentials.CurrentUid();
            Func<int?> pid = options.ControlPid ?? (() => PeerCredentials.ReadPidFile(options.ControlPidFile));
            PrepareSocketDirectory(options.Socket);
            StaleSocket.Clear(options.Socket, "BULLSEYE_AI_SOCKET");
            builder.Services.AddSingleton(services => new LocalPeerGate(read, uid, pid, services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host")));
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenUnixSocket(options.Socket, local =>
            {
                local.Protocols = HttpProtocols.Http2;

                // Before the HTTP stage, which Kestrel adds last: a refused peer is closed before HTTP/2 starts.
                local.Use(next => kestrel.ApplicationServices.GetRequiredService<LocalPeerGate>().Wrap(next));
            }));
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ResultQueue>();
        builder.Services.AddSingleton<ComputingJobs>();
        builder.Services.AddSingleton(services => new AiMetrics(services.GetRequiredService<ResultQueue>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new StartId(GlobalIds.New(services.GetRequiredService<TimeProvider>().GetUtcNow(), RandomNumberGenerator.Create())));
        builder.Services.AddSingleton(services => GpuFigures.ForThisProcess(services.GetRequiredService<TimeProvider>()));
        AddAnalysis(builder.Services, options);
        AddTier2(builder.Services, options);
        AddReplay(builder.Services, options);
        builder.Services.AddSingleton(services => new AiHostService(
            options.DataDirectory,
            services.GetRequiredService<ResultQueue>(),
            services.GetRequiredService<StartId>().Value,
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host"),
            services.GetRequiredService<AnalysisRuntime>(),
            services.GetRequiredService<GpuFigures>(),
            Worker(options, services.GetRequiredService<Tier2.Tier2ModelPool>()),
            services.GetRequiredService<Tier2.Tier2Executor>(),
            services.GetRequiredService<SentModels>(),
            services.GetRequiredService<IDetectorFactory>(),
            services.GetRequiredService<Replay.ReplayService>()));
        configure?.Invoke(builder);

        WebApplication app = builder.Build();

        // Resolved once, so that the container owns the TLS certificates and disposes them when the host stops.
        _ = app.Services.GetService<TlsIdentities>();

        // The control host's identity on every call. A call that does not carry it never reaches the service.
        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host");
        app.Use(async (context, next) =>
        {
            string? header = context.Request.Headers.Authorization;
            string? presented = header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
            if (presented is null || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(presented)), controlDigest))
            {
                AiLog.IdentityRefused(logger);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next(context).ConfigureAwait(false);
        });
        app.MapGrpcService<AiHostService>();

        AiHostService service = app.Services.GetRequiredService<AiHostService>();
        AnalysisConfiguration? saved = service.Configuration;
        string startId = app.Services.GetRequiredService<StartId>().Value;
        long savedVersion = saved?.Version ?? 0;
        int savedCameras = saved?.Cameras.Count ?? 0;
        // The build's version (X.Y.Z[-pre][+commit]), the same one the control plane's --version and system/metrics report.
        string productVersion = typeof(AiComposition).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        AiLog.Starting(logger, productVersion, startId, listen, savedVersion, savedCameras);
        _ = app.Services.GetRequiredService<AiMetrics>();
        WarnOfOpenSecrets(logger, options);

        // The analysis starts now: the worker, the feed call, and the cameras of the saved configuration.
        app.Services.GetRequiredService<AnalysisRuntime>().Start();
        (app.Services.GetRequiredService<IFeedSource>() as FeedClient)?.Start();
        service.ResumeAsync().GetAwaiter().GetResult();
        return app;
    }

    /// <summary>
    /// The analysis: FFmpeg's libraries checked once, the detector families (the ONNX one; the <c>colorblob</c> fake in
    /// e2e builds only) with the registry and the factory, the feed client on its one channel to the media core, and the
    /// runtime. The container disposes them in reverse: the runtime (its runners and the worker) before the feed client, the
    /// client before its channel.
    /// </summary>
    private static void AddAnalysis(IServiceCollection services, AiHostOptions options)
    {
        services.AddSingleton(_ => FfmpegLibraries.Load());
        services.AddSingleton(services => new DecoderMetrics(services.GetRequiredService<AiMetrics>().Meter));
        services.AddSingleton(services => new DetectorMetrics(services.GetRequiredService<AiMetrics>().Meter));
        services.AddSingleton<IReadOnlyList<IDetectorFamily>>(services =>
        {
            ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Inference");
            var families = new List<IDetectorFamily> { new OnnxDetectorFamily(DetectorOptions.FromEnvironment(options.DataDirectory, Environment.GetEnvironmentVariable), logger) };
#if BULLSEYE_E2E
            families.Add(new Bullseye.Ai.Testing.ColorBlobFamily());
#endif
            return families;
        });
        services.AddSingleton<IDetectorFactory>(services =>
        {
            ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Inference");
            IReadOnlyList<IDetectorFamily> families = services.GetRequiredService<IReadOnlyList<IDetectorFamily>>();
            ModelRegistry registry = ModelRegistry.Load(options.BuiltInModels, options.SentModels, families, logger);
            return new DetectorFactory(registry, families, services.GetRequiredService<DetectorMetrics>(), services.GetRequiredService<TimeProvider>(), logger);
        });

        // The models the control host sends from its library: each change reads the registry again.
        services.AddSingleton(services => new SentModels(options.SentModels, () =>
        {
            ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Inference");
            IReadOnlyList<IDetectorFamily> families = services.GetRequiredService<IReadOnlyList<IDetectorFamily>>();
            if (services.GetRequiredService<IDetectorFactory>() is DetectorFactory factory)
            {
                factory.Reload(ModelRegistry.Load(options.BuiltInModels, options.SentModels, families, logger));
            }

            // A module's models are read from the cache at their load: another sent (the admin chose another model) loads at the next job.
            services.GetService<Tier2.Tier2ModelPool>()?.ModelsChanged();
        },
        () => services.GetRequiredService<AiHostService>().Configuration?.Model));
        if (options.FeedOff)
        {
            services.AddSingleton<IFeedSource, NoFeed>();
        }
        else
        {
            services.AddSingleton(_ => FeedClient.UnixSocketChannel(options.FeedSocket));
            services.AddSingleton<IFeedSource>(services => new FeedClient(
                new Bullseye.Contracts.Media.MediaCoreControl.MediaCoreControlClient(services.GetRequiredService<GrpcChannel>()),
                AiIdentity.LoadOrCreate(options.Keys).Token,
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Feed"),
                services.GetRequiredService<AiMetrics>().Meter));
        }

        services.AddSingleton(services =>
        {
            FfmpegAvailability ffmpeg = services.GetRequiredService<FfmpegAvailability>();
            Func<string, HardwareDecode, Bullseye.Ai.Domain.Decode.IDecoder>? decoders = ffmpeg.Available ? (_, hardware) => new FfmpegDecoder(hardware) : null;
            ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host");

            // Once, in the background, bounded: which codecs the driver decodes, for the System page. A stuck or failing probe is logged
            // and leaves them not reported; it never holds up or stops the start.
            var codecs = new HardwareCodecs();
            _ = codecs.Start(
                () => HardwareCodecProbe.Probe(notHardware: (codec, why) => AiLog.CodecNotHardware(logger, codec, why)),
                CodecProbeBound,
                services.GetRequiredService<TimeProvider>(),
                logger);

            return new AnalysisRuntime(
                services.GetRequiredService<IFeedSource>(),
                decoders,
                ffmpeg.Available ? null : "decoder unavailable: " + ffmpeg.Problem,
                () => ffmpeg.Available ? BestFrameEncoder.Ffmpeg() : null,
                services.GetRequiredService<IDetectorFactory>(),
                services.GetRequiredService<ResultQueue>(),
                services.GetRequiredService<StartId>().Value,
                services.GetRequiredService<DecoderMetrics>(),
                services.GetRequiredService<DetectorMetrics>(),
                services.GetRequiredService<TimeProvider>(),
                logger,
                services.GetRequiredService<AiMetrics>().Meter,
                services.GetRequiredService<GpuFigures>(),
                codecs,
                new CpuMeter(services.GetRequiredService<TimeProvider>()),
                services.GetRequiredService<ComputingJobs>());
        });
    }

    /// <summary>What this worker has, with the modules whose families it holds.</summary>
    private static WorkerInfo Worker(AiHostOptions options, Tier2.Tier2ModelPool pool)
    {
        DetectorOptions devices = DetectorOptions.FromEnvironment(options.DataDirectory, Environment.GetEnvironmentVariable);
        WorkerInfo worker = Tier2.WorkerInfoProbe.ForThisMachine(
            options.TcpListen is null ? Tier2.WorkerInfoProbe.LocalWorker : Tier2.WorkerInfoProbe.RemoteWorkerId(options.DataDirectory, options.WorkerName),
            devices.OpenVinoLibrary,
            devices.CudaLibrary);
        worker.Modules.AddRange(pool.Modules);
        return worker;
    }

    /// <summary>
    /// The tier-2 executor: the families (the plates' in a release build; its fake, with no model, in e2e builds), the
    /// model pool, the recorded reads on the feed's channel (none when the feed is off), full-resolution decoders and the pictures'
    /// encoder. The applied configuration is read from the service at every job.
    /// </summary>
    private static void AddTier2(IServiceCollection services, AiHostOptions options)
    {
        // Smart search's figures, counted by its image family and its text models alike.
        var smartSearch = new Bullseye.Ai.Domain.SmartSearch.SmartSearchCounters();
        services.AddSingleton<IReadOnlyList<Bullseye.Ai.Domain.Tier2.ITier2Family>>(provider =>
        {
            var families = new List<Bullseye.Ai.Domain.Tier2.ITier2Family>();
#if BULLSEYE_E2E
            // An invented text that fits the shipped ru-car format (no real plate has 000), read sure, so a read can alert (the plates
            // e2e: a car, a read, a list match, a push); a plate taller than plates.min_height's default.
            families.Add(new Bullseye.Ai.Testing.FakePlateFamily { Reads = [("X000XX00", 0.95)], PlateHeight = 60 });
            (string embedModel, string embedVersion) = E2eEmbedModel(options);
            families.Add(new Bullseye.Ai.Testing.FakeSmartSearchFamily(embedModel, embedVersion, counters: smartSearch));
#else
            // The plates: their two models from the cache of the models the control host sent, read at each load.
            DetectorOptions devices = DetectorOptions.FromEnvironment(options.DataDirectory, Environment.GetEnvironmentVariable);
            ILogger plates = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Plates");
            families.Add(new Bullseye.Ai.Domain.Plates.PlateTier2Family(cancellation => Bullseye.Ai.Inference.Plates.PlateModelFiles.Load(options.SentModels, devices, cancellation, plates)));

            // Smart search: its image tower from the same cache, read at each load.
            families.Add(new Bullseye.Ai.Domain.SmartSearch.SmartSearchTier2Family(
                cancellation => Bullseye.Ai.Inference.SmartSearch.ImageEmbedFamily.Load(options.SentModels, devices, cancellation), smartSearch));

            // Faces: the detector and the embedder from the same cache, read at each load.
            ILogger faces = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Faces");
            families.Add(new Bullseye.Ai.Domain.Faces.FaceTier2Family(
                cancellation => Bullseye.Ai.Inference.Faces.FaceModelFiles.Load(options.SentModels, devices, cancellation, faces)));
#endif
            return families;
        });
        services.AddSingleton<IReadOnlyList<Bullseye.Ai.Domain.Tier2.ITextEmbedFamily>>(_ =>
        {
#if BULLSEYE_E2E
            (string embedModel, string embedVersion) = E2eEmbedModel(options);
            return [new Bullseye.Ai.Testing.FakeColourTextFamily(embedModel, embedVersion)];
#else
            // One text model per embedding model the image's catalogue names; each finds its file only when a sentence comes.
            DetectorOptions devices = DetectorOptions.FromEnvironment(options.DataDirectory, Environment.GetEnvironmentVariable);
            return [.. Bullseye.Ai.Inference.SmartSearch.SmartSearchModelFiles.TextModels(options.BuiltInModels)
                .Select(model => new Bullseye.Ai.Inference.SmartSearch.TextEmbedder(model, options.SentModels, devices, smartSearch))];
#endif
        });
        services.AddSingleton(services => new Tier2.Tier2Metrics(services.GetRequiredService<AiMetrics>().Meter));
        services.AddSingleton(services => new Tier2.Tier2ModelPool(
            services.GetRequiredService<IReadOnlyList<Bullseye.Ai.Domain.Tier2.ITier2Family>>(),
            new Tier2.Tier2Limits(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Tier2"),
            services.GetRequiredService<Tier2.Tier2Metrics>(),
            textFamilies: services.GetRequiredService<IReadOnlyList<Bullseye.Ai.Domain.Tier2.ITextEmbedFamily>>()));
        services.AddSingleton(services =>
        {
            FfmpegAvailability ffmpeg = services.GetRequiredService<FfmpegAvailability>();
            Tier2.IRecordedReader? reader = options.FeedOff
                ? null
                : new Tier2.RecordedReader(new Bullseye.Contracts.Media.MediaCoreControl.MediaCoreControlClient(services.GetRequiredService<GrpcChannel>()), AiIdentity.LoadOrCreate(options.Keys).Token);
            Func<string, Bullseye.Ai.Domain.Decode.IDecoder>? decoders = ffmpeg.Available
                ? hw => new FfmpegDecoder(hw switch { "software" => HardwareDecode.Software, "vaapi" => HardwareDecode.Vaapi, _ => HardwareDecode.Auto })
                : null;
            return new Tier2.Tier2Executor(
                services.GetRequiredService<Tier2.Tier2ModelPool>(),
                reader,
                decoders,
                ffmpeg.Available ? Tier2.FfmpegCropEncoder.Create() : null,
                () => services.GetRequiredService<AiHostService>().Configuration,
                new Tier2.Tier2Limits(),
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Tier2"),
                services.GetRequiredService<Tier2.Tier2Metrics>())
            {
                JobThreads = JobThreads(services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Tier2")),
                Recheck = services.GetService<AnalysisRuntime>() is not { } runtime ? null : new Tier2.RecheckRunner(
                    runtime.Worker,
                    reader,
                    decoders,
                    ffmpeg.Available ? BestFrameEncoder.Ffmpeg : () => null,
                    () => runtime.AnalysisWidth,
                    camera => runtime.Runner(camera)?.Format,
                    services.GetRequiredService<TimeProvider>(),
                    services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Tier2"),
                    services.GetRequiredService<ComputingJobs>(),
                    runtime.BackgroundPacing),
                Pacing = services.GetService<AnalysisRuntime>()?.BackgroundPacing,
                ModuleWork = services.GetService<AnalysisRuntime>()?.Worker.ModuleWork,
                ReplayRunning = () => services.GetService<Replay.ReplayService>()?.Running == true,
                Computing = services.GetRequiredService<ComputingJobs>(),
                Capacity = new Tier2.Tier2Capacity(
                    () => services.GetService<AnalysisRuntime>()?.ShedFramesTotal ?? 0,
                    new Bullseye.Diagnostics.CpuMeter(services.GetRequiredService<TimeProvider>()) is var meter ? () => meter.Read().System : () => null,
                    Environment.ProcessorCount,
                    services.GetRequiredService<TimeProvider>()),
            };
        });
    }

    /// <summary>Makes the jobs' low-priority threads; a system that refuses to lower one is logged once.</summary>
    private static Func<Tier2.Tier2JobThread> JobThreads(ILogger logger)
    {
        int said = 0;
        return () => new Tier2.Tier2JobThread(() =>
        {
            if (Interlocked.Exchange(ref said, 1) == 0)
            {
                AiLog.Tier2NotLowered(logger);
            }
        });
    }

#if BULLSEYE_E2E
    /// <summary>
    /// The name and version the e2e image's fake towers give their vectors: those of the first text model the image's
    /// catalogue lists, the one the control host's catalogue holds too. The control host then reads a sentence through the fake text
    /// tower and words its matches by that model's score bands, as on a real box. Its own names when the catalogue lists none.
    /// </summary>
    private static (string Model, string Version) E2eEmbedModel(AiHostOptions options) =>
        Bullseye.Ai.Inference.SmartSearch.SmartSearchModelFiles.TextModelVersions(options.BuiltInModels) is [var first, ..] ? first : ("fake-embed", "1");
#endif

    /// <summary>
    /// The analysis replays: the recorded reads on the feed's channel (none when the feed is off), the replay's own decoders, and
    /// the live worker, whose lowest priority serves them.
    /// </summary>
    private static void AddReplay(IServiceCollection services, AiHostOptions options)
    {
        services.AddSingleton(services =>
        {
            FfmpegAvailability ffmpeg = services.GetRequiredService<FfmpegAvailability>();
            AnalysisRuntime runtime = services.GetRequiredService<AnalysisRuntime>();
            Tier2.IRecordedReader? reader = options.FeedOff
                ? null
                : new Tier2.RecordedReader(new Bullseye.Contracts.Media.MediaCoreControl.MediaCoreControlClient(services.GetRequiredService<GrpcChannel>()), AiIdentity.LoadOrCreate(options.Keys).Token);
            Func<string, Bullseye.Ai.Domain.Decode.IDecoder>? decoders = ffmpeg.Available
                ? hw => new FfmpegDecoder(hw switch { "software" => HardwareDecode.Software, "vaapi" => HardwareDecode.Vaapi, _ => HardwareDecode.Auto })
                : null;
            return new Replay.ReplayService(
                runtime.Worker,
                reader,
                decoders,
                () => runtime.AnalysisWidth,
                camera => runtime.Runner(camera)?.Format,
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host.Replay"));
        });
    }

    /// <summary>
    /// Makes the socket's directory for its owner only when it is not there. One that is there and open to others is refused,
    /// not narrowed: it may be a shared directory such as <c>/tmp</c>, and its mode is not ours to change.
    /// </summary>
    /// <exception cref="IOException">The directory is open to others.</exception>
    private static void PrepareSocketDirectory(string socketPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(socketPath))!;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        if (!Directory.Exists(directory))
        {
            // The mode goes to every directory the call makes, and only the last one is the socket's.
            if (Path.GetDirectoryName(directory) is { Length: > 0 } parent)
            {
                Directory.CreateDirectory(parent);
            }

            Directory.CreateDirectory(directory, OwnerOnlyDirectory);
        }

        if (KeyFile.IsOpenToOthers(directory))
        {
            throw new IOException($"The directory {directory} of the control link's socket can be reached by others than its owner. Make it for its owner only (chmod 700) or name another with BULLSEYE_AI_SOCKET.");
        }
    }

    private static void WarnOfOpenSecrets(ILogger logger, AiHostOptions options)
    {
        foreach (string path in (string[])[options.Keys, Path.Combine(options.Keys, SharedIdentity.FileName), Path.Combine(options.Keys, AiIdentity.FileName), Path.Combine(options.Keys, AiIdentity.CertificateFileName)])
        {
            if ((File.Exists(path) || Directory.Exists(path)) && KeyFile.IsOpenToOthers(path))
            {
                AiLog.SecretOpenToOthers(logger, path);
            }
        }
    }

    private sealed record StartId(string Value);

    /// <summary>The certificates of the TLS link, held for as long as the host listens and disposed with it.</summary>
    private sealed class TlsIdentities(X509Certificate2 own, X509Certificate2 shared) : IDisposable
    {
        public void Dispose()
        {
            own.Dispose();
            shared.Dispose();
        }
    }

    /// <summary><c>BULLSEYE_MEDIA_FEED_SOCKET=off</c>: no feed, so no camera gets a frame.</summary>
    private sealed class NoFeed : IFeedSource
    {
        public void SetCameras(IEnumerable<string> cameras)
        {
        }

        public Bullseye.Ai.Domain.Feed.IAnalysisFeed? Feed(string cameraId) => null;
    }
}
