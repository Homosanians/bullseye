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
    /// <summary>The policy or the snapshot holds a value that makes no sense. Nothing is deleted.</summary>
    PolicyInvalid,

    /// <summary>Locked footage alone is over the limit. Only expired footage is deleted.</summary>
    LockedExceedsLimit,

    /// <summary>The configured limit is more than the filesystem can hold, so the smaller figure is used.</summary>
    LimitUnreachable,
}

/// <summary>
/// Something the UI must tell the user about a plan. For <see cref="RetentionAlertKind.PolicyInvalid"/>,
/// <paramref name="Field"/> names the offending value by its settings path (<c>retention.total_days</c>,
/// <c>cameras[gate].retention.event_days</c>) or its place in the snapshot (<c>segments.size_bytes</c>);
/// for the other kinds it is <c>storage.space_limit_bytes</c>.
/// </summary>
public readonly record struct RetentionAlert(RetentionAlertKind Kind, string Field);

/// <summary>How far back one camera's regular footage reaches under the plan, in days.</summary>
public readonly record struct CameraReach(string CameraId, double SubDays, double MainDays);

/// <summary>
/// What a plan amounts to.
/// <paramref name="CutoffAgeDays"/> is the system-wide cutoff age A that space pressure reached, null when
/// pressure deleted nothing. <paramref name="EventCutoffAgeDays"/> is the age of the youngest event segment
/// that pressure deleted, null when it deleted none. <paramref name="Cameras"/> is ordered by camera id.
/// </summary>
public sealed record RetentionSummary(
    long BytesBefore,
    long BytesAfter,
    double? CutoffAgeDays,
    double? EventCutoffAgeDays,
    IReadOnlyList<CameraReach> Cameras);

/// <summary>The segments to delete, in the order they were chosen, the alerts and the summary.</summary>
public sealed record RetentionPlan(IReadOnlyList<Deletion> Deletions, IReadOnlyList<RetentionAlert> Alerts, RetentionSummary Summary);
