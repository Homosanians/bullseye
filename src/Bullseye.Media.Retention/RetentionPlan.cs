using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>Why a segment is on the deletion list.</summary>
public enum DeletionRule
{
    /// <summary>Older than its quality tier allows (main N days, sub M days).</summary>
    ExpiredTier,

    /// <summary>Protected by an event whose retention class has passed.</summary>
    ExpiredEventClass,

    /// <summary>Events only: no event claimed it within the hold window.</summary>
    UnprotectedPastHoldWindow,

    /// <summary>Not expired, but the volume is over its high-water mark and the camera is within its share.</summary>
    SpacePressure,

    /// <summary>Not expired, but the volume is over its high-water mark and the camera is over its share.</summary>
    Fairness,
}

/// <summary>Something the UI must tell the user about a plan.</summary>
public enum RetentionAlert
{
    /// <summary>Space pressure removes footage before its retention has passed.</summary>
    RetentionTargetNotMet,

    /// <summary>Space pressure removes footage that an event still protects.</summary>
    EventProtectedFootageDeleted,
}

/// <summary>One segment to delete and the rule that condemned it.</summary>
public readonly record struct Deletion(SegmentId Segment, DeletionRule Rule);

/// <summary>What a plan amounts to: the bytes it frees and what the user should hear about it.</summary>
public sealed record RetentionSummary(long BytesFreed, bool TargetMissed, IReadOnlyList<RetentionAlert> Alerts);

/// <summary>The segments to delete, in the order to delete them, and the summary.</summary>
public sealed record RetentionPlan(IReadOnlyList<Deletion> Deletions, RetentionSummary Summary);
