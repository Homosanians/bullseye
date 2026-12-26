using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Diagnostics;
using Bullseye.Media.Delivery;
using Bullseye.Media.Host.Talk;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Bullseye.Media.Host;

/// <summary>
/// The check on every connection to the analysis feed's socket: the peer's user must be the box's and its process the
/// AI host's, as the kernel reports them (<c>SO_PEERCRED</c>) and as the supervisor's pid file names the AI host, read again
/// at every connection. It runs as connection middleware, so a peer that fails is closed before HTTP/2 starts. A connection
/// whose credentials cannot be read is refused, never let through.
/// </summary>
internal sealed class FeedPeerGate(Func<Socket, PeerCredentials> read, Lazy<uint> expectedUid, Func<int?> expectedPid, ILogger logger)
{
    /// <summary>True when the peer behind <paramref name="socket"/> may talk to the feed. <paramref name="reason"/> says why not.</summary>
    public bool Admit(Socket? socket, out string reason)
    {
        if (socket is null)
        {
            reason = "the connection has no socket to ask";
            return false;
        }

        PeerCredentials peer;
        uint uid;
        try
        {
            peer = read(socket);
            uid = expectedUid.Value;
        }
        catch (Exception error) when (error is SocketException or PlatformNotSupportedException or InvalidDataException or ObjectDisposedException or IOException or UnauthorizedAccessException)
        {
            reason = $"the peer's credentials, or the box's own user, cannot be read ({error.GetType().Name})";
            return false;
        }

        if (!PeerCredentials.IsAllowed(peer, uid, expectedPid()))
        {
            reason = "the peer is not the AI host's process";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Puts the check in front of <paramref name="next"/>.</summary>
    public ConnectionDelegate Wrap(ConnectionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return context =>
        {
            if (Admit(context.Features.Get<IConnectionSocketFeature>()?.Socket, out string reason))
            {
                return next(context);
            }

            HostLog.FeedPeerRefused(logger, reason);
            context.Abort();
            return Task.CompletedTask;
        };
    }
}

/// <summary>
/// Who may call what. On the feed's socket: only <c>OpenAnalysisFeed</c> and <c>ReadRecorded</c>, and
/// only with the AI host's token. On the control plane's endpoint (TLS on the loopback): neither of them, and nothing that
/// presents the AI host's token. The two endpoints are told apart by their address: the socket's connections have no IP address.
/// </summary>
internal static class FeedCallGate
{
    /// <summary>The feed's path, as gRPC names it.</summary>
    public const string FeedPath = "/bullseye.media.v1.MediaCoreControl/OpenAnalysisFeed";

    /// <summary>Recorded reads' path, as gRPC names it: the AI host's too, and served beside the feed only.</summary>
    public const string RecordedPath = "/bullseye.media.v1.MediaCoreControl/ReadRecorded";

    /// <summary>Why the request is refused, with the HTTP status that says so; null when it may go on.</summary>
    public static (int Status, string Endpoint, string Reason)? Refusal(HttpContext context, AiTokenCheck ai)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(ai);
        bool onFeedSocket = context.Features.Get<IConnectionSocketFeature>()?.Socket is { AddressFamily: AddressFamily.Unix } || context.Connection.LocalIpAddress is null;
        bool feedCall = string.Equals(context.Request.Path.Value, FeedPath, StringComparison.Ordinal)
            || string.Equals(context.Request.Path.Value, RecordedPath, StringComparison.Ordinal);
        string? header = context.Request.Headers.Authorization;
        string? presented = header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;

        // The key is looked at only for a call that presents a bearer token: the control plane's gRPC calls never do, its video
        // requests do (their media ticket), and the AI host's do. A token that is not the key's reads the file again at most
        // every AiTokenCheck.RetryEvery, so this costs a request nothing but a comparison.
        bool isAi = presented is not null && ai.IsAiHost(presented);
        if (onFeedSocket)
        {
            if (!isAi)
            {
                return (StatusCodes.Status401Unauthorized, "feed socket", "the call does not carry the AI host's identity");
            }

            return feedCall ? null : (StatusCodes.Status403Forbidden, "feed socket", "the AI host's identity may open the analysis feed and read recordings, and nothing else");
        }

        if (feedCall)
        {
            return (StatusCodes.Status403Forbidden, "control endpoint", "the analysis feed and recorded reads are served on the feed's socket only");
        }

        return isAi ? (StatusCodes.Status403Forbidden, "control endpoint", "the AI host's identity may call nothing on the control endpoint") : null;
    }
}

/// <summary>Why the analysis feed cannot be had now, for the status's alert: its socket, or the AI host's key. Safe from any thread.</summary>
internal sealed class FeedHealth
{
    private string? _socket;
    private string? _key;

