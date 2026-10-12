using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>One closed segment on the volume, as the index knows it. It covers [start, start + duration).</summary>
public readonly record struct RecordedSegment(SegmentId Id, TimeSpan Duration, long SizeBytes);

/// <summary>
/// One event on one camera. Whether its source and kind count (<c>events.counted</c>) and how much footage
/// around it is protected are decided by the caller; the planner only reads the result.
/// A counted event protects the closed range [start − pre-roll, end + post-roll]. While the event is still in
/// progress (<paramref name="EndUtc"/> is null) the range runs to "now".
/// </summary>
public readonly record struct RecordedEvent(
    string CameraId,
    DateTimeOffset StartUtc,
    DateTimeOffset? EndUtc,
    bool Counted,
    TimeSpan PreRoll,
    TimeSpan PostRoll);

/// <summary>A clip locked by hand: the closed range [start, end] on one camera, in both streams.</summary>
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
    /// </summary>
    public required long? FilesystemCapacityBytes { get; init; }
}
