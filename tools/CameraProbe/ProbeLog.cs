using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// The probe's own log lines. What they say about a failure at Warning is fixed wording
/// with at most a code or a number. A camera's or a library's own words are logged at
/// Debug only, so only under <c>--debug-camera</c>. Every text value handed to these
/// methods has been through <see cref="HostScrubber.Untrusted"/> or is fixed wording: the
/// lines of this category are written as composed.
/// </summary>
internal static partial class ProbeLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Label}: {Count} profile(s)")]
    public static partial void Profiles(ILogger logger, string label, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Watching {Profile} at {Address}")]
    public static partial void Watching(ILogger logger, string profile, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}: {Reason}")]
    public static partial void CameraFailed(ILogger logger, string label, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}, {Profile}: {Reason}")]
    public static partial void StreamFailed(ILogger logger, string label, string profile, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Label}: {What} in the camera's or the library's own words: {Text}")]
    public static partial void OwnWords(ILogger logger, string label, string what, string text);
}
