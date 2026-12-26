using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// Every log line of the AI host's own code. EventIds start at 1. No line is written per frame or per packet, and
/// none names a camera address or a login: the AI host never holds one.
/// </summary>
internal static partial class AiLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "AI host {StartId} starting on {Listen}, version {ProductVersion}; saved configuration version {Version} with {Cameras} camera(s)")]
    public static partial void Starting(ILogger logger, string productVersion, string startId, string listen, long version, int cameras);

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

    [LoggerMessage(EventId = 18, Level = LogLevel.Error, Message = "The inference worker's turn failed on {Error}; it goes on: {Reason}")]
    public static partial void WorkerStepFailed(ILogger logger, string error, string reason);

    [LoggerMessage(EventId = 19, Level = LogLevel.Warning, Message = "The model {Model} is refused and the model in force is kept: {Reason}")]
    public static partial void ModelRefused(ILogger logger, string model, string reason);

    [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "The detection model is switched from {Old} to {Replacement}; the live tracks ended with the old one")]
    public static partial void ModelSwitched(ILogger logger, string old, string replacement);

    [LoggerMessage(EventId = 21, Level = LogLevel.Information, Message = "The model {Model} is unloaded after {Minutes} idle minutes; it loads again at the next trigger")]
    public static partial void ModelIdleUnloaded(ILogger logger, string model, long minutes);

    [LoggerMessage(EventId = 22, Level = LogLevel.Warning, Message = "An inference of camera {Camera} failed ({Failures} so far, said at most once a minute) on {Error}: {Reason}")]
    public static partial void InferenceFailed(ILogger logger, string camera, long failures, string error, string reason);

    [LoggerMessage(EventId = 23, Level = LogLevel.Warning, Message = "Camera {Camera} is refused for analysis: {Reason}")]
    public static partial void CameraRefused(ILogger logger, string camera, string reason);

    [LoggerMessage(EventId = 24, Level = LogLevel.Information, Message = "Analysis runs on {Cameras} camera(s); {Stopped} stopped, {Refused} refused")]
    public static partial void CamerasApplied(ILogger logger, int cameras, int stopped, int refused);

    [LoggerMessage(EventId = 25, Level = LogLevel.Warning, Message = "Camera {Camera} decodes {Fps} frames a second, under the {Minimum} server motion needs; set its sub stream to 5-10 fps")]
    public static partial void DecodedRateLow(ILogger logger, string camera, double fps, int minimum);

    [LoggerMessage(EventId = 26, Level = LogLevel.Warning, Message = "The decoder of camera {Camera} could not decode a unit ({Failures} so far, said at most once a minute): {Reason}")]
    public static partial void DecoderUnitFailed(ILogger logger, string camera, long failures, string reason);

    [LoggerMessage(EventId = 27, Level = LogLevel.Warning, Message = "The analysis configuration names no detection model; the registry's default runs: {Model}")]
    public static partial void NoModelNamed(ILogger logger, string model);

    [LoggerMessage(EventId = 28, Level = LogLevel.Information, Message = "Camera {Camera} decodes {Fps:0.#} frames a second at {DecodeMs:0.#} ms each, a large share of what the box has for it; lower its sub stream to 5-10 fps on the camera")]
    public static partial void LowerSubStreamFps(ILogger logger, string camera, double fps, double decodeMs);

    [LoggerMessage(EventId = 29, Level = LogLevel.Information, Message = "The box decodes on VA-API: {Codecs}")]
    public static partial void HardwareCodecs(ILogger logger, string codecs);

    [LoggerMessage(EventId = 30, Level = LogLevel.Warning, Message = "The VA-API codec probe failed ({Kind}: {Reason}); the box's hardware codecs are not reported this run")]
    public static partial void CodecProbeFailed(ILogger logger, string kind, string reason);

    [LoggerMessage(EventId = 31, Level = LogLevel.Warning, Message = "The VA-API codec probe did not finish within {Seconds} s; the box's hardware codecs are not reported this run")]
    public static partial void CodecProbeTimedOut(ILogger logger, double seconds);

    [LoggerMessage(EventId = 32, Level = LogLevel.Debug, Message = "The VA-API codec probe found no hardware decoding of {Codec}: {Reason}")]
    public static partial void CodecNotHardware(ILogger logger, string codec, string reason);

    [LoggerMessage(EventId = 33, Level = LogLevel.Information, Message = "Tier-2 module {Module} loaded {Model} on {Device}")]
    public static partial void Tier2Loaded(ILogger logger, string module, string model, string device);

    [LoggerMessage(EventId = 34, Level = LogLevel.Information, Message = "Tier-2 module {Module} unloaded its models ({Why})")]
    public static partial void Tier2Unloaded(ILogger logger, string module, string why);

    [LoggerMessage(EventId = 35, Level = LogLevel.Warning, Message = "Tier-2 module {Module} failed {Failures} jobs in a row and is cut off for a while; other modules run on")]
    public static partial void Tier2CutOff(ILogger logger, string module, int failures);

    [LoggerMessage(EventId = 36, Level = LogLevel.Warning, Message = "Tier-2 job {JobId} of module {Module} failed ({Reason}): {Kind}")]
    public static partial void Tier2JobFailed(ILogger logger, string jobId, string module, string reason, string kind);

    [LoggerMessage(EventId = 37, Level = LogLevel.Error, Message = "A tier-2 job of module {Module} outlived its {Seconds} s limit and its work has not returned; the module is off until it does")]
    public static partial void Tier2Stuck(ILogger logger, string module, double seconds);

    [LoggerMessage(EventId = 38, Level = LogLevel.Information, Message = "Analysis replay {ReplayId} of camera {Camera} ended {State} {Reason} after {Seconds} s of footage on the {Stream} stream")]
    public static partial void ReplayEnded(ILogger logger, string replayId, string camera, string state, string reason, double seconds, string stream);

    [LoggerMessage(EventId = 39, Level = LogLevel.Warning, Message = "Analysis replay {ReplayId} failed on {Kind}: {Message}")]
    public static partial void ReplayFailed(ILogger logger, string replayId, string kind, string message);

    /// <summary>The module's models could not be loaded, with the loader's own words: model names, files and hashes, never a finding.</summary>
    [LoggerMessage(EventId = 40, Level = LogLevel.Warning, Message = "Tier-2 job {JobId} of module {Module}: its models could not be loaded: {Why}")]
    public static partial void Tier2ModelsNotLoaded(ILogger logger, string jobId, string module, string why);

    /// <summary>Where a job's time went when it ran out, so a timeout can be told apart: loading, waiting for footage, decoding or the models.</summary>
    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "Tier-2 job {JobId} of module {Module} ran out of time after {LoadSeconds:0.0} s loading its models, {WaitSeconds:0.0} s waiting for footage, {Decoded} units decoded, {Run} frames run, {ModelSeconds:0.0} s in the models")]
    public static partial void Tier2JobTimedOut(ILogger logger, string jobId, string module, double loadSeconds, double waitSeconds, int decoded, int run, double modelSeconds);

    /// <summary>A job that finished just as its time ran out: its answer stands, and where its time went is said for tuning.</summary>
    [LoggerMessage(EventId = 42, Level = LogLevel.Information, Message = "Tier-2 job {JobId} of module {Module} finished at its time limit after {LoadSeconds:0.0} s loading its models, {WaitSeconds:0.0} s waiting for footage, {Decoded} units decoded, {Run} frames run, {ModelSeconds:0.0} s in the models")]
    public static partial void Tier2JobAtLimit(ILogger logger, string jobId, string module, double loadSeconds, double waitSeconds, int decoded, int run, double modelSeconds);

    /// <summary>The system would not lower a tier-2 thread: said once, as such work then competes with the detector.</summary>
    [LoggerMessage(EventId = 43, Level = LogLevel.Warning, Message = "Tier-2 work could not be put below the detector: it runs at the priority of the AI host")]
    public static partial void Tier2NotLowered(ILogger logger);

    [LoggerMessage(EventId = 44, Level = LogLevel.Warning, Message = "The AI host did not stop in order: a part of it failed to stop or took too long")]
    public static partial void StopNotInOrder(ILogger logger, Exception error);
}
