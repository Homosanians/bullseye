using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Security;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The AI host's control link as a process serves it. Over a Unix socket: a real Kestrel on a socket in a directory made for
/// its owner only, the peer gate in front of HTTP, the identity check on every call. Or, as a remote AI box would be reached,
/// over TCP with mutual TLS. The control host's side is a gRPC client. This file is compiled into the unit tests and into the
/// component tests (Linux, where the kernel reports the peer for real).
/// </summary>
internal sealed class AiLinkRig : IAsyncDisposable
{
    private readonly GrpcChannel _channel;
    private readonly X509Certificate2? _clientCertificate;

    private AiLinkRig(string root, WebApplication app, GrpcChannel channel, string controlToken, X509Certificate2? clientCertificate)
    {
        Root = root;
        App = app;
        _channel = channel;
        ControlToken = controlToken;
        _clientCertificate = clientCertificate;
    }

    public string Root { get; }

    public WebApplication App { get; }

    public string ControlToken { get; }

    public string SocketPath => Path.Combine(Root, "run", "ai.sock");

    public string Keys => Path.Combine(Root, "keys");

    public string Data => Path.Combine(Root, "data");

    /// <summary>
    /// Whether a Unix socket can be connected to on this machine. A development machine can refuse it (some Windows set-ups do);
    /// the tests that need one are skipped there with this reason, and run where the CI runs.
    /// </summary>
    public static string? UnixSocketSkipReason { get; } = ProbeUnixSockets();

