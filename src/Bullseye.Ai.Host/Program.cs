using System.Net.Sockets;
using System.Security.Cryptography;
using Bullseye.Ai.Host;

// The AI host: the third process of the box. It analyses the sub streams the media core feeds it and answers the control
// host over a local socket. It runs only while the supervisor's marker exists (a camera uses our detector).
//   Bullseye.Ai.Host --serve    the control link, on BULLSEYE_AI_SOCKET (<data>/run/ai.sock) or BULLSEYE_AI_LISTEN (mutual TLS)
//   Bullseye.Ai.Host --health   exit 0 when the control link accepts a connection
// Exit codes: 0 = stopped in order, 1 = the health check failed, 2 = bad arguments or settings, or the process could not start.
const string Usage = """
    usage: Bullseye.Ai.Host --serve
           Bullseye.Ai.Host --health
    --serve listens for the control host on the Unix socket BULLSEYE_AI_SOCKET (default <data>/run/ai.sock), or, for an AI box
    of its own, on the address and port BULLSEYE_AI_LISTEN with mutual TLS. It keeps the last applied configuration in
    BULLSEYE_DATA (/data), with its keys in BULLSEYE_KEY_DIR (<data>/keys).
    """;

if (args is not ["--serve"] and not ["--health"])
{
    Console.Error.WriteLine(Usage);
    return 2;
}

AiHostOptions options;
try
{
    options = AiHostOptions.FromEnvironment(Environment.GetEnvironmentVariable);
}
catch (AiHostOptionsException error)
{
    foreach (string problem in error.Problems)
    {
        Console.Error.WriteLine(problem);
    }

    return 2;
}

if (args is ["--health"])
{
    return await HealthAsync(options).ConfigureAwait(false);
}

WebApplication app;
try
{
    app = AiComposition.Build(options);
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or PlatformNotSupportedException)
{
    Console.Error.WriteLine($"The AI host cannot start: {error.Message}");
    return 2;
}

await using (app.ConfigureAwait(false))
{
    try
    {
        await app.RunAsync().ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
        // The host gave up waiting for the stop; there is nothing of ours to complete.
    }
    catch (IOException error)
    {
        Console.Error.WriteLine($"The AI host cannot listen: {error.Message}");
        return 2;
    }

    return 0;
}

// A connection to the socket is enough: the kernel accepts it before the peer check closes it, so this proves the listener is up.
static async Task<int> HealthAsync(AiHostOptions options)
{
    if (options.TcpListen is not null)
    {
        using var tcp = new TcpClient();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await tcp.ConnectAsync(options.TcpListen, timeout.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException)
        {
            return 1;
        }
    }

    using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(options.Socket), timeout.Token).ConfigureAwait(false);
        return 0;
    }
    catch (Exception error) when (error is SocketException or OperationCanceledException)
    {
        return 1;
    }
}
