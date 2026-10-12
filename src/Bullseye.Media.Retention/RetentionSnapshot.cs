using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>One closed segment on the volume, as the index knows it.</summary>
public readonly record struct RecordedSegment(SegmentId Id, TimeSpan Duration, long SizeBytes);

/// <summary>
/// One event the control plane reported: which camera, which type, and when it ran.
/// An event whose end is before its start is treated as an instant at its start.
/// </summary>
public readonly record struct RecordedEvent(string CameraId, string Type, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

/// <summary>
/// What one volume holds at one moment: its closed segments and the events that may protect them.
/// The segment still being written is not part of a snapshot. When the same
/// <see cref="SegmentId"/> appears more than once, the first occurrence counts and the rest are ignored.
/// </summary>
public sealed record RetentionSnapshot(IReadOnlyList<RecordedSegment> Segments, IReadOnlyList<RecordedEvent> Events)
{
    public static RetentionSnapshot Empty { get; } = new([], []);
}
