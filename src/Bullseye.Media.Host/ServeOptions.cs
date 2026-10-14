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

    public string Keys => KeyDirectory ?? Path.Combine(DataDirectory, "keys");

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
            ListenAddress = listen,
            LogLevel = level,
        };
    }
}