    /// <param name="readPeer">How the kernel is asked who the peer is; the real <c>SO_PEERCRED</c> when null.</param>
    /// <param name="uid">The user the peer must be; this process's own when null.</param>
    /// <param name="controlPid">The control plane's process id; this process's when null.</param>
    /// <param name="prepareSocket">Runs on the socket's path before the host starts: a test leaves something of its own there.</param>
    public static async Task<AiLinkRig> StartAsync(Func<Socket, PeerCredentials>? readPeer = null, uint? uid = null, Func<int?>? controlPid = null, Action<string>? prepareSocket = null)
    {
        string root = NewRoot();
        var options = Options(root) with
        {
            SocketPath = Path.Combine(root, "run", "ai.sock"),
            ReadPeer = readPeer,
            ExpectedUid = uid,
            ControlPid = controlPid ?? (() => Environment.ProcessId),
        };
        prepareSocket?.Invoke(options.Socket);
        WebApplication app = AiComposition.Build(options, console: TextWriter.Null);
        await app.StartAsync().ConfigureAwait(false);

        string token = SharedIdentity.ControlToken(Path.Combine(options.Keys, SharedIdentity.FileName), TimeProvider.System);
        string socket = options.Socket;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellation) =>
            {
                var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await client.ConnectAsync(new UnixDomainSocketEndPoint(socket), cancellation).ConfigureAwait(false);
                    return new NetworkStream(client, ownsSocket: true);
                }
                catch
                {
                    client.Dispose();
                    throw;
                }
            },
        };
        GrpcChannel channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        return new AiLinkRig(root, app, channel, token, null);
    }

    /// <summary>The link of a remote AI box: a loopback TCP port with mutual TLS, the client presenting the shared identity.</summary>
    /// <param name="prepareKeys">Runs on the key directory before the host starts: a test puts files of its own there.</param>
    /// <param name="configure">Changes to the AI host's builder (<see cref="AiComposition.Build"/>'s seam).</param>
    public static async Task<AiLinkRig> StartTcpAsync(Action<string>? prepareKeys = null, Action<WebApplicationBuilder>? configure = null)
    {
        string root = NewRoot();
        var options = Options(root) with { TcpListen = new IPEndPoint(IPAddress.Loopback, 0) };
        Directory.CreateDirectory(options.Keys);
        prepareKeys?.Invoke(options.Keys);
        WebApplication app = AiComposition.Build(options, configure, console: TextWriter.Null);
        await app.StartAsync().ConfigureAwait(false);

        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        string identityFile = Path.Combine(options.Keys, SharedIdentity.FileName);
        X509Certificate2 identity = SharedIdentity.LoadOrCreate(identityFile, TimeProvider.System);

        // The AI host's own certificate, pinned by its public part as the control host pins it.
        X509Certificate2 pin = AiIdentity.LoadPin(options.Keys) ?? throw new InvalidOperationException("The AI host wrote no certificate to pin.");
        var handler = new SocketsHttpHandler();
        handler.SslOptions.ClientCertificates = [identity];
        AiLinkRig? made = null;
        handler.SslOptions.RemoteCertificateValidationCallback = (_, presented, _, _) =>
        {
            if (made is not null && presented is not null)
            {
                made.PresentedCertificate = X509CertificateLoader.LoadCertificate(presented.GetRawCertData());
            }

            return SharedIdentity.IsSame(pin, presented);
        };
        GrpcChannel channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        made = new AiLinkRig(root, app, channel, SharedIdentity.ControlToken(identityFile, TimeProvider.System), identity) { Pin = pin };
        return made;
    }

    /// <summary>
    /// Leaves at <paramref name="path"/> the socket node of a process that ended without removing it: a socket file nobody
    /// listens on. A socket of this process unlinks its own path when disposed, so it is bound beside the path and renamed onto
    /// it; the rename keeps the node, which then outlives the socket. The directory is made for its owner only when not there.
    /// </summary>
    public static void LeaveStaleSocket(string path)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        string beside = Path.Combine(directory, "b-" + Guid.NewGuid().ToString("N")[..6] + ".sock");
        using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            socket.Bind(new UnixDomainSocketEndPoint(beside));
            socket.Listen(1);
            File.Move(beside, path);
        }

        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The stale socket at {path} did not outlive its socket; the test cannot make one here.");
        }
    }

    /// <summary>The AI host's certificate as the client pins it (TCP only).</summary>
    public X509Certificate2? Pin { get; private init; }

    /// <summary>The certificate the server presented in the last handshake (TCP only).</summary>
    public X509Certificate2? PresentedCertificate { get; private set; }

    public AiHostControl.AiHostControlClient Client() => new(_channel);

    /// <summary>The metadata of a call that presents <paramref name="token"/> as the control host's identity (the right one when null).</summary>
    public Metadata Identity(string? token = null) => new() { { "authorization", "Bearer " + (token ?? ControlToken) } };

    /// <summary>
    /// Connects to the socket and speaks the first bytes of HTTP/2. A server that took the connection would answer with its
    /// settings at once; one that closed it before HTTP started answers nothing. True when nothing came back.
    /// </summary>
    public async Task<bool> IsClosedBeforeHttpAsync()
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), timeout.Token).ConfigureAwait(false);
        try
        {
            await socket.SendAsync("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8.ToArray(), timeout.Token).ConfigureAwait(false);
            byte[] answer = new byte[64];
            int read = await socket.ReceiveAsync(answer, timeout.Token).ConfigureAwait(false);
            return read == 0;
        }
        catch (SocketException)
        {
            // Reset by the server: closed too.
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Dispose();
        _clientCertificate?.Dispose();
        Pin?.Dispose();
        PresentedCertificate?.Dispose();
        await App.StopAsync().ConfigureAwait(false);
        await App.DisposeAsync().ConfigureAwait(false);
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A temporary folder that stays is cleaned later.
        }
    }

    private static string NewRoot()
    {
        // Short: a Unix socket's path is limited to about 100 characters.
        string root = Path.Combine(Path.GetTempPath(), "bl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static AiHostOptions Options(string root) => new()
    {
        DataDirectory = Path.Combine(root, "data"),
        KeyDirectory = Path.Combine(root, "keys"),
        LogLevel = Microsoft.Extensions.Logging.LogLevel.Warning,
    };

    private static string? ProbeUnixSockets()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bl-probe-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "p.sock");
            using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            server.Bind(new UnixDomainSocketEndPoint(path));
            server.Listen(1);
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(path));
            return null;
        }
        catch (Exception error) when (error is SocketException or IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return $"A Unix domain socket cannot be connected to on this machine ({error.GetType().Name}); the CI's Linux runs this test.";
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Cleaned later.
            }
        }
    }
}

/// <summary>A test that needs a Unix socket to connect to, skipped with the reason where the machine cannot.</summary>
internal sealed class UnixSocketFactAttribute : FactAttribute
{
    public UnixSocketFactAttribute()
    {
        Skip = AiLinkRig.UnixSocketSkipReason;
    }
}
