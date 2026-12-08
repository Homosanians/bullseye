using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Every log line of the RTSP ingest driver. Addresses passed here have already been
/// through <c>SecretRedactor</c>; no method takes a credential or a raw request.
/// </summary>
internal static partial class IngestLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to {Address} (attempt {Attempt})")]
    public static partial void Connecting(ILogger logger, string address, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session ended: {Reason} after {VideoFrames} video frame(s). {Detail}")]
    public static partial void SessionEnded(ILogger logger, RtspEndReason reason, long videoFrames, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The camera rejected the login for {Address}; will not retry until the settings change")]
    public static partial void AuthenticationFailed(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconnecting in {DelaySeconds} s")]
    public static partial void Reconnecting(ILogger logger, double delaySeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopped")]
    public static partial void Stopped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The session failed unexpectedly")]
    public static partial void SessionCrashed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connected to {Address}")]
    public static partial void Connected(ILogger logger, string address);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Method} answered {Status} {Text}")]
    public static partial void Response(ILogger logger, string method, int status, string text);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The camera asked for a login; answering with {Scheme}, chosen from {Offered} offered")]
    public static partial void Challenge(ILogger logger, string scheme, int offered);

    [LoggerMessage(Level = LogLevel.Information, Message = "Playing {VideoCodec} video, audio {AudioCodec} at {AudioClockRate} Hz, keep-alive every {KeepAliveSeconds} s by {KeepAliveMethod}")]
    public static partial void Playing(ILogger logger, VideoCodec videoCodec, string audioCodec, int audioClockRate, double keepAliveSeconds, string keepAliveMethod);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Skipping a {Kind} track the driver cannot use: {Codec}")]
    public static partial void TrackSkipped(ILogger logger, string kind, string codec);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The camera refused to set up its audio track (status {Status}); continuing with video only")]
    public static partial void AudioSetupRefused(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Information, Message = "First keyframe after {Milliseconds} ms")]
    public static partial void FirstKeyframe(ILogger logger, long milliseconds);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Dropped {Dropped} frame(s) before the first keyframe of the session")]
    public static partial void FramesBeforeKeyframe(ILogger logger, long dropped);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Method} could not be sent: the connection is gone")]
    public static partial void NotSent(ILogger logger, string method);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The session ended with no keyframe: {Dropped} frame(s) were dropped while waiting for one")]
    public static partial void NoKeyframe(ILogger logger, long dropped);

    /// <summary>
    /// Follows <see cref="NoKeyframe"/>: what the session threw away, by reason. A line of its own, so the one before it stays a line of
    /// numbers only, which the camera probe writes at its level.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "What the session that got no keyframe threw away: {ThrownAway}")]
    public static partial void NoKeyframeThrownAway(ILogger logger, string thrownAway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A background task of the session failed: {Reason}")]
    public static partial void HelperFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "No goodbye was sent: a write to the camera is still stuck")]
    public static partial void TeardownSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Threw away the video frame in progress: {Reason} ({Count} so far in this session)")]
    public static partial void FrameDiscarded(ILogger logger, string reason, long count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Threw away the video of {Camera}/{Stream} up to the next keyframe: a slice names {Named}, which is not one of the picture parameter sets its group of pictures began with ({Configured}, on sequence parameter set {SequenceSet}). It is unknown, came after the keyframe, changed since, or is on another sequence parameter set. The next keyframe takes it in when the camera has sent it ({Count} such group(s) so far in this session)")]
    public static partial void GroupGivenUp(ILogger logger, string camera, string stream, string named, string configured, int sequenceSet, long count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Video thrown away in this session: {Frames} frame(s) in progress; packets: {Malformed} malformed, {Unsupported} of a kind not read, {Orphans} fragment(s) without a start, {Late} late or repeated, {Ignored} of frames already given up; {Gaps} gap(s) in the sequence numbers")]
    public static partial void VideoDropped(ILogger logger, long frames, long malformed, long unsupported, long orphans, long late, long ignored, long gaps);

    [LoggerMessage(Level = LogLevel.Error, Message = "The {Sink} callback threw; the session ends")]
    public static partial void SinkFailed(ILogger logger, Exception error, string sink);

    [LoggerMessage(Level = LogLevel.Error, Message = "A callback of the caller failed ({Detail}); will not reconnect until it is fixed")]
    public static partial void SinkFailureIsFinal(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Track} timeline jumped: re-anchored {DriftMilliseconds} ms from the clock at RTP timestamp {RtpTimestamp}. {Suppressed} such line(s) since the last one were not logged")]
    public static partial void TimelineJumped(ILogger logger, RtspTrackKind track, double driftMilliseconds, uint rtpTimestamp, long suppressed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Video time {Change} {DriftMilliseconds} ms from the clock. {Suppressed} such line(s) since the last one were not logged")]
    public static partial void Drift(ILogger logger, string change, double driftMilliseconds, long suppressed);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream}: the camera's {Clock} runs at {MediaRate}× real time; timestamps are corrected")]
    public static partial void ClockRateCorrected(ILogger logger, string camera, string stream, string clock, string mediaRate);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream}: the camera's {Clock} does not keep a steady rate; frames are stamped by the time they arrive")]
    public static partial void ClockStampedByArrival(ILogger logger, string camera, string stream, string clock);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}/{Stream}: the camera's {Clock} is no longer corrected")]
    public static partial void ClockCorrectionEnded(ILogger logger, string camera, string stream, string clock);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The camera describes its {VideoCodec} video with sprop-max-don-diff above 0: its packets may come out of decoding order. Reordering is not supported; the units are taken in the order they arrive, and the video may not decode")]
    public static partial void ReorderingNotSupported(ILogger logger, VideoCodec videoCodec);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sender report for {Track}: camera clock {NtpTime:O} at RTP timestamp {RtpTimestamp}")]
    public static partial void SenderReport(ILogger logger, RtspTrackKind track, DateTimeOffset ntpTime, uint rtpTimestamp);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Keep-alive sent ({Method})")]
    public static partial void KeepAliveSent(ILogger logger, string method);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Dropped a malformed {Kind} packet of {Length} byte(s) ({Count} so far in this session)")]
    public static partial void MalformedPacket(ILogger logger, string kind, int length, long count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Closing the session failed: {Reason}")]
    public static partial void CloseFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: the backchannel plays, {Codec} at {SampleRate} Hz")]
    public static partial void BackchannelPlaying(ILogger logger, string camera, string codec, int sampleRate);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: the backchannel did not open ({Reason}): {Detail}")]
    public static partial void BackchannelRefused(ILogger logger, string camera, RtspEndReason reason, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Camera}: the backchannel ended ({Reason}) after {Packets} packet(s)")]
    public static partial void BackchannelEnded(ILogger logger, string camera, RtspEndReason reason, long packets);
}
