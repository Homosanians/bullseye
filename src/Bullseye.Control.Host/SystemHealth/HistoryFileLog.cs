namespace Bullseye.Control.Host.SystemHealth;

/// <summary>The log lines of the system figures' history file.</summary>
internal static partial class HistoryFileLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "System figures could not be added to {Path}; charts will lose these minutes after a restart until writing works again: {Problem}")]
    public static partial void AppendFailed(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "System figures can be written to {Path} again")]
    public static partial void AppendRecovered(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} ended in a damaged record; kept the {Records} records before it and cut the rest")]
    public static partial void TailCut(ILogger logger, string path, int records);

    [LoggerMessage(Level = LogLevel.Warning, Message = "System figures could not be read from {Path}: {Problem}")]
    public static partial void LoadFailed(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} could not be compacted; it keeps its older records until the next try: {Problem}")]
    public static partial void CompactFailed(ILogger logger, string path, string problem);
}
