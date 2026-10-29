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
    bool Encoders,
    IReadOnlyList<string> DebugCameras,
    IReadOnlyList<string> Addresses,
    string? Problem)
{
    public const string Usage = "usage: cameraprobe [events|encoders] [--audio] [--talk-read] [--verbose] [--show-hosts] [--debug-camera <index|host>] [address ...]";

    /// <summary>An IP address, a name with a dot, or a URL. A bare word is a mistyped mode, not a host.</summary>
    private static bool LooksLikeAddress(string argument) => argument.AsSpan().IndexOfAny('.', ':', '/') >= 0;

    /// <summary>
    /// True for <c>cameraprobe events</c>: instead of watching streams, list the topics each camera says it sends, listen for about
    /// half a minute for what it does send, and print topic paths and item names only. For filling in the topic map.
    /// </summary>
    public bool Events { get; init; }

    /// <summary>
    /// True for <c>--audio</c> (Phase 1e, V8): instead of watching streams, print each camera's ONVIF audio sources, audio encoder
    /// configurations and options, audio outputs, and each stream's SDP audio lines. Encodings and counts only.
    /// </summary>
    public bool Audio { get; init; }

    /// <summary>
    /// True for <c>--talk-read</c> (Phase 1e, V10): instead of watching streams, read a Dahua camera's
    /// <c>devAudioOutput.cgi?action=getCollect</c> and print the status code and the reply's numeric fields. Nothing is played.
    /// </summary>
    public bool TalkRead { get; init; }

    public static ProbeOptions Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        bool verbose = false, showHosts = false, help = false, encoders = false, events = false, audio = false, talkRead = false;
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
                case "--audio":
                    audio = true;
                    break;
                case "--talk-read":
                    talkRead = true;
                    break;
                case "encoders" when i == 0:
                    encoders = true;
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
                    if (!argument.StartsWith('-') && !LooksLikeAddress(argument))
                    {
                        problem ??= $"Argument {i + 1} is neither a mode this tool knows (events, encoders; the mode comes first) nor a camera's address.";
                    }
                    else if (argument.StartsWith('-'))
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

        if (audio && talkRead)
        {
            problem ??= "--audio and --talk-read are two runs; give one of them.";
        }

        return new ProbeOptions(verbose, showHosts, help, encoders, debugCameras, addresses, problem) { Events = events, Audio = audio, TalkRead = talkRead };
    }
}
