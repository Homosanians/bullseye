using System.Net;
using Bullseye.Security;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>Settings of the AI host that cannot be used; the process exits 2.</summary>
public sealed class AiHostOptionsException(IReadOnlyList<string> problems) : Exception(string.Join(" ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>What the AI host is started with. Everything comes from environment variables.</summary>
public sealed record AiHostOptions
{
    /// <summary><c>BULLSEYE_DATA</c>: where the saved configuration lives. Default <c>/data</c>.</summary>
    public string DataDirectory { get; init; } = "/data";

    /// <summary><c>BULLSEYE_KEY_DIR</c>: where the key files and the shared identity live. Default: <c>keys</c> under the data directory.</summary>
    public string? KeyDirectory { get; init; }

    /// <summary><c>BULLSEYE_AI_SOCKET</c>: the Unix socket of the control link. Default <c>&lt;data&gt;/run/ai.sock</c>.</summary>
    public string? SocketPath { get; init; }

    /// <summary>
    /// <c>BULLSEYE_AI_LISTEN</c>: an address and port to listen on instead of the socket, with mutual TLS (a remote AI box).
    /// Null: the socket.
    /// </summary>
    public IPEndPoint? TcpListen { get; init; }

    /// <summary><c>BULLSEYE_AI_CONTROL_PID_FILE</c>: the supervisor's pid file of the control plane. Default <c>/tmp/bullseye-control.pid</c>.</summary>
    public string ControlPidFile { get; init; } = "/tmp/bullseye-control.pid";

    /// <summary><c>BULLSEYE_LOG_LEVEL</c>: the default log level. Default Information.</summary>
    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary>The control plane's process id for the peer check: read from the pid file on every connection when null (a test names one).</summary>
    public Func<int?>? ControlPid { get; init; }

    /// <summary>How a peer's credentials are read: <see cref="PeerCredentials.Read"/> when null. A test names another to run where the kernel cannot tell.</summary>
    internal Func<System.Net.Sockets.Socket, PeerCredentials>? ReadPeer { get; init; }

    /// <summary>The user the peer must be: this process's own when null.</summary>
    internal uint? ExpectedUid { get; init; }

    public string Keys => KeyDirectory ?? Path.Combine(DataDirectory, "keys");

    public string Socket => SocketPath ?? Path.Combine(DataDirectory, "run", "ai.sock");

    /// <exception cref="AiHostOptionsException">A variable is set to something that cannot be used.</exception>
    public static AiHostOptions FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? Value(string name) => environment(name) is { Length: > 0 } value ? value : null;
        var defaults = new AiHostOptions();
        var problems = new List<string>();

        IPEndPoint? listen = null;
        if (Value("BULLSEYE_AI_LISTEN") is { } listenText)
        {
            if (!IPEndPoint.TryParse(listenText, out listen))
            {
                problems.Add("BULLSEYE_AI_LISTEN must be an address and port, such as 0.0.0.0:7444.");
            }
        }

        LogLevel level = defaults.LogLevel;
        if (Value("BULLSEYE_LOG_LEVEL") is { } levelText)
        {
            if (Enum.GetNames<LogLevel>().FirstOrDefault(name => string.Equals(name, levelText, StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                level = Enum.Parse<LogLevel>(name);
            }
            else
            {
                problems.Add($"BULLSEYE_LOG_LEVEL must be one of {string.Join(", ", Enum.GetNames<LogLevel>())}.");
            }
        }

        if (problems.Count > 0)
        {
            throw new AiHostOptionsException(problems);
        }

        return defaults with
        {
            DataDirectory = Value("BULLSEYE_DATA") ?? defaults.DataDirectory,
            KeyDirectory = Value("BULLSEYE_KEY_DIR"),
            SocketPath = Value("BULLSEYE_AI_SOCKET"),
            TcpListen = listen,
            ControlPidFile = Value("BULLSEYE_AI_CONTROL_PID_FILE") ?? defaults.ControlPidFile,
            LogLevel = level,
        };
    }
}
