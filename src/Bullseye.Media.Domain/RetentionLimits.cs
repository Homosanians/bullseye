namespace Bullseye.Media.Domain;

/// <summary>
/// The range of a number of retention days, shared by the control plane's settings validator and the
/// media core's retention planner, so that a value the settings accept is never one the planner turns
/// into an invalid policy (which deletes nothing and lets the disk fill).
/// </summary>
public static class RetentionLimits
{
    public const int MinDays = 1;

    /// <summary>About 274 years: far beyond any disk, and well inside the arithmetic the planner does with days.</summary>
    public const int MaxDays = 100_000;

    /// <summary>The most days <c>retention.max_days</c> takes (ten years): the cap that privacy rules ask for.</summary>
    public const int MaxCapDays = 3650;

    /// <summary>The least <c>retention.high_quality_share</c>, in percent of a camera's space.</summary>
    public const int MinHighQualityShare = 10;

    /// <summary>The most <c>retention.high_quality_share</c>, in percent of a camera's space.</summary>
    public const int MaxHighQualityShare = 90;

    /// <summary>The share a camera has when nothing says otherwise.</summary>
    public const int DefaultHighQualityShare = 30;

    /// <summary>The least <c>retention.event_space_percent</c>, in percent of the space allocated to recordings.</summary>
    public const int MinEventSpacePercent = 1;

    /// <summary>The most <c>retention.event_space_percent</c>, in percent of the space allocated to recordings.</summary>
    public const int MaxEventSpacePercent = 90;

    /// <summary>The share of the space event footage may take when nothing says otherwise.</summary>
    public const int DefaultEventSpacePercent = 20;

    /// <summary>
    /// What <c>retention.event_hq_days</c> and <c>retention.event_lq_days</c> start at: the total days' starting value. Both take
    /// <see cref="MinDays"/> to <see cref="MaxCapDays"/>.
    /// </summary>
    public const int DefaultEventDays = 30;
}
