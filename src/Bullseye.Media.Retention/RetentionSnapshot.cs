using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>One closed segment on the volume, as the index knows it. It covers [start, start + duration).</summary>
public readonly record struct RecordedSegment(SegmentId Id, TimeSpan Duration, long SizeBytes);

/// <summary>
/// One event on one camera. Whether its source and kind count (<c>events.counted</c>) and how much footage
/// around it is protected are decided by the caller; the planner only reads the result.
/// A counted event protects the closed range [start − pre-roll, end + post-roll]: a segment that begins on
/// the last instant of the range is covered, one that ends where the range begins is not. While the event
/// is still in progress (<paramref name="EndUtc"/> is null) the range has no upper end.
/// A row that makes no sense (end before start, a negative roll, no camera) holds back every deletion on
/// its camera when it counts, and is reported and ignored when it does not.
/// </summary>
public readonly record struct RecordedEvent(
    string CameraId,
    DateTimeOffset StartUtc,
    DateTimeOffset? EndUtc,
    bool Counted,
    TimeSpan PreRoll,
    TimeSpan PostRoll);

/// <summary>
/// A clip locked by hand: the closed range [start, end] on one camera, in both streams. It protects every
/// segment it shares an instant with: one that begins on the last instant of the range is locked, one that
/// ends where the range begins is not. A row that makes no sense (end before start, no camera) holds back
/// every deletion on its camera.
/// </summary>
public readonly record struct LockedRange(string CameraId, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>
/// What the recordings location holds at one moment. The segment still being written is not part of a snapshot.
/// </summary>
public sealed record RetentionSnapshot
{
    public required IReadOnlyList<RecordedSegment> Segments { get; init; }

    public required IReadOnlyList<RecordedEvent> Events { get; init; }

    public required IReadOnlyList<LockedRange> Locked { get; init; }

    /// <summary>
    /// How many bytes of segments the filesystem can really hold, as the caller measured it.
    /// Null when the figures could not be read; then the configured limit is used alone.
    /// Zero or less is treated the same way and reported.
    /// </summary>
    public required long? FilesystemCapacityBytes { get; init; }

    /// <summary>
    /// Under the space strategy: the figures of every stream that has footage, when <see cref="Segments"/> is only a
    /// window of it (the oldest footage of the streams that must give some up). Null: the segments are all of it, and the
    /// planner derives the figures from them.
    /// </summary>
    public IReadOnlyList<StreamFigure>? Streams { get; init; }

    /// <summary>
    /// Under the space strategy: the bytes of closed footage that are not in <see cref="Segments"/>. They are kept, and
    /// count against the limit. Zero when the segments are all of it.
    /// </summary>
    public long OutsideBytes { get; init; }

    /// <summary>
    /// Under the space strategy, with <see cref="Streams"/> given: the cameras that may have regular footage outside
    /// <see cref="Segments"/>, because one of their streams was not read to the end. Their main-stream event footage under
    /// <c>retention.event_hq_min_days</c> is not deleted by this plan. Null: none. Not read when <see cref="Streams"/> is null.
    /// </summary>
    public IReadOnlySet<string>? PartlyShownCameras { get; init; }
}
