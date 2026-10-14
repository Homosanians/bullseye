using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Media.Recording;

/// <summary>
/// How a segment stands after one more fragment. <paramref name="SizeBytes"/> is the whole file so
/// far, header included. <paramref name="DurationTicks"/> is its length in 90 kHz ticks, exactly
/// as the file's fragments add up (stream time, which can differ slightly from wall time while the
/// timeline slews). <paramref name="FragmentOffset"/> is where the new fragment begins in the file:
/// the byte at which its <c>moof</c> box starts. <paramref name="FragmentTimeTicks"/> is when its
/// first frame, always a keyframe, is shown, counted from the segment's start; it is the fragment's
/// <c>tfdt</c>.
/// </summary>
public readonly record struct SegmentGrowth(long SizeBytes, long DurationTicks, long FragmentOffset, long FragmentTimeTicks)
{
    /// <summary>
    /// The keyframe entry the segment index takes for this fragment. The index stores 32 bits: a
    /// segment of 4 GiB or more saturates there (the index documents it).
    /// </summary>
    public KeyframeEntry Keyframe => new(Saturate(FragmentTimeTicks), Saturate(FragmentOffset));

    private static uint Saturate(long value) => value <= 0 ? 0 : value >= uint.MaxValue ? uint.MaxValue : (uint)value;
}

/// <summary>
/// Where a recorder reports what it does to segments, for the index. This is the seam the media
/// core connects (Task 20); the recorder knows nothing of what is behind it.
/// <para>
/// Order, for one segment: <see cref="Opened"/> once, <see cref="Grown"/> once per fragment,
/// <see cref="Closed"/> once. A segment that could not be begun in the store is not reported at all.
/// <see cref="Dropped"/> is not tied to a segment and may come between the others. One recorder's
/// reports arrive in the order they were made.
/// </para>
/// <para>
/// What each report says is already true of the store when it is made. <see cref="Opened"/>: the
/// store's <c>Begin</c> returned, so the header is in the file and the file has its final name.
/// <see cref="Grown"/>: the fragment's <c>Append</c> returned, so it is handed to the operating system
/// (not synced: a power failure can still take it). <see cref="Closed"/> with <c>completed</c>
/// true: <c>Complete</c> returned, so the segment is synced; with false: the segment was abandoned
/// (a storage failure, or <c>Complete</c> itself failed) and its file stays with whatever was
/// appended. Sizes are the file's size at that step.
/// </para>
/// <para>
/// Threading, the point of the contract: the recorder never calls these on the thread that feeds it.
/// A report is put in a queue by the recording thread, which costs it a lock and nothing else, and a
/// pool thread delivers the queue to these delegates one report at a time, in order, for as long as
/// the queue is not empty. So a delegate may be slow, may block, and may throw, and none of it costs
/// the recording a frame, a write, or a different cut. A delegate that throws loses only that
/// report: the exception is counted (<c>bullseye.recorder.report_failures</c>), logged at Warning
/// for the first and every thousandth, and the next report is delivered. A delegate that blocks
/// holds one pool thread and the reports behind it, which wait in memory: segment and drop reports
/// are all kept (a few dozen bytes per segment), but at most 1,024 <see cref="Grown"/> reports wait at once. Past
/// that a growth report is left out and counted (<c>bullseye.recorder.reports_dropped</c>); the next
/// one carries the whole size and length again, so only the keyframe entries of the left-out
/// fragments are missing. Delegates of different recorders may run at the same time, so
/// a receiver that is shared must serialize itself.
/// </para>
/// <para>
/// Reports lag the recorder, and are lost with the process: segments open at a crash are reported
/// to nobody, and the index finds their files at the next start.
/// </para>
/// </summary>
public sealed class SegmentEvents
{
    /// <summary>A segment was begun; the second argument is the size of its header, which is the file's size so far.</summary>
    public Action<SegmentId, long> Opened { get; init; } = static (_, _) => { };

    /// <summary>A fragment was appended.</summary>
    public Action<SegmentId, SegmentGrowth> Grown { get; init; } = static (_, _) => { };

    /// <summary>The segment is finished; the second argument says whether the store made it durable.</summary>
    public Action<SegmentId, bool> Closed { get; init; } = static (_, _) => { };

    /// <summary>
    /// A stretch of video the recorder received and could not store: its bounds are the ones gapcheck
    /// finds as the gap in the files, to the millisecond. A stretch that never arrived (the camera
    /// was away; frames before the first keyframe or after a break) is not a drop.
    /// </summary>
    public Action<DropRange> Dropped { get; init; } = static _ => { };
}
