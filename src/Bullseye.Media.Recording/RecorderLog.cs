using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Recording;

/// <summary>
/// Every log line of the recorder. Each one names the camera and the stream as properties, so
/// a severity rule for one camera applies to it wherever the recorder runs.
/// </summary>
internal static partial class RecorderLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Segment {Segment} of {Camera}/{Stream} completed with {Fragments} fragment(s)")]
    public static partial void SegmentCompleted(ILogger logger, string camera, string stream, DateTimeOffset segment, int fragments);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The recording of {Camera}/{Stream} breaks here: {Reason}, a step of {StepMilliseconds} ms. The segment ends and the next keyframe starts a new one")]
    public static partial void Break(ILogger logger, string camera, string stream, string reason, double stepMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped {Frames} frame(s) of {Camera}/{Stream} that cannot be written: {Reason}. The segment ends before them. {Suppressed} such line(s) since the last one were not logged")]
    public static partial void GroupDropped(ILogger logger, string camera, string stream, int frames, string reason, long suppressed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The camera of {Camera}/{Stream} sends pictures that are not those of the session's codec ({Groups} groups of pictures refused in a row). A new session is asked for, which reads the codec again")]
    public static partial void SessionRestartAsked(ILogger logger, string camera, string stream, int groups);

    [LoggerMessage(Level = LogLevel.Error, Message = "Storing a segment of {Camera}/{Stream} failed ({Failure}); its frames are dropped until the next keyframe, which starts a new segment. {Suppressed} failure(s) since the last such line were not logged")]
    public static partial void StorageFailed(ILogger logger, Exception error, string camera, string stream, SegmentStoreFailure failure, long suppressed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The audio of {Camera}/{Stream} ({Codec}) cannot be recorded: {Reason}. Its segments are recorded without audio")]
    public static partial void AudioNotRecordable(ILogger logger, string camera, string stream, string codec, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing the audio of segment {Segment} of {Camera}/{Stream} failed; the segment goes on with its video, and its audio track with silence to its end")]
    public static partial void AudioFailed(ILogger logger, Exception error, string camera, string stream, DateTimeOffset segment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Writing silence into the audio of segment {Segment} of {Camera}/{Stream} failed too; the segment goes on with its video, and its audio track ends here")]
    public static partial void AudioSilenceFailed(ILogger logger, Exception error, string camera, string stream, DateTimeOffset segment);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped {Frames} audio frame(s) of {Camera}/{Stream} the recorder could not write (late, out of order, or refused by the writer); the video is not affected and the hole is filled with silence. {Suppressed} such line(s) since the last one were not logged")]
    public static partial void AudioDropped(ILogger logger, string camera, string stream, int frames, long suppressed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The receiver of the segment reports of {Camera}/{Stream} threw; that report is lost, recording is not affected ({Failures} failure(s) so far, one line per thousand)")]
    public static partial void ReportFailed(ILogger logger, Exception error, string camera, string stream, long failures);
}
