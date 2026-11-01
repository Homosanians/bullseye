namespace Bullseye.Control.Host.SystemHealth;

/// <summary>The log lines of the system figures' sampler. Each failure is logged once per outage, and its end once.</summary>
internal static partial class SystemSamplerLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Minutes} minutes of system figures kept in {Directory}")]
    public static partial void Loaded(ILogger logger, int minutes, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "The disk that holds {Path} was not found (no mountinfo, or a virtual mount) and the container has no I/O accounting; disk figures are not measured")]
    public static partial void NoDisk(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "The disk that holds {Path} is not a device of the host (a ZFS dataset or a virtual mount); disk figures are measured through the container's I/O accounting, without a busy share")]
    public static partial void ContainerDisk(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core did not give its status; recording figures are empty until it does: {Problem}")]
    public static partial void MediaFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "The media core gives its status again; recording figures resume")]
    public static partial void MediaBack(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host's status could not be read; detection figures are empty until it can: {Problem}")]
    public static partial void AiFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host's status can be read again; detection figures resume")]
    public static partial void AiBack(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A system figures sample failed; sampling goes on: {Problem}")]
    public static partial void SampleFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "System figures are sampled again")]
    public static partial void SampleBack(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The system figures file could not be compacted; it keeps its older minutes until the next try, a day later: {Problem}")]
    public static partial void CompactFailed(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A minute of system figures could not be kept: {Problem}")]
    public static partial void KeepFailed(ILogger logger, string problem);
}
