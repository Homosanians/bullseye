namespace Bullseye.Control.Host.AiLoad;

/// <summary>The AI load's log lines. Each failure is logged once until it ends, and its end once.</summary>
internal static partial class AiLoadLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI load history {Path} could not be written; the figures go on in memory: {Problem}")]
    public static partial void RingFailed(ILogger logger, string path, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI load history {Path} is written again")]
    public static partial void RingBack(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI load keeps at most {Cap} series; {Key} and any later one are not kept")]
    public static partial void SeriesNotKept(ILogger logger, string key, int cap);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An AI load series key is longer than {Bytes} bytes and is not kept: {Key}")]
    public static partial void KeyTooLong(ILogger logger, string key, int bytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Module {Module} sent figures the AI load does not keep: {Count} dropped (undeclared, not a finite number, too large, or sooner than 10 s after the last)")]
    public static partial void FiguresDropped(ILogger logger, string module, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The second look at skipped moments could not be read for the AI load; its figures wait for the next sample: {Problem}")]
    public static partial void RecheckFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An AI load sample failed; the next one tries again: {Problem}")]
    public static partial void SampleFailed(ILogger logger, string problem);
}