    /// <summary>Why the feed's socket is not listened on; null when it is (or none was asked for).</summary>
    public string? SocketProblem
    {
        get => Volatile.Read(ref _socket);
        set => Volatile.Write(ref _socket, value);
    }

    /// <summary>Why the AI host's key cannot be used; null when it can, or when there is none yet.</summary>
    public string? KeyProblem
    {
        get => Volatile.Read(ref _key);
        set => Volatile.Write(ref _key, value);
    }

    /// <summary>The first of the two; null when the feed can be had.</summary>
    public string? Problem => SocketProblem ?? KeyProblem;
}

/// <summary>
/// The AI host's identity as the media core checks it. The key is the AI host's file: the media core never makes it
/// and never waits on its lock, so nothing about it can stop recording. It is read at the start, and again when a token
/// is presented that the key read last does not match, at most every <see cref="RetryEvery"/>: so a key that appears, is
/// replaced (restored from a backup, made again after it was removed) or goes is taken up within seconds, with no restart.
/// An unusable one refuses every token, is said once at Error and stands in the status (<see cref="FeedHealth"/>).
/// </summary>
internal sealed class AiTokenCheck(string keyDirectory, TimeProvider time, FeedHealth health, ILogger logger)
{
    /// <summary>How long the key read last is believed, for a token it does not match, before the file is read again.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private AiIdentity? _identity;
    private long _nextLook;
    private bool _armed;
    private string? _said;

    /// <summary>
    /// True when <paramref name="token"/> is the AI host's token. A token the key read last does not match reads the file
    /// again, unless it was read less than <see cref="RetryEvery"/> ago.
    /// </summary>
    public bool IsAiHost(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        if (Volatile.Read(ref _identity) is { } known && known.IsAiHost(token))
        {
            return true;
        }

        return Look(rateLimited: true) is { } fresh && fresh.IsAiHost(token);
    }

    /// <summary>Reads the key now, whatever the last read: at the start, so that one that cannot be used is in the status at once.</summary>
    public void LookNow() => Look(rateLimited: false);

    private AiIdentity? Look(bool rateLimited)
    {
        lock (_gate)
        {
            long now = time.GetTimestamp();
            if (rateLimited)
            {
                if (_armed && now < _nextLook)
                {
                    return _identity;
                }

                _armed = true;
                _nextLook = now + (long)(RetryEvery.TotalSeconds * time.TimestampFrequency);
            }

            // What the file holds now is the key: one that went or cannot be used any more admits nobody.
            bool loaded = AiIdentity.TryLoad(keyDirectory, out AiIdentity? identity, out string? problem);
            Volatile.Write(ref _identity, loaded ? identity : null);
            health.KeyProblem = problem;
            if (problem is not null && problem != _said)
            {
                HostLog.FeedKeyUnusable(logger, problem);
            }

            _said = problem;
            return _identity;
        }
    }
}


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
/// The composition root of serve mode: the media core as the control plane's partner. It listens on one TLS
/// endpoint on the loopback, HTTP/1.1 and HTTP/2 (the live WebSocket is HTTP/1.1), where it presents the
/// shared identity and accepts only a caller that presents the very same one. It records from its saved configuration at
/// once; the control plane's push comes when it comes, and what it applies is saved again.
/// <para>
/// The container owns and disposes what it makes: the identity (on Windows that removes its private key from the
/// user's key store again), the index, the core and the previews. A test changes single services in <c>configure</c>,
/// which runs after the root's own registrations: the clock, <see cref="MediaCoreOptions"/> (stand-in cameras, stop
/// times) and <see cref="RetentionExecutorOptions"/>. The video endpoints are mapped here.
/// </para>
/// </summary>
public static class ServeHost
{
    /// <summary>The shared identity, in the key directory; the control plane's client reads the same file.</summary>
    public const string IdentityFileName = SharedIdentity.FileName;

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

