using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// The probe's own log lines. Every line is written through the scrubbing writer, so a
/// reason that quotes a host comes out with the camera's name in its place. The stream
/// address is logged at Debug only, and only after <c>SecretRedactor.RedactAddress</c>.
/// </summary>
internal static partial class ProbeLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Label}: {Count} profile(s)")]
    public static partial void Profiles(ILogger logger, string label, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Watching {Profile} at {Address}")]
    public static partial void Watching(ILogger logger, string profile, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}: {Reason}")]
    public static partial void CameraFailed(ILogger logger, string label, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}: the probe of this camera stopped on an unexpected {Error}: {Reason}")]
    public static partial void CameraCrashed(ILogger logger, string label, string error, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}, {Profile}: the stream ended by itself ({Reason}). {Detail}")]
    public static partial void StreamFailed(ILogger logger, string label, string profile, string reason, string detail);
}
