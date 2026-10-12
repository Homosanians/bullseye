using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

internal static partial class ProbeLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{Label}: {Count} profile(s)")]
    public static partial void Profiles(ILogger logger, string label, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Probing {Profile} at {Address}")]
    public static partial void Probing(ILogger logger, string profile, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Label}: {Reason}")]
    public static partial void CameraFailed(ILogger logger, string label, string reason);
}
