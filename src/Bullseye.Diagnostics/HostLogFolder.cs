namespace Bullseye.Diagnostics;

/// <summary>
/// Where the processes of Bullseye keep their log files: <c>&lt;data&gt;/logs</c>, one <c>&lt;source&gt;.jsonl</c> per process,
/// and the runtime's crash reports and dumps in its <c>crash/</c> folder. The supervisor (deploy/supervisor.sh) and the
/// image's crash-dump setting (Dockerfile) name the same two folders.
/// </summary>
public static class HostLogFolder
{
    /// <summary>The folder of the data directory the log files are in.</summary>
    public const string Name = "logs";

    /// <summary>The folder of the logs folder the crash reports and dumps are in.</summary>
    public const string Crash = "crash";

    /// <summary>The logs folder of a data directory.</summary>
    public static string In(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        return Path.Combine(dataDirectory, Name);
    }
}
