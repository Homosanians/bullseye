using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// Every log line of the AI host's own code. EventIds start at 1. No line is written per frame or per packet, and
/// none names a camera address or a login: the AI host never holds one.
/// </summary>
internal static partial class AiLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "AI host {StartId} starting on {Listen}; saved configuration version {Version} with {Cameras} camera(s)")]
    public static partial void Starting(ILogger logger, string startId, string listen, long version, int cameras);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The saved analysis configuration {Path} cannot be read and is not used; the control host sends it again")]
    public static partial void SavedConfigurationUnreadable(ILogger logger, string path);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Applied analysis configuration version {Version}: {Cameras} camera(s), model {Model}")]
    public static partial void Applied(ILogger logger, long version, int cameras, string model);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "The analysis configuration version {Version} could not be saved and runs unsaved: {Reason}")]
    public static partial void SaveFailed(ILogger logger, long version, string reason);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "A connection to the control link was refused before HTTP: {Reason}")]
    public static partial void PeerRefused(ILogger logger, string reason);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "A call to the control link was refused: it did not present the control host's identity")]
    public static partial void IdentityRefused(ILogger logger);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "A new watcher of results ends the previous one")]
    public static partial void WatcherReplaced(ILogger logger);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "The key file or directory {Path} can be read by others than its owner")]
    public static partial void SecretOpenToOthers(ILogger logger, string path);

    [LoggerMessage(EventId = 10, Level = LogLevel.Debug, Message = "Trigger for a camera until {Until} ignored: tier 1 is not built yet")]
    public static partial void TriggerIgnored(ILogger logger, long until);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "The analysis feed call to the media core is open")]
    public static partial void FeedOpened(ILogger logger);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "The analysis feed call to the media core ended: {Reason}")]
    public static partial void FeedCallFailed(ILogger logger, string reason);

    [LoggerMessage(EventId = 13, Level = LogLevel.Debug, Message = "The analysis feed call is opened again in {DelayMs} ms")]
    public static partial void FeedReopening(ILogger logger, long delayMs);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Camera {Camera} fell {Packets} packets behind in the AI host; its packets are dropped until its next keyframe")]
    public static partial void FeedCameraBehind(ILogger logger, string camera, int packets);

    [LoggerMessage(EventId = 15, Level = LogLevel.Information, Message = "The media core ended the feed of camera {Camera}: {Reason}")]
    public static partial void FeedCameraEnded(ILogger logger, string camera, string reason);

    [LoggerMessage(EventId = 16, Level = LogLevel.Warning, Message = "The decoder of camera {Camera} did not open for {Codec}; its frames are not analysed until the next format: {Reason}")]
    public static partial void DecoderOpenFailed(ILogger logger, string camera, string codec, string reason);

    [LoggerMessage(EventId = 17, Level = LogLevel.Error, Message = "The decoding of camera {Camera} stopped on {Error}; the other cameras go on: {Reason}")]
    public static partial void DecodingFailed(ILogger logger, string camera, string error, string reason);
}
