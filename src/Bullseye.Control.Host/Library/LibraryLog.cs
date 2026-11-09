namespace Bullseye.Control.Host.Library;

/// <summary>The model library's log lines. None names a file's path or a download's address.</summary>
internal static partial class LibraryLog
{
    /// <summary>The library's category.</summary>
    public const string Category = "Bullseye.Control.Models";

    [LoggerMessage(Level = LogLevel.Information, Message = "The download of the model {Model} ended: {Outcome}")]
    public static partial void Downloaded(ILogger logger, string model, string outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "The model {Model} was sent to the AI host")]
    public static partial void Sent(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI host did not take the model {Model}: {Reason}")]
    public static partial void NotTaken(ILogger logger, string model, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "The model {Model} was taken out of the AI host's cache")]
    public static partial void Taken(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host's models were not brought up to date: {Reason}")]
    public static partial void SyncFailed(ILogger logger, Type reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The download of the model {Model} failed unexpectedly: {Error}")]
    public static partial void DownloadFailed(ILogger logger, string model, string error);
}
