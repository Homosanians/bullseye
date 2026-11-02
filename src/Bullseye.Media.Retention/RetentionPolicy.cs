using Bullseye.Media.Domain;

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
    /// How long event footage is kept, in both streams. Null means <see cref="TotalDays"/>. Under
    /// <see cref="RetentionStrategy.Space"/> nothing expires by it: event footage older than this counts as regular footage.
    /// The event target is the larger of this and the target the segment has as regular footage
    /// (<see cref="TotalDays"/> for sub, <see cref="HighQualityDays"/> for main when <see cref="Tiered"/>),
    /// so a value below those changes nothing: an event never shortens a segment's life.
    /// </summary>
    public required double? EventDays { get; init; }

    /// <summary>
    /// <c>retention.high_quality_share</c>, used under <see cref="RetentionStrategy.Space"/> only: the percent of the
    /// camera's space that is the main stream's, from 10 to 90. Not required, so that a configuration saved before
    /// the strategy existed still loads; it is then the default.
    /// </summary>
    public int HighQualityShare { get; init; } = RetentionLimits.DefaultHighQualityShare;

    /// <summary>What <see cref="HighQualityShare"/> divides: the history (default) or the space. Space strategy only.</summary>
    public QualitySplit QualitySplit { get; init; } = QualitySplit.Time;

    /// <summary>
    /// <c>retention.max_days</c>, used under <see cref="RetentionStrategy.Space"/> only: nothing older is kept,
    /// whatever the space; from 1 to 3650. Null is no cap.
    /// </summary>
    public double? MaxDays { get; init; }

    /// <summary>
    /// <c>retention.alert_hq_days</c>, under both strategies: how long the main-stream copy of alert footage (counted events that
    /// are alerts, <see cref="RecordedEvent.Alert"/>) is kept. Under the days strategy it outlasts <see cref="HighQualityDays"/> up to
    /// this; under the space strategy, younger alert footage goes for space last of its main stream, never at the sub stream's
    /// cost. From 0 to 3650; zero is off. Not required: a sender that predates the setting meant off, so off it is.
    /// </summary>
    public double AlertHqDays { get; init; }

    /// <summary>
    /// <c>retention.event_share</c>, used under <see cref="RetentionStrategy.Space"/> only: the most of a stream's budget, in percent,
    /// that event footage holds; the oldest beyond it counts as regular footage. From 10 to 90. Not required: a sender that predates
    /// the setting meant half, so half it is.
    /// </summary>
    public int EventShare { get; init; } = RetentionLimits.DefaultEventShare;

    /// <summary>
    /// <c>recording.audio_retention_days</c> (D18): past this many days a segment's audio is overwritten in place and its
    /// picture is kept. Null is the video's retention, so audio goes only with its segment. Not required, so that a
    /// configuration saved before the setting existed still loads.
    /// </summary>
    public double? AudioRetentionDays { get; init; }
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

    /// <summary>How footage ages out. Not required: a policy that does not say is <see cref="RetentionStrategy.Days"/>.</summary>
    public RetentionStrategy Strategy { get; init; } = RetentionStrategy.Days;

    /// <summary>Under the space strategy: how the limit is divided between cameras. Default equal time.</summary>
    public CameraSharing CameraSharing { get; init; } = CameraSharing.EqualTime;

    /// <summary>
    /// Under <see cref="RetentionStrategy.Space"/>: the cameras that record now. A camera with footage that is not in
    /// the set is switched off (or removed): its budget is what it holds. Null means every camera with footage records.
    /// </summary>
    public IReadOnlySet<string>? RecordingCameras { get; init; }

    /// <summary>
    /// Under <see cref="RetentionStrategy.Space"/>: the cameras the box has, recording or not. A camera with footage that is not in the set
    /// was removed: its footage has no budget, so it goes first when space is needed, oldest first, and only as much as the limit needs.
    /// Null means every camera with footage is still there.
    /// </summary>
    public IReadOnlySet<string>? ConfiguredCameras { get; init; }
}
