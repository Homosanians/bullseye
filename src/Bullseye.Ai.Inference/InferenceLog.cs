using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Inference;

/// <summary>The detector's log lines. None is written per frame: inference times are a histogram (Global Constraints).</summary>
internal static partial class InferenceLog
{
    [LoggerMessage(EventId = 9001, Level = LogLevel.Warning, Message = "The model entry {Model} is refused: {Reason}")]
    public static partial void ModelRefused(ILogger logger, string model, string reason);

    [LoggerMessage(EventId = 9002, Level = LogLevel.Warning, Message = "The model {Model} cannot run on {Device}, so the next device is tried: {Reason}")]
    public static partial void DeviceRefused(ILogger logger, string model, string device, string reason);

    [LoggerMessage(EventId = 9003, Level = LogLevel.Information, Message = "The model {Model} {Version} of the {Family} family is loaded on {Device} in {LoadMilliseconds} ms")]
    public static partial void ModelLoaded(ILogger logger, string model, string version, string family, string device, long loadMilliseconds);

    [LoggerMessage(EventId = 9004, Level = LogLevel.Warning, Message = "The model {Model} runs on {Device}, not on the first device of the order, {Preferred}")]
    public static partial void FellBack(ILogger logger, string model, string device, string preferred);

    [LoggerMessage(EventId = 9006, Level = LogLevel.Debug, Message = "The model {Model} cannot run on {Device} again: {Reason}")]
    public static partial void DeviceRefusedAgain(ILogger logger, string model, string device, string reason);

    [LoggerMessage(EventId = 9007, Level = LogLevel.Debug, Message = "The model {Model} runs on {Device} again")]
    public static partial void FellBackAgain(ILogger logger, string model, string device);

    [LoggerMessage(EventId = 9008, Level = LogLevel.Warning, Message = "The optional model {Model} is left out, and its work skipped: {Reason}")]
    public static partial void OptionalModelLeftOut(ILogger logger, string model, string reason);

    [LoggerMessage(EventId = 9009, Level = LogLevel.Warning, Message = "The face detector {Model} is a fixed-size export: an uploaded photo's faces are not counted again at {Side} px, so a small face in the background may go uncounted")]
    public static partial void PhotoRecountOff(ILogger logger, string model, int side);

    [LoggerMessage(EventId = 9005, Level = LogLevel.Error, Message = "The model {Model} cannot be loaded: {Reason}")]
    public static partial void LoadFailed(ILogger logger, string model, string reason);
}
