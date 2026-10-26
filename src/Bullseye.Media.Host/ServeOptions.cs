using System.Net;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>Settings of serve mode that cannot be used; the process exits 2.</summary>
public sealed class ServeOptionsException(IReadOnlyList<string> problems)
    : Exception(string.Join(" ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>What the media core is started with in serve mode. Everything comes from environment variables.</summary>
public sealed record ServeOptions
{
    /// <summary><c>BULLSEYE_RECORDINGS</c>: the recordings location. Default <c>/recordings</c>.</summary>
    public string RecordingsRoot { get; init; } = "/recordings";

    /// <summary><c>BULLSEYE_DATA</c>: where the saved configuration lives. Default <c>/data</c>.</summary>
    public string DataDirectory { get; init; } = "/data";

    /// <summary><c>BULLSEYE_KEY_DIR</c>: where the key files and the shared identity live. Default: <c>keys</c> under the data directory.</summary>
    public string? KeyDirectory { get; init; }

    /// <summary>
    /// <c>BULLSEYE_MEDIA_LISTEN</c>: where the control plane reaches this process, an address and port on the loopback.
    /// Default <c>127.0.0.1:7443</c>. Port 0 takes a free one (tests).
    /// </summary>
    public IPEndPoint ListenAddress { get; init; } = new(IPAddress.Loopback, 7443);

    /// <summary><c>BULLSEYE_LOG_LEVEL</c>: the default log level, a name of <see cref="Microsoft.Extensions.Logging.LogLevel"/>. Default Information.</summary>
    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary>
    /// <c>BULLSEYE_MEDIA_FEED_SOCKET</c>: the Unix socket of the analysis feed (Phase 1d, D3), which the AI host dials. Default
    /// <c>&lt;data&gt;/run/media-feed.sock</c> on Linux; elsewhere none unless it is set, since the peer can be checked on Linux
    /// only. <c>off</c> listens on none.
    /// </summary>
    public string? FeedSocketPath { get; init; }

    /// <summary>Whether <see cref="FeedSocketPath"/> said <c>off</c>.</summary>
    public bool FeedSocketOff { get; init; }

    /// <summary><c>BULLSEYE_MEDIA_AI_PID_FILE</c>: the supervisor's pid file of the AI host. Default <c>/tmp/bullseye-ai.pid</c> (deploy/supervisor.sh).</summary>
    public string AiPidFile { get; init; } = "/tmp/bullseye-ai.pid";

    /// <summary>How a peer's credentials are read: <see cref="Security.PeerCredentials.Read"/> when null. A test names another to run where the kernel cannot tell.</summary>
    internal Func<System.Net.Sockets.Socket, Security.PeerCredentials>? ReadPeer { get; init; }

    /// <summary>The user the AI host must run as; this process's own when null (one user in the container).</summary>
    internal uint? ExpectedUid { get; init; }

    /// <summary>The AI host's process id; read from <see cref="AiPidFile"/> at every connection when null.</summary>
    internal Func<int?>? AiPid { get; init; }

    /// <summary>How long one batch of the feed may take to be written before its call is ended; <see cref="AnalysisFeeds.DefaultWriteDeadline"/> when null. A test shortens it.</summary>
    internal TimeSpan? FeedWriteDeadline { get; init; }

    public string Keys => KeyDirectory ?? Path.Combine(DataDirectory, "keys");

    /// <summary>The feed's socket, or null for none.</summary>
    public string? FeedSocket => FeedSocketOff ? null : FeedSocketPath ?? (OperatingSystem.IsLinux() ? Path.Combine(DataDirectory, "run", "media-feed.sock") : null);

    /// <exception cref="ServeOptionsException">A variable is set to something that cannot be used.</exception>
    public static ServeOptions FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? Value(string name) => environment(name) is { Length: > 0 } value ? value : null;
        var defaults = new ServeOptions();
        var problems = new List<string>();

        IPEndPoint listen = defaults.ListenAddress;
        if (Value("BULLSEYE_MEDIA_LISTEN") is { } listenText)
        {
            // Loopback only, as the control plane's client (D2): the pinned identity is the protection, the loopback its second wall.
            if (IPEndPoint.TryParse(listenText, out IPEndPoint? parsed) && IPAddress.IsLoopback(parsed.Address))
            {
                listen = parsed;
            }
            else
            {
                problems.Add("BULLSEYE_MEDIA_LISTEN must be an address and port on the loopback, such as 127.0.0.1:7443.");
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
            throw new ServeOptionsException(problems);
        }

        return defaults with
        {
            RecordingsRoot = Value("BULLSEYE_RECORDINGS") ?? defaults.RecordingsRoot,
            DataDirectory = Value("BULLSEYE_DATA") ?? defaults.DataDirectory,
            KeyDirectory = Value("BULLSEYE_KEY_DIR"),
            FeedSocketPath = Value("BULLSEYE_MEDIA_FEED_SOCKET") is { } feed && !string.Equals(feed, "off", StringComparison.OrdinalIgnoreCase) ? feed : null,
            FeedSocketOff = string.Equals(Value("BULLSEYE_MEDIA_FEED_SOCKET"), "off", StringComparison.OrdinalIgnoreCase),
            AiPidFile = Value("BULLSEYE_MEDIA_AI_PID_FILE") ?? defaults.AiPidFile,
            ListenAddress = listen,
            LogLevel = level,
        };
    }
}
