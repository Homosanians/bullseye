using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Every log line of the media core's own code. Lines about a stream name the camera and the
/// stream as properties, so a severity rule for one camera applies to them. Addresses passed here
/// have been through <c>SecretRedactor</c>; no method takes a password.
/// </summary>
internal static partial class HostLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Media core {ProductVersion} starting: {Streams} stream(s) of {Cameras} camera(s), segments of {SegmentSeconds} s under {VolumeRoot}")]
    public static partial void Starting(ILogger logger, string productVersion, int streams, int cameras, double segmentSeconds, string volumeRoot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The media core's host did not stop in order: a part of it failed to stop or took too long. The open recordings are completed apart from it")]
    public static partial void StopNotInOrder(ILogger logger, Exception error);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Looked for partial files across the volume, beside the recording, in {Seconds} s")]
    public static partial void VolumeLookedOver(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "Partial files could not be looked for across the volume; they are left for the next start, and the recording goes on")]
    public static partial void VolumeRecoveryFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Start: {Phase} in {Milliseconds} ms")]
    public static partial void StartPhase(ILogger logger, string phase, long milliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Start: listening and recording {Milliseconds} ms after the process began, {RuntimeMilliseconds} ms of them before the program's first line")]
    public static partial void StartDone(ILogger logger, long milliseconds, long runtimeMilliseconds);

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The moment before which the segment index lacks nothing could not be kept ({Cause}); clips of earlier footage wait for the reconcile after the next start")]
    public static partial void IndexWholeNotKept(ILogger logger, Exception error, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The moment before which the segment index lacks nothing could not be read, or one later than the clock could not be removed ({Cause}); the index is used as it is, and clips of earlier footage wait for the reconcile")]
    public static partial void IndexWholeNotRead(ILogger logger, Exception error, string cause);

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Frames} audio frame(s) of {Camera}/{Stream} were dropped before the disk in the last minute or so ({Total} in all): audio gives way first when the write queues fill or a group of pictures is dropped. The video is not affected; holes in written video are filled with silence")]
    public static partial void AudioDropped(ILogger logger, string camera, string stream, long frames, long total);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An audio frame of {Camera}/{Stream} could not be handled and was dropped; the video is not affected. Said once per session; later faults are counted in the dropped audio frames")]
    public static partial void AudioFrameFaulted(ILogger logger, Exception error, string camera, string stream);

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

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention: {Deleted} segment(s) deleted ({DeletedBytes} bytes), {Failures} could not be, {Alerts} alert(s); footage kept under {LimitBytes} bytes, {UsedBytes} in use")]
    public static partial void RetentionPass(ILogger logger, int deleted, long deletedBytes, int failures, int alerts, long? limitBytes, long usedBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retention deleted {Count} segment(s) of {Camera}/{Stream} ({Bytes} bytes, {FootageClass} footage from {From:O} to {To:O}) for space ({Reason}): what is kept did not fit the limit")]
    public static partial void RetentionDeletedForSpace(ILogger logger, string camera, string stream, DeletionReason reason, FootageClass footageClass, int count, long bytes, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Retention deleted {Count} segment(s) of {Camera}/{Stream} ({Bytes} bytes, {FootageClass} footage from {From:O} to {To:O}) past their days ({Reason})")]
    public static partial void RetentionDeletedExpired(ILogger logger, string camera, string stream, DeletionReason reason, FootageClass footageClass, int count, long bytes, DateTimeOffset from, DateTimeOffset to);

    [LoggerMessage(Level = LogLevel.Error, Message = "The segment {Segment} of {Camera}/{Stream} could not be deleted ({Cause}). It stays in the index and is tried again later; the next segment in order goes in its place")]
    public static partial void RetentionDeleteFailed(ILogger logger, Exception error, string camera, string stream, string segment, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} more segment(s) could not be deleted in this retention pass and were not logged one by one")]
    public static partial void RetentionFailuresNotLogged(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment {Segment} of {Camera}/{Stream} disagrees with its row in the index ({RowBytes} bytes in the row, {FileBytes} in the file), and its file holds footage younger than its days: it is kept and looked at again later")]
    public static partial void RetentionRowDisagrees(ILogger logger, string camera, string stream, string segment, long rowBytes, long fileBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The files of {Count} segment(s) were deleted but the index could not take the removal of their rows; nothing more is deleted in this pass, and the next one removes the rows")]
    public static partial void RetentionRowsNotRemoved(ILogger logger, Exception error, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "The footage of a deleted camera was deleted: {Segments} segment(s), {Bytes} bytes; {Kept} segment(s) kept for cases, {Failures} not deleted and left for a retry")]
    public static partial void CameraFootageDeleted(ILogger logger, int segments, long bytes, int kept, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The deletion of a deleted camera's footage was stopped midway: {Segments} segment(s), {Bytes} bytes deleted so far; {Left} segment(s) left for a repeat")]
    public static partial void CameraFootageDeletionStopped(ILogger logger, int segments, long bytes, int left);

    [LoggerMessage(Level = LogLevel.Information, Message = "The audio of {Count} segment(s) of {Camera}/{Stream} passed its retention and was removed in place; the picture is kept")]
    public static partial void RetentionAudioExpired(ILogger logger, string camera, string stream, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "The audio of segment {Segment} of {Camera}/{Stream} could not be expired ({Cause}). The segment keeps its audio and is tried again later")]
    public static partial void RetentionAudioExpiryFailed(ILogger logger, Exception error, string camera, string stream, string segment, string cause);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The audio of segment {Segment} of {Camera}/{Stream} could not be expired again ({Cause}); it was said once already")]
    public static partial void RetentionAudioExpiryFailedAgain(ILogger logger, Exception error, string camera, string stream, string segment, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audio of segment {Segment} was removed from its file but the index could not mark it expired; the next pass marks it")]
    public static partial void RetentionAudioNotMarked(ILogger logger, Exception error, string segment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The filesystem of the recordings does not punch holes: expired audio is zeroed in place and frees no space until its segment is deleted")]
    public static partial void RetentionAudioSpaceNotFreed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention could not forget the drops older than the oldest footage; it tries again at the next pass")]
    public static partial void RetentionDropsNotForgotten(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "The retention setting {Field} makes no sense, so nothing is deleted, by age or for space, until it is corrected")]
    public static partial void RetentionPolicyInvalid(ILogger logger, string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The size and free space of the recordings volume cannot be read; the configured space limit is used alone (a percent of the volume, of the size it last had)")]
    public static partial void RetentionVolumeUnreadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The size and free space of the recordings volume can be read again")]
    public static partial void RetentionVolumeReadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The streams write more before the next retention pass than half the space limit of {LimitBytes} bytes: the margin kept free for it is held at {MarginBytes} bytes, and the limit can be passed between two passes")]
    public static partial void RetentionMarginCapped(ILogger logger, long marginBytes, long limitBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The recordings volume is so full that deleting all footage would not leave the reserve free ({CapacityBytes} bytes short or left): retention does not delete for the volume's sake, only for the configured limit. Something else is filling the volume")]
    public static partial void RetentionReserveUnreachable(ILogger logger, long capacityBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "The segment index does not yet account for everything on the volume, so retention deletes nothing for space until it does; footage past its days still goes")]
    public static partial void RetentionSpaceSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "No configuration is known yet (none was saved, and the control plane has sent none), so retention deletes nothing until one is")]
    public static partial void RetentionWaitsForConfiguration(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The last footage of {Camera}, which is no longer configured, has been deleted: the camera has nothing left on the volume")]
    public static partial void RetentionLastFootageGone(ILogger logger, string camera);

    [LoggerMessage(Level = LogLevel.Error, Message = "A retention pass failed unexpectedly; the next one runs as scheduled")]
    public static partial void RetentionFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The retention pass did not end within {Seconds} s of the stop; the media core stops all the same, and whatever the pass left half done is put right at the next start")]
    public static partial void RetentionNotStopped(ILogger logger, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} is kept as it runs by configuration version {Version}: {Reason}")]
    public static partial void CameraKept(ILogger logger, string camera, long version, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The segment index at {Path} is held busy by another program; it is tried again in {Seconds} s")]
    public static partial void IndexBusy(ILogger logger, string path, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Media core listening for the control plane on {Address}; recording from the saved configuration version {Version} with {Cameras} camera(s)")]
    public static partial void ServeStarting(ILogger logger, string address, long version, int cameras);

    [LoggerMessage(Level = LogLevel.Error, Message = "The saved configuration {File} could not be read (another key, or a damaged file); nothing is recorded until the control plane sends its configuration")]
    public static partial void SavedConfigurationUnreadable(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Error, Message = "Configuration version {Version} from the control plane was refused and nothing was changed: {Problems}")]
    public static partial void ConfigurationRefused(ILogger logger, long version, string problems);

    [LoggerMessage(Level = LogLevel.Error, Message = "Configuration version {Version} runs but could not be saved to {File}; a restart before the next save starts from the configuration saved before")]
    public static partial void ConfigurationNotSaved(ILogger logger, Exception error, long version, string file);

    [LoggerMessage(Level = LogLevel.Error, Message = "The event footage set from the control plane was refused and the set held before stays: {Problem}")]
    public static partial void EventFootageRefused(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Event footage of {Cameras} camera(s) in {Ranges} range(s) is kept from the next retention pass on")]
    public static partial void EventFootageHeld(ILogger logger, int cameras, int ranges);

    [LoggerMessage(Level = LogLevel.Error, Message = "The event footage set holds but could not be saved to {File}; a restart before the next save starts from the set saved before, until the control plane sends it again")]
    public static partial void EventFootageNotSaved(ILogger logger, Exception error, string file);

    [LoggerMessage(Level = LogLevel.Error, Message = "The saved event footage set {File} could not be read (a damaged file, or one of another release); no footage is kept for events until the control plane sends its set")]
    public static partial void SavedEventFootageUnreadable(ILogger logger, string file);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview {Preview} started with {Streams} stream(s)")]
    public static partial void PreviewStarted(ILogger logger, string preview, int streams);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview {Preview} stopped")]
    public static partial void PreviewStopped(ILogger logger, string preview);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{What} is open to other users of this machine; only the user the media core runs as should be able to read it")]
    public static partial void SecretOpenToOthers(ILogger logger, string what);

    [LoggerMessage(Level = LogLevel.Error, Message = "The media core's key {Path} is not a key and was moved to {SetAside}; a new one was made. What was saved under the old one cannot be read: nothing is recorded until the control plane sends its configuration")]
    public static partial void MediaKeySetAside(ILogger logger, string path, string setAside);

    [LoggerMessage(Level = LogLevel.Error, Message = "The media ticket key {Path} is not a key and was moved to {SetAside}; a new one was made. The control plane must read the new key: video it asks for with tickets signed by the old one is refused until it does")]
    public static partial void TicketKeySetAside(ILogger logger, string path, string setAside);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live viewer of {Kind} {Camera} {Stream} was not started: {Reason}")]
    public static partial void LiveNotStarted(ILogger logger, string kind, string camera, string stream, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live viewer of {Kind} {Camera} {Stream} ended with close code {Code}; the viewer left first: {ViewerGone}")]
    public static partial void LiveEnded(ILogger logger, string kind, string camera, string stream, int code, bool viewerGone);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live viewer of {Kind} {Camera} {Stream} ended with close code {Code} because its session failed")]
    public static partial void LiveFailed(ILogger logger, Exception error, string kind, string camera, string stream, int code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Segment {Start} of {Camera} {Stream} could not be served: the recordings location or the index did not answer; the player asks again")]
    public static partial void SegmentUnavailable(ILogger logger, Exception error, string camera, string stream, long start);

    [LoggerMessage(Level = LogLevel.Information, Message = "The keyframes of {Camera} {Stream} were not taken within the answer's deadline; the connection was closed")]
    public static partial void KeyframesNotTaken(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The connection asking for the keyframes of {Camera} {Stream} was reset while they were sent")]
    public static partial void KeyframesConnectionLost(ILogger logger, Exception error, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The picture of {Camera} {Stream} could not be cut from its recording: the recordings location or the index did not answer; the control plane asks again")]
    public static partial void StillUnavailable(ILogger logger, Exception error, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The directory {Directory} was not synced after the saved configuration was moved into it, because {Reason} (error {Error}); the file itself is on the disk")]
    public static partial void DirectorySyncSkipped(ILogger logger, string directory, string reason, int error);

    [LoggerMessage(Level = LogLevel.Information, Message = "The space limit of {ConfiguredBytes} bytes ({Form}) is more than the recordings location can hold beside its other data and the reserve: footage is kept under {LimitBytes} bytes, the smaller figure")]
    public static partial void RetentionLimitCapped(ILogger logger, long configuredBytes, string form, long limitBytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "The space limit of {ConfiguredBytes} bytes fits the recordings location again: footage is kept under {LimitBytes} bytes")]
    public static partial void RetentionLimitUncapped(ILogger logger, long configuredBytes, long limitBytes);

    // Footage days. Counts and timings only.
    [LoggerMessage(Level = LogLevel.Debug, Message = "The footage of {Camera} was read in {Buckets} buckets in {Milliseconds} ms")]
    public static partial void FootageDaysRead(ILogger logger, string camera, int buckets, long milliseconds);

    // The analysis feed. Per call and per camera; never per packet (those are counters).
    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host opened the analysis feed")]
    public static partial void FeedOpened(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The analysis feed closed: {Reason}; every camera's subscription is let go of")]
    public static partial void FeedClosed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "A second analysis feed call came; the one before it ends")]
    public static partial void FeedReplaced(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The analysis feed of {Camera} {Stream} was cut: it fell behind (the AI host did not keep up, or live memory ran short). The other cameras go on")]
    public static partial void FeedCameraCut(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "The AI host asked to be fed {Count} camera(s) that were refused; the first, {Camera}: {Reason}")]
    public static partial void FeedCamerasRefused(ILogger logger, int count, string camera, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "In the last {Minutes} minutes the analysis feed cut {Cameras} camera(s) {Cuts} more time(s) than it said: the AI host does not keep up. The counter bullseye.media.feed.cut has each camera")]
    public static partial void FeedCutsSummary(ILogger logger, int minutes, int cameras, long cuts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The analysis feed was ended: the AI host took no batch for {Milliseconds} ms while connected. Every camera's subscription is let go of; the AI host connects again")]
    public static partial void FeedStalled(ILogger logger, long milliseconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The analysis feed ended while a batch was being written: the AI host went")]
    public static partial void FeedWriteFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A connection to the analysis feed's socket was refused before HTTP: {Reason}")]
    public static partial void FeedPeerRefused(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The analysis feed's socket {Path} cannot be listened on: {Reason}. The media core records as before; the AI host gets no frames until this is put right")]
    public static partial void FeedSocketUnavailable(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The analysis feed refuses the AI host: {Reason}. The media core records as before")]
    public static partial void FeedKeyUnusable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A call on the {Endpoint} was refused: {Reason}")]
    public static partial void FeedIdentityRefused(ILogger logger, string endpoint, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live listener of {Camera} {Stream} was not started: {Reason}")]
    public static partial void AudioNotStarted(ILogger logger, string camera, string stream, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live listener of {Camera} {Stream} ended with close code {Code}; the listener left first: {ListenerGone}")]
    public static partial void AudioEnded(ILogger logger, string camera, string stream, int code, bool listenerGone);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A live listener of {Camera} {Stream} ended with close code {Code} because its session failed")]
    public static partial void AudioFailed(ILogger logger, Exception error, string camera, string stream, int code);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Segment {Start} of {Camera} {Stream} was not served with its audio as asked: {Reason}")]
    public static partial void RecordedAudioRefused(ILogger logger, string camera, string stream, long start, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "A backchannel probe ended {Ended}: answered {Answered}, backchannel {Backchannel} ({Codec} at {SampleRate} Hz)")]
    public static partial void BackchannelProbed(ILogger logger, bool answered, bool backchannel, string codec, int sampleRate, string ended);

    [LoggerMessage(Message = "Bullseye was down from {Start} to {End} ({Reason})")]
    public static partial void WasDown(ILogger logger, LogLevel level, DateTimeOffset start, DateTimeOffset end, OutageReason reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run journal could not be read; starting without one")]
    public static partial void RunJournalUnreadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The run journal {Path} could not be written: {Reason}. Recording goes on; the next outage may be told less exactly")]
    public static partial void RunJournalNotWritten(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The clock is behind the last heartbeat ({Heartbeat}); the last outage will be reported once it catches up")]
    public static partial void ClockBehindHeartbeat(ILogger logger, DateTimeOffset heartbeat);
    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: the audio API refused the voice ({Refusal})")]
    public static partial void TalkPostRefused(ILogger logger, string camera, string refusal);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: the post to the audio API ended ({Ended})")]
    public static partial void TalkPostEnded(ILogger logger, string camera, string ended);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: a talk was turned away with close code {Code}: {Reason}")]
    public static partial void TalkRefused(ILogger logger, string camera, int code, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Camera}: the talk socket was read to its end after {Frames} frame(s); what waits still goes to the camera")]
    public static partial void TalkRead(ILogger logger, string camera, long frames);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: a talk ended with close code {Code} after {Frames} frame(s), {Dropped} dropped")]
    public static partial void TalkEnded(ILogger logger, string camera, int code, long frames, long dropped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Camera}: the camera's speaker could not be reached ({Reason})")]
    public static partial void TalkSenderFailed(ILogger logger, string camera, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Camera}: the way to the camera's speaker was closed, {Seconds} s after the last frame")]
    public static partial void TalkSenderClosed(ILogger logger, string camera, double seconds);
}