        // The analysis feed's own endpoint: a Unix socket in a directory for its owner only, HTTP/2 without TLS,
        // and the kernel's word on the peer before HTTP starts: the box's user, and the AI host's process.
        // Recording comes first: a socket that cannot be made, or an AI key that cannot be used, costs the feed and is said
        // (a line at Error, an alert in the status), never the media core. The AI host's key is read, never made, here.
        var feedHealth = new FeedHealth();
        builder.Services.AddSingleton(feedHealth);
        builder.Services.AddSingleton(services => new AiTokenCheck(options.Keys, services.GetRequiredService<TimeProvider>(), feedHealth, services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host")));
        string? feedProblem = null;
        if (options.FeedSocket is { } feedSocket && (feedProblem = PrepareFeedSocket(feedSocket)) is null)
        {
            Func<System.Net.Sockets.Socket, PeerCredentials> read = options.ReadPeer ?? PeerCredentials.Read;
            // Read at the first connection, not here: a /proc that cannot be read refuses peers, it does not stop the start.
            uint? expected = options.ExpectedUid;
            var uid = new Lazy<uint>(() => expected ?? PeerCredentials.CurrentUid());
            Func<int?> pid = options.AiPid ?? (() => PeerCredentials.ReadPidFile(options.AiPidFile));
            builder.Services.AddSingleton(services => new FeedPeerGate(read, uid, pid, services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host")));
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenUnixSocket(feedSocket, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;

                // Connection middleware, before the HTTP stage Kestrel adds last: a refused peer is closed before HTTP/2 starts.
                listen.Use(next => kestrel.ApplicationServices.GetRequiredService<FeedPeerGate>().Wrap(next));
            }));
        }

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

            // Before the core is made, so the first retention pass (which needs the core) already keeps it.
            var eventFootageFile = EventFootageFile.Beside(file, logger);
            EventFootageSet eventFootage = eventFootageFile.Load(out bool eventFootageUnreadable, out IReadOnlyList<DroppedRange> droppedEventFootage);
            if (eventFootageUnreadable)
            {
                HostLog.SavedEventFootageUnreadable(logger, eventFootageFile.FilePath);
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
                    StartEventFootage = eventFootage,
                    StartDroppedEventFootage = droppedEventFootage,

                    // A missing file is no set at all: the control plane's comes at the first connect, and Events only waits for it.
                    StartEventFootageKnown = !eventFootageUnreadable && File.Exists(eventFootageFile.FilePath),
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

        // Live audio for the browsers that cannot play the camera's: one Opus transcode per stream, shared.
        builder.Services.AddSingleton(services => new AudioTranscodes(
            AudioTranscodes.NewOpusEncoder,
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<AudioTranscodes>>(),
            services.GetRequiredService<MediaCore>().Meter));
        builder.Services.AddSingleton(services => new StillReads(services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(new KeyframeAnswers());
        builder.Services.AddSingleton(services =>
        {
            // Talk: a camera's speaker is dialled under the rule every stream is.
            TimeProvider time = services.GetRequiredService<TimeProvider>();
            ILogger talkLog = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
            MediaCore core = services.GetRequiredService<MediaCore>();
            return new TalkLines(TalkLines.Senders(() => core.Services().MayConnectTo, time, talkLog, core.DigestOffers), time, talkLog);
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
                new ServeStart(services.GetRequiredService<SavedAtStart>().Unreadable, services.GetRequiredService<OpenedVolume>().SetAside))
            {
                FeedProblem = () => feedHealth.Problem,
                Journal = services.GetRequiredService<RunJournalService>(),
                AudioTranscodes = services.GetRequiredService<AudioTranscodes>(),
                CameraFootage = retention.DeleteCameraFootageAsync,
            };
        });
        builder.Services.AddSingleton(services =>
        {
            MediaControl control = services.GetRequiredService<MediaControl>();
            return new AnalysisFeeds(
                control.FeedStreamOf,
                services.GetRequiredService<MediaCore>().Meter,
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"),
                services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None,
                options.FeedWriteDeadline,
                control.MainPictureOf);
        });
        builder.Services.AddSingleton(services => new RecordedReads(
            new IndexedRecordings(services.GetRequiredService<SegmentIndex>(), services.GetRequiredService<ISegmentStore>()),
            new GrantedReadPolicy(
                new ReadGrantVerifier(() => ReadGrantKeys.LoadAll(options.Keys), services.GetRequiredService<TimeProvider>()),
                new Tier2CameraPolicy(() => services.GetRequiredService<MediaCore>().Configuration)),
            services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new MediaControlService(
            services.GetRequiredService<MediaControl>(), services.GetRequiredService<AnalysisFeeds>(), services.GetRequiredService<RecordedReads>()));
        builder.Services.AddSingleton(services => new RunJournalService(
            Path.Combine(options.DataDirectory, RunJournalFile.FileName),
            services.GetRequiredService<TimeProvider>(),
            RunJournalService.CurrentVersion(),
            RunJournalService.CurrentBootId(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host")));

        // Before the core: the journal works out the last outage first, and stops after the core so the clean stop can be marked.
        builder.Services.AddHostedService(services => services.GetRequiredService<RunJournalService>());
        builder.Services.AddHostedService<MediaCoreService>();
        configure?.Invoke(builder);

        WebApplication app = builder.Build();

        // Who may call what, before any endpoint: on the feed's socket, only the AI host's identity and only the feed;
        // on the control plane's endpoint, never the feed and never the AI host's identity.
        ILogger gateLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        if (feedProblem is not null)
        {
            feedHealth.SocketProblem = $"the analysis feed's socket {options.FeedSocket} cannot be listened on: {feedProblem}";
            HostLog.FeedSocketUnavailable(gateLogger, options.FeedSocket!, feedProblem);
        }

        // The AI host's key is looked at once now, so that one that cannot be used is in the status from the start.
        AiTokenCheck ai = app.Services.GetRequiredService<AiTokenCheck>();
        ai.LookNow();
        app.Use(async (context, next) =>
        {
            if (FeedCallGate.Refusal(context, ai) is { } refusal)
            {
                HostLog.FeedIdentityRefused(gateLogger, refusal.Endpoint, refusal.Reason);
                context.Response.StatusCode = refusal.Status;
                return;
            }

            await next(context).ConfigureAwait(false);
        });
        app.MapGrpcService<MediaControlService>();

        // The client certificate gates every request on the listener, WebSockets included; the ticket gates each video request.
        app.UseWebSockets();
        MediaEndpoints.Map(app);

        // Read now, so a key directory that cannot be written stops the start (exit 2) instead of the first viewer.
        _ = app.Services.GetRequiredService<MediaTicketSigner>();
        WarnOfOpenSecrets(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), options);
        return app;
    }

    /// <summary>
    /// Runs the host until it is told to stop, and returns once the core has completed its segments and the stop is marked.
    /// </summary>
    public static async Task RunAsync(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Before the run: it disposes the services when it ends.
        MediaCore core = app.Services.GetRequiredService<MediaCore>();
        RunJournalService journal = app.Services.GetRequiredService<RunJournalService>();
        ILogger log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        CancellationToken stopping = app.Lifetime.ApplicationStopping;
        try
        {
            await app.RunAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (stopping.IsCancellationRequested)
        {
            // Told to stop while it still started, or a part of the host failed to stop or took too long: the core still
            // completes its stop. A start that failed is not caught; the caller says why.
            HostLog.StopNotInOrder(log, error);
        }

        // The host waits for its services only so long, and says nothing when it gives up. The core has a budget of its own;
        // without the mark the next start calls this stop unexpected.
        await core.StopAsync().ConfigureAwait(false);
        journal.MarkStopped();
    }

    /// <summary>
    /// Makes the feed socket's directory for its owner only when it is not there, and removes a socket node an earlier process
    /// left there that nobody listens on (<see cref="StaleSocket"/>); a socket another process listens on, or anything there that
    /// is not a socket, is left as it is and costs the feed. A directory that is there and open to others is refused, not
    /// narrowed: it may be a shared one such as <c>/tmp</c>, whose mode is not ours to change.
    /// </summary>
    /// <returns>Null when the socket can be listened on; otherwise why not, for the log.</returns>
    private static string? PrepareFeedSocket(string socketPath)
    {
        // sun_path holds 108 bytes on Linux and 104 elsewhere, the terminating zero included.
        if (System.Text.Encoding.UTF8.GetByteCount(Path.GetFullPath(socketPath)) > MaxSocketPathBytes)
        {
            return $"the path is longer than {MaxSocketPathBytes} bytes, which a Unix socket cannot have";
        }

        try
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(socketPath))!;
            if (!Directory.Exists(directory))
            {
                // The mode goes to every directory the call makes, and only the last one is the socket's.
                if (Path.GetDirectoryName(directory) is { Length: > 0 } parent)
                {
                    Directory.CreateDirectory(parent);
                }

                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(directory);
                }
                else
                {
                    Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            if (KeyFile.IsOpenToOthers(directory))
            {
                return "its directory can be reached by others than its owner: make it for its owner only (chmod 700) or name another with BULLSEYE_MEDIA_FEED_SOCKET";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"its directory cannot be made ({error.GetType().Name})";
        }

        try
        {
            StaleSocket.Clear(socketPath, "BULLSEYE_MEDIA_FEED_SOCKET");
        }
        catch (IOException error)
        {
            return error.Message;
        }
        catch (UnauthorizedAccessException error)
        {
            return $"the old socket there cannot be removed ({error.GetType().Name})";
        }

        // Bound once here and let go, so that a place that takes no socket (a network share, a file system that refuses
        // socket nodes, a path another process holds) is found now, while it costs the feed alone, and not when Kestrel
        // binds every endpoint at once and a failure would stop the media core.
        try
        {
            using (var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                probe.Bind(new UnixDomainSocketEndPoint(socketPath));
            }

            File.Delete(socketPath);
            return null;
        }
        catch (Exception error) when (error is SocketException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException)
        {
            return $"a socket cannot be made there ({error.GetType().Name}: {error.Message})";
        }
    }

    /// <summary>The longest path of a Unix socket, in bytes, on every system the media core runs on.</summary>
    private const int MaxSocketPathBytes = 103;

    /// <summary>On Unix, a key directory or a key file that others may read is said at every start (Windows has no mode to look at).</summary>
    private static void WarnOfOpenSecrets(ILogger logger, ServeOptions options)
    {
        foreach (string path in (string[])[options.Keys, Path.Combine(options.Keys, IdentityFileName), Path.Combine(options.Keys, KeyFileName), Path.Combine(options.Keys, TicketKeyFileName), Path.Combine(options.Keys, AiIdentity.FileName), Path.Combine(options.Keys, ReadGrantKeys.FileName), Path.Combine(options.Keys, ReadGrantKeys.PreviousFileName)])
        {
            if ((File.Exists(path) || Directory.Exists(path)) && KeyFile.IsOpenToOthers(path))
            {
                HostLog.SecretOpenToOthers(logger, path);
            }
        }
    }
}
