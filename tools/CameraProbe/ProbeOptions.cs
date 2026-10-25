namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// The command line, read. <paramref name="DebugCameras"/> are the values of
/// <c>--debug-camera</c> as typed: an index or a host, resolved once the cameras are known.
/// <paramref name="Problem"/> says what is wrong with the command line, without repeating
/// any of it, and is null when nothing is.
/// </summary>
public sealed record ProbeOptions(
    bool Verbose,
    bool ShowHosts,
    bool Help,
    IReadOnlyList<string> DebugCameras,
    IReadOnlyList<string> Addresses,
    string? Problem)
{
    public const string Usage = "usage: cameraprobe [events] [--verbose] [--show-hosts] [--debug-camera <index|host>] [address ...]";

    /// <summary>
    /// True for <c>cameraprobe events</c>: instead of watching streams, list the topics each camera says it sends, listen for about
    /// half a minute for what it does send, and print topic paths and item names only. For filling in the topic map.
    /// </summary>
    public bool Events { get; init; }

    public static ProbeOptions Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        bool verbose = false, showHosts = false, help = false, events = false;
        var debugCameras = new List<string>();
        var addresses = new List<string>();
        string? problem = null;

        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            switch (argument)
            {
                case "events" when i == 0:
                    events = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "--show-hosts":
                    showHosts = true;
                    break;
                case "--help" or "-h":
                    help = true;
                    break;
                case "--debug-camera" when i + 1 < arguments.Count:
                    debugCameras.Add(arguments[++i]);
                    break;
                case "--debug-camera":
                    problem ??= "--debug-camera needs a camera's index or host after it.";
                    break;
                default:
                    if (argument.StartsWith('-'))
                    {
                        // Not repeated: a mistyped argument can be anything, an address included.
                        problem ??= $"Argument {i + 1} is not an option this tool knows.";
                    }
                    else
                    {
                        addresses.Add(argument);
                    }

                    break;
            }
        }

        return new ProbeOptions(verbose, showHosts, help, debugCameras, addresses, problem) { Events = events };
    }
}
