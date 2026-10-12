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
    /// How far a frame may be from the one before it without that being a jump. A forward step is a
    /// jump when it is longer than this and also longer than <see cref="JumpFactor"/> times the step
    /// before it, so a slow but steady stream is not cut at every frame, and neither is a stream whose
    /// frame rate drops for a moment. The first step of a session has nothing to be compared with
    /// and is only held to <see cref="MaxSampleDuration"/>. A step backward, or no step at all, is
    /// always a jump: a file cannot hold it.
    /// </summary>
    public TimeSpan JumpTolerance { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>See <see cref="JumpTolerance"/>.</summary>
    public int JumpFactor { get; init; } = 4;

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
