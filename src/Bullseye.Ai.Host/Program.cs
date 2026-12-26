using System.Net.Sockets;
using System.Security.Cryptography;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Bench;

// The AI host: the third process of the box. It analyses the sub streams the media core feeds it and answers the control
// host over a local socket. It runs only while the supervisor's marker exists (a camera uses our detector).
//   Bullseye.Ai.Host --serve    the control link, on BULLSEYE_AI_SOCKET (<data>/run/ai.sock) or BULLSEYE_AI_LISTEN (mutual TLS)
//   Bullseye.Ai.Host --health   exit 0 when the control link accepts a connection
//   Bullseye.Ai.Host --self-test  one inference with the built-in default model on the CPU; prints the model and the device
//   Bullseye.Ai.Host --bench-analysis ...  the plate module's memory and time figures over a clip (Bench/AnalysisBench.cs)
// Exit codes: 0 = stopped in order or passed, 1 = the health check, the self-test or a bench job failed, 2 = bad arguments or
// settings, or the process could not start.
const string Usage = """
    usage: Bullseye.Ai.Host --serve
           Bullseye.Ai.Host --health
           Bullseye.Ai.Host --self-test
           Bullseye.Ai.Host --bench-analysis --clip <file> --models <dir> [...]
    --serve listens for the control host on the Unix socket BULLSEYE_AI_SOCKET (default <data>/run/ai.sock), or, for an AI box
    of its own, on the address and port BULLSEYE_AI_LISTEN with mutual TLS. It keeps the last applied configuration in
    BULLSEYE_DATA (/data), with its keys in BULLSEYE_KEY_DIR (<data>/keys).
    --self-test loads the default model of BULLSEYE_AI_MODELS on ONNX Runtime's CPU execution provider and runs it once.
    --bench-analysis needs no settings and writes nothing; its own usage comes with a wrong argument.
    """;

// The bench reads only its arguments: it is decided before the settings, so it never touches the data directory.
if (args is ["--bench-analysis", .. var bench])
{
    if (AnalysisBench.Parse(bench, Console.Error) is not { } benchOptions)
    {
        Console.Error.WriteLine(AnalysisBench.Usage);
        return 2;
    }

    return await AnalysisBench.RunAsync(benchOptions, Console.Out, Console.Error).ConfigureAwait(false);
}

if (args is not ["--serve"] and not ["--health"] and not ["--self-test"])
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

if (args is ["--self-test"])
{
    return SelfTest.Run(options, Console.Out, Console.Error, TimeProvider.System);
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
    // Before the run: it disposes the services when it ends.
    ILogger log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Ai.Host");
    CancellationToken stopping = app.Lifetime.ApplicationStopping;
    try
    {
        await app.RunAsync().ConfigureAwait(false);
    }
    catch (Exception error) when (error is OperationCanceledException || stopping.IsCancellationRequested)
    {
        // The host gave up waiting for the stop, or a part of it failed to stop; there is nothing of ours to complete.
        AiLog.StopNotInOrder(log, error);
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
