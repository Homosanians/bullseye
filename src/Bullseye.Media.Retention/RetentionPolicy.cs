namespace Bullseye.Media.Retention;

/// <summary>
/// The retention settings of one camera, already resolved from the setting layers. The names are those of
/// the settings catalog (<c>retention.total_days</c>, <c>retention.tiered</c>, <c>retention.high_quality_days</c>,
/// <c>retention.event_days</c>). Every member is required, so a forgotten one cannot become zero unnoticed.
/// <para>
/// Days are numbers here, not integers, so that a broken value (NaN, infinity) can be told from a good one;
/// a valid value is from 1 to <see cref="RetentionPlanner.MaxDays"/>.
/// </para>
/// </summary>
public sealed record CameraRetention
{
    /// <summary>How long the sub stream is kept, and the main stream too unless <see cref="Tiered"/>.</summary>
    public required double TotalDays { get; init; }

    /// <summary>The high/low quality feature: the main stream is kept for <see cref="HighQualityDays"/> only.</summary>
    public required bool Tiered { get; init; }

    /// <summary>
    /// How long the main stream is kept when <see cref="Tiered"/>; then it must be set and must not exceed
    /// <see cref="TotalDays"/>. Without <see cref="Tiered"/> it is not read and may hold anything.
    /// </summary>
    public required double? HighQualityDays { get; init; }

    /// <summary>
    /// How long event footage is kept, in both streams. Null means <see cref="TotalDays"/>.
    /// The event target is the larger of this and the target the segment has as regular footage
    /// (<see cref="TotalDays"/> for sub, <see cref="HighQualityDays"/> for main when <see cref="Tiered"/>),
    /// so a value below those changes nothing: an event never shortens a segment's life.
    /// </summary>
    public required double? EventDays { get; init; }
}

/// <summary>
/// The retention policy of the recordings location. A camera listed in <see cref="Cameras"/> uses that entry
/// whole; every other camera uses <see cref="Global"/>. Merging single settings across layers is the settings
/// resolver's work, so an override here is written as <c>Global with { ... }</c>.
/// </summary>
public sealed record RetentionPolicy
{
    public required CameraRetention Global { get; init; }

    public required IReadOnlyDictionary<string, CameraRetention> Cameras { get; init; }

    /// <summary>
    /// The configured limit in bytes for all segments together (<c>storage.space_limit_bytes</c>, or the
    /// percent already turned into bytes by the caller). Exactly this much is allowed.
    /// </summary>
    public required long SpaceLimitBytes { get; init; }

    /// <summary>
    /// True when the user set <see cref="SpaceLimitBytes"/> as bytes (<c>storage.space_limit_bytes</c>); false when
    /// it is the percent of the volume (<c>storage.space_limit_percent</c>, 90 % unless changed). Either way a
    /// filesystem figure below the limit becomes the limit; only a limit set as bytes raises
    /// <see cref="RetentionAlertKind.LimitUnreachable"/> then, because a percent is a share of a volume that other
    /// data may fill, and capping it at what the volume can hold is what it means.
    /// </summary>
    public required bool SpaceLimitIsExplicit { get; init; }
}
