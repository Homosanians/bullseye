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

    /// <summary>
    /// Under the space strategy: the total was over the limit and the stream held more than its budget, so its oldest
    /// footage goes. Footage that goes for the limit alone, with no stream over its budget, is
    /// <see cref="SpacePressure"/>.
    /// </summary>
    OverBudget,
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
    /// One row of the snapshot makes no sense. A segment row is left alone and counted, and so is every row
    /// that shares its id. A lock row, or an event row that counts, holds back every deletion on its camera,
    /// or the whole plan when the row names no camera. An event row that does not count is ignored.
    /// </summary>
    SnapshotRowInvalid,

    /// <summary>The filesystem figure is zero or less. It is treated as absent: the configured limit is used alone.</summary>
    FilesystemFigureInvalid,

    /// <summary>
    /// What is kept after the plan is still over the limit, because what remains may not be deleted:
    /// locked footage, footage of a held-back camera, invalid segment rows. The alert carries the bytes
    /// over the limit and the bytes that could not be planned.
    /// </summary>
    LimitNotMet,

    /// <summary>The configured limit is more than the filesystem can hold, so the smaller figure is used.</summary>
    LimitUnreachable,

    /// <summary>
    /// Protected event footage (younger than its stream's event days, or within its share) was deleted for space, because
    /// nothing else that may go was left. One alert per camera and stream, under either strategy; it carries the camera, the stream, the
    /// days asked (in days mode) and how far back the stream's event footage still reaches.
    /// </summary>
    EventTargetNotMet,
}

/// <summary>
/// Something the UI must tell the user about a plan. <paramref name="Field"/> names the offending value:
/// for <see cref="RetentionAlertKind.PolicyInvalid"/> its settings path (<c>retention.total_days</c>,
/// <c>cameras[gate].retention.event_days</c>) or the missing list (<c>segments</c>); for
/// <see cref="RetentionAlertKind.SnapshotRowInvalid"/> the list and the member (<c>segments.size_bytes</c>,
/// <c>events.end</c>); for <see cref="RetentionAlertKind.FilesystemFigureInvalid"/>
/// <c>filesystem_capacity_bytes</c>; for the other kinds <c>storage.space_limit_bytes</c>.
/// </summary>
public sealed record RetentionAlert(RetentionAlertKind Kind, string Field)
{
    /// <summary>The camera of the invalid row, when the row names one.</summary>
    public string? CameraId { get; init; }

    /// <summary>The id of the invalid segment row, or of the invalid row that a well-formed one shares its id with.</summary>
    public SegmentId? Segment { get; init; }

    /// <summary>The start of the invalid event or lock row.</summary>
    public DateTimeOffset? StartUtc { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.LockedExceedsLimit"/>: the bytes of locked footage.</summary>
    public long? LockedBytes { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.LockedExceedsLimit"/> and <see cref="RetentionAlertKind.LimitNotMet"/>: the effective limit.</summary>
    public long? LimitBytes { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.LimitNotMet"/>: how many bytes what is kept is over the limit.</summary>
    public long? OverLimitBytes { get; init; }

    /// <summary>
    /// For <see cref="RetentionAlertKind.LimitNotMet"/>: the bytes that could not be planned for deletion
    /// (locked footage, footage of held-back cameras, invalid segment rows).
    /// </summary>
    public long? UnplannableBytes { get; init; }

    /// <summary>For <see cref="RetentionAlertKind.EventTargetNotMet"/>: the stream whose protected event footage went.</summary>
    public StreamRole? Stream { get; init; }

    /// <summary>
    /// For <see cref="RetentionAlertKind.EventTargetNotMet"/> in days mode: the stream's event days, or its event cap
    /// (<c>retention.cap_event_hq</c>, <c>cap_event_lq</c>) in days when that is shorter, which the alert's field then names. Null in
    /// share mode, whose target is a share of the space, not an age.
    /// </summary>
    public double? MinimumDays { get; init; }

    /// <summary>
    /// For <see cref="RetentionAlertKind.EventTargetNotMet"/>: the age in days, from its end, of the newest protected event footage of the
    /// stream the plan deletes. The stream's event footage reaches back about this far, short of its days by the rest.
    /// </summary>
    public double? EventReachDays { get; init; }
}

/// <summary>
/// How far back the regular footage of one camera reaches after space pressure, in days: sub is the smaller
/// of the system-wide cutoff and <c>total_days</c>, main the same shrunk by <c>high_quality_days / total_days</c>
/// when tiered, and each no longer than its stream's regular cap (<c>retention.cap_regular_lq</c>,
/// <c>cap_regular_hq</c>) when one is set. Both are null when pressure deleted nothing; then the policy alone decides.
/// </summary>
public readonly record struct CameraReach(string CameraId, double? SubDays, double? MainDays);

/// <summary>
/// What a plan amounts to.
/// <paramref name="CutoffAgeDays"/> is the system-wide cutoff age A that space pressure reached: null when
/// pressure deleted nothing, zero once it deleted all regular footage that may go, and never negative.
/// <paramref name="EventCutoffAgeDays"/> is the age of the youngest event segment that pressure deleted,
/// null when it deleted none, never negative. <paramref name="Cameras"/> is ordered by camera id.
/// <paramref name="InvalidRows"/> counts every invalid snapshot row; the plan lists an alert for the first
/// <see cref="RetentionPlanner.MaxRowAlerts"/> of them only. Invalid segment rows count in both byte
/// figures, the rows of one id once, with a size of zero or more.
/// <paramref name="LimitBytes"/> is the effective limit: the smaller of the configured limit and the
/// filesystem figure. <paramref name="BytesAfter"/> above it means the limit was not met.
/// </summary>
public sealed record RetentionSummary(
    long BytesBefore,
    long BytesAfter,
    double? CutoffAgeDays,
    double? EventCutoffAgeDays,
    IReadOnlyList<CameraReach> Cameras,
    int InvalidRows,
    long LimitBytes)
{
    /// <summary>Under the space strategy: the budget and the estimates of every stream. Empty under days.</summary>
    public IReadOnlyList<StreamBudget> Streams { get; init; } = [];

    /// <summary>
    /// The bytes of the snapshot's segments a lock covers (cases), each once, kept whatever the limit. Of a window, only what the
    /// window shows: the executor counts the whole index's itself.
    /// </summary>
    public long LockedBytes { get; init; }
}

/// <summary>The segments to delete, in the order they were chosen, the alerts and the summary.</summary>
public sealed record RetentionPlan(IReadOnlyList<Deletion> Deletions, IReadOnlyList<RetentionAlert> Alerts, RetentionSummary Summary);
