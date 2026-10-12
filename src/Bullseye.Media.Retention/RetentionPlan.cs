using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>What kind of footage a deleted segment was.</summary>
public enum FootageClass
{
    /// <summary>No counted event touches it.</summary>
    Regular,

    /// <summary>It overlaps a counted event's protected range.</summary>
    Event,
}

/// <summary>Why a segment is on the deletion list.</summary>
public enum DeletionReason
{
    /// <summary>Its retention has passed.</summary>
    Expired,

    /// <summary>Its retention has not passed, but the segments do not fit the space limit.</summary>
    SpacePressure,
}

/// <summary>One segment to delete. The camera and the stream are part of <paramref name="Segment"/>.</summary>
public readonly record struct Deletion(SegmentId Segment, long Bytes, FootageClass Class, DeletionReason Reason);

public enum RetentionAlertKind
{
    /// <summary>The policy holds a value that makes no sense, or a whole list is missing. Nothing is deleted.</summary>
    PolicyInvalid,

    /// <summary>
    /// Locked footage alone is over the limit, so the limit cannot be met. Everything else that may go is
    /// deleted all the same. The alert carries the locked bytes and the limit.
    /// </summary>
    LockedExceedsLimit,

    /// <summary>
    /// One row of the snapshot makes no sense. A segment row is left alone and counted; an event or lock row
    /// holds back every deletion on its camera, or the whole plan when the row names no camera.
    /// </summary>
    SnapshotRowInvalid,

    /// <summary>The configured limit is more than the filesystem can hold, so the smaller figure is used.</summary>
    LimitUnreachable,
}

/// <summary>
/// Something the UI must tell the user about a plan. <paramref name="Field"/> names the offending value:
/// for <see cref="RetentionAlertKind.PolicyInvalid"/> its settings path (<c>retention.total_days</c>,
/// <c>cameras[gate].retention.event_days</c>) or the missing list (<c>segments</c>); for
/// <see cref="RetentionAlertKind.SnapshotRowInvalid"/> the list and the member (<c>segments.size_bytes</c>,
/// <c>events.end</c>); for the other kinds <c>storage.space_limit_bytes</c>.
/// </summary>
public sealed record RetentionAlert(RetentionAlertKind Kind, string Field)
{
    /// <summary>The camera of the invalid row, when the row names one.</summary>
    public string? CameraId { get; init; }

    /// <summary>The invalid segment row's id.</summary>
    public SegmentId? Segment { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.LockedExceedsLimit"/>: the bytes of locked footage.</summary>
    public long? LockedBytes { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.LockedExceedsLimit"/>: the effective limit they exceed.</summary>
    public long? LimitBytes { get; init; }
}

/// <summary>How far back one camera's regular footage reaches under the plan, in days.</summary>
public readonly record struct CameraReach(string CameraId, double SubDays, double MainDays);

/// <summary>
/// What a plan amounts to.
/// <paramref name="CutoffAgeDays"/> is the system-wide cutoff age A that space pressure reached, null when
/// pressure deleted nothing. <paramref name="EventCutoffAgeDays"/> is the age of the youngest event segment
/// that pressure deleted, null when it deleted none. <paramref name="Cameras"/> is ordered by camera id.
/// <paramref name="InvalidRows"/> counts every invalid snapshot row; the plan lists an alert for the first
/// <see cref="RetentionPlanner.MaxRowAlerts"/> of them only. An invalid segment row counts in both byte
/// figures with a size of zero or more.
/// </summary>
public sealed record RetentionSummary(
    long BytesBefore,
    long BytesAfter,
    double? CutoffAgeDays,
    double? EventCutoffAgeDays,
    IReadOnlyList<CameraReach> Cameras,
    int InvalidRows);

/// <summary>The segments to delete, in the order they were chosen, the alerts and the summary.</summary>
public sealed record RetentionPlan(IReadOnlyList<Deletion> Deletions, IReadOnlyList<RetentionAlert> Alerts, RetentionSummary Summary);
