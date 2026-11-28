using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// The retention settings of one camera, already resolved from the setting layers. The names are those of
/// the settings catalog (<c>retention.total_days</c>, <c>retention.tiered</c>, <c>retention.high_quality_days</c>,
/// <c>retention.event_mode</c> and the rest). The first three are required, so a forgotten one cannot become zero unnoticed.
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
    /// <c>retention.event_mode</c>: how event footage is kept, under both strategies. Not required: a sender that
    /// predates the setting is read as off, and the media core's own stored configuration maps its old event days on load.
    /// </summary>
    public EventFootageMode EventMode { get; init; } = EventFootageMode.Off;

    /// <summary>
    /// <c>retention.event_hq_days</c>, read in <see cref="EventFootageMode.Days"/> only: how long main-stream event footage is kept, 1 to
    /// 3650. Under the days strategy its target is the larger of this and the segment's regular target (an event never shortens a
    /// segment's life); under the space strategy nothing expires by it, and younger event footage goes for space last of its stream.
    /// </summary>
    public double EventHighQualityDays { get; init; } = RetentionLimits.DefaultEventDays;

    /// <summary><c>retention.event_lq_days</c>: as <see cref="EventHighQualityDays"/>, for the sub stream.</summary>
    public double EventLowQualityDays { get; init; } = RetentionLimits.DefaultEventDays;

    /// <summary>
    /// <c>retention.event_space_percent</c>, read in <see cref="EventFootageMode.Share"/> only: the most of the space allocated to
    /// recordings, in percent, that the camera's event footage may hold, 1 to 90 (see <see cref="EventFootageRules"/> for how it is
    /// divided between the streams).
    /// </summary>
    public int EventSpacePercent { get; init; } = RetentionLimits.DefaultEventSpacePercent;

    /// <summary><c>retention.event_quality</c>: which streams' event footage the mode keeps. Read unless the mode is off.</summary>
    public EventFootageQuality EventQuality { get; init; } = EventFootageQuality.Split;

    /// <summary>
    /// <c>retention.event_quality_own</c>, read in <see cref="EventFootageMode.Share"/> with <see cref="EventFootageQuality.Split"/> only:
    /// false follows the camera's own split; true splits the share by <see cref="EventHighQualityShare"/>.
    /// </summary>
    public bool EventQualityOwn { get; init; }

    /// <summary>
    /// <c>retention.event_hq_share</c>, read with <see cref="EventQualityOwn"/> only: the part of the event share, in percent, that is the
    /// main stream's, 10 to 90.
    /// </summary>
    public int EventHighQualityShare { get; init; } = RetentionLimits.DefaultHighQualityShare;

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
    /// <c>retention.cap_regular_hq</c>, read under both strategies: regular main-stream footage older than this goes, whatever the space.
    /// It never cuts event footage the mode covers below its event cell (<see cref="EventFootageRules.Target"/>). From 1 hour to 3650 days;
    /// null is no cap.
    /// </summary>
    public TimeSpan? RegularHighQualityCap { get; init; }

    /// <summary><c>retention.cap_regular_lq</c>: as <see cref="RegularHighQualityCap"/>, for regular sub-stream footage.</summary>
    public TimeSpan? RegularLowQualityCap { get; init; }

    /// <summary>
    /// <c>retention.cap_event_hq</c>, read under both strategies: it shortens the event cell of main-stream event footage the mode covers
    /// (<see cref="EventFootageRules.Target"/>). That footage is kept the longer of its event cell and its regular cell, so this cap never
    /// makes it go before the regular footage of its stream. From 1 hour to 3650 days; null is no cap.
    /// </summary>
    public TimeSpan? EventHighQualityCap { get; init; }

    /// <summary><c>retention.cap_event_lq</c>: as <see cref="EventHighQualityCap"/>, for sub-stream event footage.</summary>
    public TimeSpan? EventLowQualityCap { get; init; }

    /// <summary>
    /// <c>events.hold_window</c> of a camera whose <c>recording.mode</c> is Events only; null for Always and Never. Regular footage, footage
    /// no kept event's padded range overlaps, is kept this long from its end and no longer (<see cref="EventFootageRules.Held"/>); event
    /// footage is kept as the rest of the retention says. Not required: a sender that predates Events only is read as Always.
    /// </summary>
    public TimeSpan? EventsOnlyHold { get; init; }

    /// <summary>
    /// When the camera became Events only (as another recorder does): the hold cuts only footage that starts at or after it, and
    /// footage recorded before keeps its retention. The media core records it when a configuration that turns the hold on takes effect
    /// (<c>EventsOnlySince.Stamp</c>) and keeps it while the hold stays on. Null with a hold cuts nothing.
    /// </summary>
    public DateTimeOffset? EventsOnlySince { get; init; }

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
