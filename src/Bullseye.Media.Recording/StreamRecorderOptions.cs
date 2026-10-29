namespace Bullseye.Media.Recording;

/// <summary>How one stream is cut into segments. Every length is measured on the stream's own timeline.</summary>
public sealed class StreamRecorderOptions
{
    /// <summary>A new segment starts at the first keyframe at or after this long into the current one.</summary>
    public TimeSpan SegmentLength { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The longest one frame may last in a file; the MP4 writer is given the same limit. A step
    /// between two frames longer than this always ends the segment, whatever the tolerance below says.
    /// The default fits cameras set as slow as one frame every 16 s.
    /// </summary>
    public TimeSpan MaxSampleDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The least a forward step must be to be a jump. Below it a pause in the stream is never a break: the file holds
    /// it as one long frame, and coverage stays continuous. A smart codec (H.264+, H.265+) or a variable frame rate
    /// sends nothing for a few seconds when the picture is still, and goes on; the five seconds match the
    /// timeline's own limit on a forward step (a longer one re-anchors it to the clock). The step is a jump when it is
    /// longer than the larger of this and <see cref="JumpGopFactor"/> times the measured group of pictures, and also
    /// longer than <see cref="JumpFactor"/> times the stream's pace, so a slow but steady stream is not cut at every
    /// frame. The first step of a session has nothing to be compared with and is only held to
    /// <see cref="MaxSampleDuration"/>. A step backward, or no step at all, is always a jump: a file cannot hold it.
    /// </summary>
    public TimeSpan JumpTolerance { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// See <see cref="JumpTolerance"/>. The pace is learnt from any step up to <see cref="MaxSampleDuration"/>, long
    /// ones included: a camera really sending a frame every 10 s must become the pace, and two long steps in a row
    /// mean exactly that (a pause is followed by a burst of frames, not by another pause).
    /// </summary>
    public int JumpFactor { get; init; } = 4;

    /// <summary>
    /// A stream that sends keyframes every G seconds can fall silent for about G seconds between two of them without
    /// anything being wrong, so a forward step is not a jump up to this many times the group of pictures measured
    /// between the last two keyframes (0 before two have been seen). See <see cref="JumpTolerance"/>.
    /// </summary>
    public double JumpGopFactor { get; init; } = 2.5;

    /// <summary>
    /// The most the group of pictures can raise the threshold to, so that a camera whose pauses stretch its groups
    /// (a pause inside a group counts in its length) cannot talk the recorder into stretching one frame over a real
    /// outage. Well under the 20 s silence timeout of a session.
    /// </summary>
    public TimeSpan JumpGopCap { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A stream that delivers no frame for at least this long (or twice its frame interval, when that is more) while the
    /// connection stays up has a gap there in its own coverage (<see cref="Bullseye.Media.Storage.DropCause.Stall"/>). The recording is not
    /// touched: the file holds the pause as one long frame. Zero turns the marking off.
    /// </summary>
    public TimeSpan GapThreshold { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The most gaps one segment gets. Past it the two nearest gaps are merged (only the footage between those two counts
    /// as gap), so a stream that stalls without end costs a bounded number of records.
    /// </summary>
    public int MaxGapsPerSegment { get; init; } = 12;

    /// <summary>
    /// The most bytes one group of pictures may hold while it waits for its end. A camera that
    /// never sends another keyframe would otherwise use up the memory. A group that passes this is
    /// dropped and the segment ends there.
    /// </summary>
    public long MaxGopBytes { get; init; } = 32 * 1024 * 1024;

    /// <summary>
    /// While storing keeps failing, an Error line is written for the first failure and then at
    /// most once per this much stream time, with the number of failures that were not logged.
    /// </summary>
    public TimeSpan FailureLogInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How many keyframe groups in a row the writer must refuse because their parameter sets do not parse as the session's codec
    /// (a camera whose codec was changed without dropping the connection) before the recorder asks for a new session.
    /// </summary>
    public int RestartAfterRefusedGroups { get; init; } = 2;

    /// <summary>The least time between two asks for a new session, on the clock of <see cref="Time"/>: a camera that stays wrong is not asked of in a loop.</summary>
    public TimeSpan RestartCooldown { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The clock <see cref="RestartCooldown"/> is measured on.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <summary>
/// What a recorder has done since it was made. <paramref name="FramesDropped"/> counts every
/// frame that was received and is in no file: before the first keyframe, after a break until the
/// next keyframe, in a group that could not be written, and in a segment the store refused.
/// </summary>
public readonly record struct RecorderCounters(
    long SegmentsCompleted,
    long FragmentsWritten,
    long FramesWritten,
    long FramesDropped,
    long StorageFailures,
    long BytesWritten);

/// <summary>
/// What a recorder did with audio since it was made (D3, D5, D9). <paramref name="FramesWritten"/>: frames in a file, the
/// silent ones included. <paramref name="FramesFilled"/>: of those, the silent frames written where the camera sent none.
/// <paramref name="FramesDropped"/>: frames of the camera's the recorder took and wrote to no file (late past what was
/// written, or refused by the writer); what the write queue refused is the feed's count.
/// </summary>
public readonly record struct AudioRecorderCounters(long FramesWritten, long FramesFilled, long FramesDropped);

/// <summary>A stall of a stream as the recorder marked it: when it began (stream time, UTC) and how long it lasted.</summary>
public sealed record StallMark(DateTimeOffset Start, TimeSpan Length);
