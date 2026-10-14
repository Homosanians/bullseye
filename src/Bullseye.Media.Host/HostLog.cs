using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Every log line of the media core's own code. Lines about a stream name the camera and the
/// stream as properties, so a severity rule for one camera applies to them. Addresses passed here
/// have been through <c>SecretRedactor</c>; no method takes a password.
/// </summary>
internal static partial class HostLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Media core starting: {Streams} stream(s) of {Cameras} camera(s), segments of {SegmentSeconds} s under {VolumeRoot}")]
    public static partial void Starting(ILogger logger, int streams, int cameras, double segmentSeconds, string volumeRoot);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recording {Camera}/{Stream} from {Address}, login {Login}")]
    public static partial void StreamConfigured(ILogger logger, string camera, string stream, string address, string login);

    [LoggerMessage(Level = LogLevel.Information, Message = "Receiving {Camera}/{Stream} from {Address} for live view only, login {Login}")]
    public static partial void StreamConfiguredForLiveOnly(ILogger logger, string camera, string stream, string address, string login);

    [LoggerMessage(Level = LogLevel.Error, Message = "Camera {Camera} has no login: {Problem} Its streams are tried without one")]
    public static partial void LoginUnavailable(ILogger logger, string camera, string problem);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream}: {State}; {FramesReceived} frames received, {FramesWritten} written, {FramesDropped} dropped, {Segments} segments completed, {StorageFailures} storage failures, {Reconnects} reconnects; process working set {WorkingSetMegabytes} MB")]
    public static partial void Status(
        ILogger logger,
        string camera,
        string stream,
        string state,
        long framesReceived,
        long framesWritten,
        long framesDropped,
        long segments,
        long storageFailures,
        long reconnects,
        long workingSetMegabytes);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Camera}/{Stream} stopped for good and is not recorded until its address or login is changed or the media core is restarted: {Reason}. {Detail}")]
    public static partial void StreamStopped(ILogger logger, string camera, string stream, RtspEndReason reason, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Receiving {Camera}/{Stream} failed unexpectedly; the stream is not recorded until its address or login is changed or the media core is restarted")]
    public static partial void StreamCrashed(ILogger logger, Exception error, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording {Camera}/{Stream} failed unexpectedly ({Faults} time(s) so far); the segment is given up and the next keyframe starts a new one")]
    public static partial void RecorderFault(ILogger logger, Exception error, string camera, string stream, long faults);

    [LoggerMessage(Level = LogLevel.Error, Message = "Work on the writing thread failed unexpectedly")]
    public static partial void WriterFault(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The receiver of {Camera}/{Stream} did not stop within {Seconds} s and is given up on; its open segment is completed without what it had not delivered")]
    public static partial void ReceiverStuck(ILogger logger, string camera, string stream, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recovered the volume: {Restored} partial file(s) with footage given their final name, {Removed} without footage removed, {Failed} left alone")]
    public static partial void VolumeRecovered(ILogger logger, int restored, int removed, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The partial file {File} could not be recovered: its final name is taken or the file system refused. It is left as it is")]
    public static partial void PartialFileLeft(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Error, Message = "The writing thread did not finish within {Seconds} s; open segments may be left without their last frames")]
    public static partial void WriterStuck(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Media core stopped: every stream ended and every open segment was completed")]
    public static partial void Stopped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Configuration version {Version} applied: {Started} stream(s) started, {Stopped} stopped, {Restarted} restarted, {Adjusted} changed without a new session, {Refused} camera(s) refused; the others were not touched")]
    public static partial void Applied(ILogger logger, long version, int started, int stopped, int restarted, int adjusted, int refused);

    [LoggerMessage(Level = LogLevel.Error, Message = "Camera {Camera} of configuration version {Version} is refused: {Reason} What ran for it before runs on unchanged")]
    public static partial void CameraRefused(ILogger logger, string camera, long version, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream} is connected to again: its {Change} changed")]
    public static partial void StreamRestarting(ILogger logger, string camera, string stream, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream} is no longer configured: it is stopped and its segment completed")]
    public static partial void StreamRemoved(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream} keeps its session: {Change}")]
    public static partial void StreamAdjusted(ILogger logger, string camera, string stream, string change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The writing thread did not get to the changes of configuration version {Version} within {Seconds} s; the segments of its stopped streams are completed when it does")]
    public static partial void ApplyNotWritten(ILogger logger, long version, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Configuration version {Version} is not applied: it is older than version {Newest}, which runs or is on its way")]
    public static partial void OlderVersion(ILogger logger, long version, long newest);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Configuration version {Version} was applied over a configuration of the same version that said something else: one version is one configuration, so whoever sent it reused a number or sends again after a refusal")]
    public static partial void SameVersionChanged(ILogger logger, long version);

    [LoggerMessage(Level = LogLevel.Error, Message = "Applying configuration version {Version} failed unexpectedly; what ran before runs on")]
    public static partial void ApplyFailed(ILogger logger, Exception error, long version);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream} had stopped for good and is connected to again because it was asked for")]
    public static partial void StreamRetried(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Error, Message = "A configuration was still being applied when the time the stop gives it ran out; the stop goes on without it, and it changes nothing from here on")]
    public static partial void ApplyOutlastsStop(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Configuration version {Version} was not applied: the media core is stopping")]
    public static partial void ApplyAbandoned(ILogger logger, long version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment index could not take a report of {Camera}/{Stream} ({Cause}). The footage is written all the same, and what the index lacks is read back from the files; this cause is logged at most once an hour, and every failure is counted in bullseye.index.report_faults")]
    public static partial void IndexReportFailed(ILogger logger, Exception error, string camera, string stream, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Camera}/{Stream}: the segment index never got the {Missing} of the segment that starts {Start:O}, because reports were left out while it was behind; it is made good from the reports that followed")]
    public static partial void IndexReportRepaired(ILogger logger, string camera, string stream, string missing, DateTimeOffset start);

    [LoggerMessage(Level = LogLevel.Information, Message = "The segment index was reconciled with the files: {Added} segment(s) added in {Seconds} s")]
    public static partial void IndexReconciled(ILogger logger, int added, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Part of the recordings location could not be listed, so the segment index may lack the footage that lies there; the reconcile is tried again in {RetrySeconds} s")]
    public static partial void IndexListingFailed(ILogger logger, Exception error, double retrySeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reconciling the segment index with the files failed ({Cause}); it is tried again in {RetrySeconds} s, and the recording goes on")]
    public static partial void IndexReconcileFailed(ILogger logger, Exception error, string cause, double retrySeconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "A check found the segment index damaged. It goes on as well as it can, and at the next start it is moved aside and a new one is made from the files")]
    public static partial void IndexDamaged(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment index could not be checked; the recording goes on")]
    public static partial void IndexCheckFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Recorders} recorder(s) had reports the segment index had not taken when the stop stopped waiting after {Seconds} s; the segments they speak of are read back from the files at the next start")]
    public static partial void ReportsNotDelivered(ILogger logger, int recorders, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment index was not closed within {Seconds} s and closes on its own; whatever it had not written is read back from the files at the next start")]
    public static partial void IndexNotClosed(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Closing the segment index failed; whatever it had not written is read back from the files at the next start")]
    public static partial void IndexCloseFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment index at {Path} could not be used and was moved to {SetAside}. A new one is made from the files beside the recording")]
    public static partial void IndexSetAside(ILogger logger, string path, string setAside);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk is too slow for {Camera}/{Stream}: from {From:O} its frames are dropped until a keyframe fits, because the write queues hold {UsedBytes} of their {TotalBytes} bytes. The timeline marks the stretch as \"disk too slow\". {UnloggedDrops} shorter drop(s) of {UnloggedFrames} frame(s) of this stream were not logged since the last such line")]
    public static partial void DiskTooSlow(ILogger logger, string camera, string stream, DateTimeOffset from, long usedBytes, long totalBytes, long unloggedDrops, long unloggedFrames);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk is too slow for {Camera}/{Stream}: {Frames} frame(s) from {From:O} to {To:O} were dropped. It is recorded again in a new segment from the keyframe at {To:O}")]
    public static partial void DiskTooSlowEnded(ILogger logger, string camera, string stream, long frames, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The disk is too slow for {Camera}/{Stream}: {Frames} frame(s) from {From:O} to {To:O} were dropped, until its session or its recording ended")]
    public static partial void DiskTooSlowEndedWithSession(ILogger logger, string camera, string stream, long frames, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(Level = LogLevel.Error, Message = "A frame of {Camera}/{Stream} of {FrameBytes} bytes is larger than the write-queue budget of {TotalBytes} bytes can ever hold for it, so its frames are dropped up to a keyframe that fits. This is the configuration, not the disk: set storage.write_queue_budget_bytes to at least {SmallestBytes}")]
    public static partial void BudgetTooSmall(ILogger logger, string camera, string stream, long frameBytes, long totalBytes, long smallestBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Camera}/{Stream}: {Frames} frame(s) from {From:O} to {To:O} were dropped because the write-queue budget is too small for its frames")]
    public static partial void TooLargeDropEnded(ILogger logger, string camera, string stream, long frames, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(Level = LogLevel.Information, Message = "The write queues of every stream share {TotalBytes} bytes; on a slow disk, by the setting {Configured}, {Effective} is in effect for the streams recorded")]
    public static partial void WriteQueueBudget(ILogger logger, long totalBytes, WriteQueuePriority configured, WriteQueuePriority effective);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The write-queue budget is set to {TotalBytes} bytes, too little for the largest frame a stream may send to fit where it gives way; it is used as set, and such a frame is dropped. At least {SmallestBytes} bytes are needed")]
    public static partial void WriteQueueBudgetSmall(ILogger logger, long totalBytes, long smallestBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Write queues: {UsedBytes} of {TotalBytes} bytes used ({MainBytes} by main streams, {SubBytes} by sub streams); the streams' feeds hold {QueuedBytes}; {Dropping} stream(s) dropping; slow-disk priority {Configured}, in effect {Effective}")]
    public static partial void WriteQueueStatus(ILogger logger, long usedBytes, long totalBytes, long mainBytes, long subBytes, long queuedBytes, int dropping, WriteQueuePriority configured, WriteQueuePriority effective);

    [LoggerMessage(Level = LogLevel.Error, Message = "Bytes of {Releases} queued frame(s) were given back to the write-queue budget twice: a bug. The budget's count is not harmed")]
    public static partial void WriteQueueDoubleReleases(ILogger logger, long releases);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream}: none of the first {Tries} keyframes of the session carried parameter sets that tell its codec and picture size, so they are not known for this session. Recording and live view do not depend on them")]
    public static partial void PictureUnknown(ILogger logger, string camera, string stream, int tries);
}
