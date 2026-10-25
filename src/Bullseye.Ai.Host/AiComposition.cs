using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;
using Bullseye.Security;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The composition root of the AI host in serve mode: Kestrel on the control link (a Unix socket in a directory for its
/// owner only, or, for a remote AI box, a TCP port with mutual TLS), the peer check in front of HTTP, the control host's
/// identity on every call, the service, the result queue and the meter. A test changes single services in
/// <c>configure</c>, which runs after the root's own registrations.
/// </summary>
public static class AiComposition
{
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
            X509Certificate2 identity = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, SharedIdentity.FileName), TimeProvider.System);
            builder.Services.AddSingleton(_ => identity);
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(endpoint, local =>
            {
                local.Protocols = HttpProtocols.Http2;
                local.UseHttps(new HttpsConnectionAdapterOptions
                {
                    ServerCertificate = identity,
                    ClientCertificateMode = ClientCertificateMode.RequireCertificate,
                    ClientCertificateValidation = (presented, _, _) => SharedIdentity.IsSame(identity, presented),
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
        builder.Services.AddSingleton(services => new AiMetrics(services.GetRequiredService<ResultQueue>(), services.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(services => new StartId(GlobalIds.New(services.GetRequiredService<TimeProvider>().GetUtcNow(), RandomNumberGenerator.Create())));
        builder.Services.AddSingleton(services => new AiHostService(
            options.DataDirectory,
            services.GetRequiredService<ResultQueue>(),
            services.GetRequiredService<StartId>().Value,
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host")));
        configure?.Invoke(builder);

        WebApplication app = builder.Build();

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
        AiLog.Starting(logger, startId, listen, savedVersion, savedCameras);
        _ = app.Services.GetRequiredService<AiMetrics>();
        WarnOfOpenSecrets(logger, options);
        return app;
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
        foreach (string path in (string[])[options.Keys, Path.Combine(options.Keys, SharedIdentity.FileName), Path.Combine(options.Keys, AiIdentity.FileName)])
        {
            if ((File.Exists(path) || Directory.Exists(path)) && KeyFile.IsOpenToOthers(path))
            {
                AiLog.SecretOpenToOthers(logger, path);
            }
        }
    }

    private sealed record StartId(string Value);
}
