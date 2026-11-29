using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

/// <summary>The layers a setting's value can come from, earliest first. A later layer wins.</summary>
public enum SettingLayer
{
    Default,
    Global,
    Camera,
    Mode,
}

/// <summary>
/// The settings stored at one layer: the global layer, one camera's overrides, or a
/// mode's overrides for one camera. Every setting is optional; a setting left out is
/// inherited from the layer before.
/// </summary>
public sealed record SettingsLayer
{
    public static SettingsLayer Empty { get; } = new();

    public RecordingMode? Mode { get; init; }

    public RecordedStreams? Streams { get; init; }

    public bool? Audio { get; init; }

    /// <summary><c>camera.prefer.video_codecs</c>: the video codecs wanted of the camera, most wanted first (<see cref="WantedCodecs.Video"/>); empty leaves it as it is.</summary>
    public IReadOnlyList<string>? PreferVideoCodecs { get; init; }

    /// <summary><c>camera.prefer.audio_codecs</c>: the audio codecs wanted of the camera, most wanted first (<see cref="WantedCodecs.Audio"/>); empty leaves it as it is.</summary>
    public IReadOnlyList<string>? PreferAudioCodecs { get; init; }

    /// <summary><c>audio.talk_volume</c>: how loud a talk reaches the camera's speaker, in percent of the captured voice.</summary>
    public double? TalkVolume { get; init; }

    /// <summary>
    /// <c>recording.audio_retention_days</c> (D18): past this many days a segment's audio is removed in place. Three states at
    /// a layer, like <see cref="RetentionMaxDays"/>: left out (inherit), a value, or <see cref="OptionalValue.Unset{T}"/> (the
    /// video's retention here).
    /// </summary>
    public OptionalValue<int>? AudioRetentionDays { get; init; }

    /// <summary>Seconds per segment file. Global only.</summary>
    public TimeSpan? SegmentLength { get; init; }

    public TimeSpan? PreRoll { get; init; }

    public TimeSpan? PostRoll { get; init; }

    public TimeSpan? HoldWindow { get; init; }

    /// <summary><c>events.max_duration</c>: the longest a camera state event stays open before the box ends it.</summary>
    public TimeSpan? MaxEventDuration { get; init; }

    /// <summary><c>retention.total_days</c>: how long anything recorded is kept.</summary>
    public int? RetentionTotalDays { get; init; }

    /// <summary><c>retention.tiered</c>: the high/low quality feature.</summary>
    public bool? RetentionTiered { get; init; }

    /// <summary><c>retention.high_quality_days</c>: how long the main stream is kept when tiered.</summary>
    public int? RetentionHighQualityDays { get; init; }

    public double? SpaceLimitPercent { get; init; }

    public OptionalValue<long>? SpaceLimitBytes { get; init; }

    public OptionalValue<long>? WriteQueueBudgetBytes { get; init; }

    public SlowDiskPriority? SlowDiskPriority { get; init; }

    public double? LockedShareWarningPercent { get; init; }

    public TimeSpan? MainSilenceTimeout { get; init; }

    public TimeSpan? SubSilenceTimeout { get; init; }

    /// <summary>Log severity rules. Global only; a layer that sets the list replaces it as a whole.</summary>
    public IReadOnlyList<LogRuleSetting>? LogRules { get; init; }

    /// <summary>The jurisdiction preset. Global only.</summary>
    public string? Jurisdiction { get; init; }

    /// <summary><c>analysis.face_recognition</c>: off unless switched on, per camera or globally.</summary>
    public bool? FaceRecognition { get; init; }

    public UnknownFaceRetention? UnknownFaceRetention { get; init; }

    /// <summary><c>cameras.tls_trust</c>: how a camera's HTTPS certificate is trusted.</summary>
    public CameraTlsTrust? TlsTrust { get; init; }

    /// <summary><c>discovery.multicast</c>: WS-Discovery when Add camera opens. Global only.</summary>
    public bool? Multicast { get; init; }

    /// <summary><c>discovery.network_scan</c>: the unicast network scan when Add camera opens. Global only.</summary>
    public bool? NetworkScan { get; init; }

    /// <summary>
    /// <c>discovery.network_scan_range</c>: the network that scan covers, as <c>192.0.2.0/24</c>;
    /// the empty text means the box's own network. Global only. Which networks are allowed is the
    /// scan's own rule, which the host checks before saving.
    /// </summary>
    public string? NetworkScanRange { get; init; }

    /// <summary><c>retention.strategy</c>: how footage ages out. Global only (one disk).</summary>
    public RetentionStrategy? RetentionStrategy { get; init; }

    /// <summary><c>retention.high_quality_share</c>: the percent of a camera's space kept for its main stream, under the space strategy.</summary>
    public int? RetentionHighQualityShare { get; init; }

    /// <summary>
    /// <c>retention.max_days</c>: nothing is kept longer, under the space strategy. Three states at a layer, like
    /// <see cref="SpaceLimitBytes"/>: left out (inherit), a value, or <see cref="OptionalValue.Unset{T}"/> (no cap here).
    /// </summary>
    public OptionalValue<int>? RetentionMaxDays { get; init; }

    /// <summary>
    /// <c>retention.cap_regular_hq</c>, in hours: regular footage of the main stream is kept no longer, under both strategies. Three states
    /// at a layer, like <see cref="RetentionMaxDays"/>.
    /// </summary>
    public OptionalValue<int>? RetentionCapRegularHq { get; init; }

    /// <summary><c>retention.cap_regular_lq</c>, in hours: the same for the sub stream.</summary>
    public OptionalValue<int>? RetentionCapRegularLq { get; init; }

    /// <summary><c>retention.cap_event_hq</c>, in hours: event footage of the main stream is kept no longer, under both strategies.</summary>
    public OptionalValue<int>? RetentionCapEventHq { get; init; }

    /// <summary><c>retention.cap_event_lq</c>, in hours: the same for the sub stream.</summary>
    public OptionalValue<int>? RetentionCapEventLq { get; init; }

    /// <summary><c>retention.event_mode</c>: how event footage is kept, under both strategies.</summary>
    public RetentionEventMode? RetentionEventMode { get; init; }

    /// <summary><c>retention.event_hq_days</c>: in days mode, how long the main stream's event footage is kept.</summary>
    public int? RetentionEventHqDays { get; init; }

    /// <summary><c>retention.event_lq_days</c>: in days mode, how long the sub stream's event footage is kept.</summary>
    public int? RetentionEventLqDays { get; init; }

    /// <summary><c>retention.event_space_percent</c>: in share mode, the most of the space for recordings event footage takes.</summary>
    public int? RetentionEventSpacePercent { get; init; }

    /// <summary><c>retention.event_quality</c>: which streams' event footage the mode keeps.</summary>
    public RetentionEventQuality? RetentionEventQuality { get; init; }

    /// <summary><c>retention.event_quality_own</c>: in share mode, both streams, the share is split by its own high quality share.</summary>
    public bool? RetentionEventQualityOwn { get; init; }

    /// <summary><c>retention.event_hq_share</c>: the main stream's part of the share, with its own split.</summary>
    public int? RetentionEventHqShare { get; init; }

    /// <summary><c>retention.camera_sharing</c>: how the disk is shared between cameras, under the space strategy. Global only.</summary>
    public RetentionCameraSharing? RetentionCameraSharing { get; init; }

    /// <summary><c>retention.quality_split</c>: whether the high quality share divides the history or the space.</summary>
    public RetentionQualitySplit? RetentionQualitySplit { get; init; }

    /// <summary><c>liveview.seamless_tiles</c>: live tiles touch, like a video wall. Global only.</summary>
    public bool? SeamlessTiles { get; init; }

    /// <summary><c>liveview.quality</c>: which stream the live view plays.</summary>
    public LiveQuality? LiveQuality { get; init; }

    /// <summary><c>liveview.labels</c>: when a live tile shows its name and status. Global only.</summary>
    public LiveLabels? LiveLabels { get; init; }

    /// <summary><c>liveview.dim_when_catching_up</c>: dim the picture while catching up. Global only.</summary>
    public bool? DimWhenCatchingUp { get; init; }

    /// <summary><c>liveview.thumbnails_follow_playback</c>: the thumbnails play the large view's moment. Global only.</summary>
    public bool? ThumbnailsFollowPlayback { get; init; }

    /// <summary><c>liveview.fit</c>: how a picture fills its tile.</summary>
    public PictureFit? LiveFit { get; init; }
    /// <summary><c>ptz.enabled</c>: off, a camera that reports PTZ counts as fixed. Camera only.</summary>
    public bool? PtzEnabled { get; init; }

    /// <summary><c>ptz.return_home_after</c>: idle time after which a PTZ camera goes home; zero means never.</summary>
    public TimeSpan? PtzReturnHomeAfter { get; init; }

    /// <summary><c>ptz.swap_axes</c>: pan and tilt trade places.</summary>
    public bool? PtzSwapAxes { get; init; }

    /// <summary><c>ptz.invert_pan</c>: left and right trade places.</summary>
    public bool? PtzInvertPan { get; init; }

    /// <summary><c>ptz.invert_tilt</c>: up and down trade places.</summary>
    public bool? PtzInvertTilt { get; init; }

    /// <summary><c>ptz.pad</c>: the control the PTZ panel shows.</summary>
    public PtzPad? PtzPad { get; init; }

    /// <summary><c>ptz.button_speed</c>: the speed of a held PTZ button, 0.1 to 1.</summary>
    public double? PtzButtonSpeed { get; init; }

    /// <summary><c>ptz.move_mode</c>: how a click to move moves the camera (the buttons hold a move from the press to the release whatever it is).</summary>
    public PtzMoveMode? PtzMoveMode { get; init; }

    /// <summary><c>ptz.view_pan_share</c>: the share of the absolute pan range the camera's widest picture spans, from its calibration. Per camera only.</summary>
    public double? PtzViewPanShare { get; init; }

    /// <summary><c>ptz.view_tilt_share</c>: the same for tilt.</summary>
    public double? PtzViewTiltShare { get; init; }

    /// <summary><c>cameras.timestamps</c>: whose timestamps the footage gets.</summary>
    public CameraTimestamps? Timestamps { get; init; }

    /// <summary><c>health.stream_down_after</c>: how long a stream sends no video before it counts as down. Read from <c>events.offline_after</c> when a stored layer still has the old name.</summary>
    public TimeSpan? StreamDownAfter { get; init; }

    /// <summary><c>health.flap_count</c>: how many session ends within <see cref="FlapWindow"/> make a stream flapping.</summary>
    public int? FlapCount { get; init; }

    /// <summary><c>health.flap_window</c>: the window <see cref="FlapCount"/> is counted over.</summary>
    public TimeSpan? FlapWindow { get; init; }

    /// <summary><c>health.lost_minutes_per_hour</c>: missing minutes of expected recording within a rolling hour that make a problem.</summary>
    public int? LostMinutesPerHour { get; init; }

    /// <summary><c>health.group_count</c>: cameras down together that make one network problem. Global only.</summary>
    public int? GroupCount { get; init; }

    /// <summary><c>health.group_window</c>: how close together they go down. Global only.</summary>
    public TimeSpan? GroupWindow { get; init; }

    /// <summary><c>health.merge_within</c>: a problem that comes back within this long is the same problem.</summary>
    public TimeSpan? MergeWithin { get; init; }

    /// <summary><c>network.public_url</c>: the https address people outside the box open it by, without a trailing slash. Global only.</summary>
    public string? PublicUrl { get; init; }

    /// <summary><c>logs.audit_days</c>: how long the audit log is kept. Global only.</summary>
    public int? LogsAuditDays { get; init; }

    /// <summary><c>logs.event_days</c>: how long the event log is kept. Global only.</summary>
    public int? LogsEventDays { get; init; }

    /// <summary><c>sessions.idle_limit</c>: a session not used for this long ends (sign out after inactivity). Global only.</summary>
    public TimeSpan? SessionIdleLimit { get; init; }

    /// <summary><c>sessions.longest</c>: a session ends this long after it was opened, however much it is used. Global only.</summary>
    public TimeSpan? SessionLongest { get; init; }

    /// <summary><c>clock.sync</c>: how a camera's clock is kept right.</summary>
    public ClockSyncMode? ClockSync { get; init; }

    /// <summary><c>clock.ntp_server</c>: the NTP server, a host name or an address. Global only.</summary>
    public string? ClockNtpServer { get; init; }

    /// <summary><c>time.zone</c>: an IANA time zone name. Global only.</summary>
    public string? TimeZone { get; init; }

    /// <summary><c>time.clock_format</c>: a 24-hour or a 12-hour clock. Global only.</summary>
    public ClockFormat? TimeClockFormat { get; init; }

    /// <summary><c>time.date_format</c>: the order of day, month and year. Global only.</summary>
    public DateFormat? TimeDateFormat { get; init; }

    /// <summary><c>detection.enabled</c>: the detector runs on the camera.</summary>
    public bool? DetectionEnabled { get; init; }

    /// <summary><c>detection.wake</c>: what wakes the detector, always alone or a set of motion, camera_events and sound (<see cref="Analysis.DetectorWake"/>).</summary>
    public IReadOnlyList<string>? DetectionWake { get; init; }

    /// <summary><c>detection.motion_sensitivity</c>: 1 to 100.</summary>
    public int? MotionSensitivity { get; init; }

    /// <summary><c>detection.motion_event_sensitivity</c>: 1 to 100; what is kept as a motion event, while <see cref="MotionSensitivity"/> wakes the detector.</summary>
    public int? MotionEventSensitivity { get; init; }

    /// <summary><c>detection.rate_fps</c>: the detector's frame-rate cap, 1 to 10.</summary>
    public int? DetectionRateFps { get; init; }

    /// <summary><c>detection.labels</c>: the labels reported; an empty list reports none.</summary>
    public IReadOnlyList<string>? DetectionLabels { get; init; }

    /// <summary><c>detection.min_score</c>: 0.3 to 0.85.</summary>
    public double? DetectionMinScore { get; init; }

    /// <summary><c>detection.min_box_height</c>: percent of the frame height, 0 to 30.</summary>
    public double? DetectionMinBoxHeight { get; init; }

    /// <summary><c>detection.motion_lookback_seconds</c>: 0 to 3; 0 is off.</summary>
    public double? MotionLookbackSeconds { get; init; }

    /// <summary><c>detection.ptz_away_alerts</c>: alert on the whole picture while a PTZ camera is away from home.</summary>
    public bool? PtzAwayAlerts { get; init; }

    /// <summary><c>detection.recheck_skipped</c>: look again later at the frames the detector was too busy for.</summary>
    public bool? DetectionRecheckSkipped { get; init; }

    /// <summary><c>analysis.hw_decode</c>: the AI host's decoder. Global only.</summary>
    public HardwareDecodeMode? HardwareDecode { get; init; }

    /// <summary><c>detection.model</c>: a model registry entry's name. Global only.</summary>
    public string? DetectionModel { get; init; }

    /// <summary><c>notifications.break_time</c>: after a push about a camera, how long the next one about it waits; zero is off.</summary>
    public TimeSpan? NotificationBreakTime { get; init; }

    /// <summary><c>analysis.plates</c>: the licence plates module's switch.</summary>
    public bool? Plates { get; init; }

    /// <summary><c>plates.min_confidence</c>: 0.5 to 0.99.</summary>
    public double? PlateMinConfidence { get; init; }

    /// <summary><c>plates.min_height</c>: pixels of plate height on the main stream, 8 to 200.</summary>
    public int? PlateMinHeight { get; init; }

    /// <summary><c>plates.formats</c>: the plate format ids reads are fitted to, first preferred, each once; empty fits none.</summary>
    public IReadOnlyList<string>? PlateFormats { get; init; }

    /// <summary><c>plates.own_formats</c>: the admin's own plate formats, global only; each joins <c>plates.formats</c>' choices.</summary>
    public IReadOnlyList<OwnPlateFormat>? PlateOwnFormats { get; init; }

    /// <summary><c>analysis.tier2_hourly_seconds</c>: seconds of tier-2 work per rolling hour, 0 to 3600.</summary>
    public int? Tier2HourlySeconds { get; init; }

    /// <summary><c>analysis.overnight_from</c>: HH:MM, box-local. Global only.</summary>
    public string? OvernightFrom { get; init; }

    /// <summary><c>analysis.overnight_to</c>: HH:MM, box-local. Global only.</summary>
    public string? OvernightTo { get; init; }

    /// <summary><c>analysis.overnight_seconds</c>: the night's extra seconds, 0 to 86400. Global only.</summary>
    public int? OvernightSeconds { get; init; }

    /// <summary><c>playback.event_lead_in</c>: how far before its start opening an event plays from, for every user, 0 to 30 s. Global only.</summary>
    public TimeSpan? EventLeadIn { get; init; }

    /// <summary><c>analysis.replay_max_seconds</c>: the longest span an analysis replay runs, 10 to 600 s. Global only.</summary>
    public TimeSpan? ReplayMax { get; init; }

    /// <summary><c>analysis.replay_preroll_seconds</c>: how far before its span an analysis replay starts, 0 to 30 s. Global only.</summary>
    public TimeSpan? ReplayPreroll { get; init; }

    /// <summary><c>analysis.replay_live_impact_percent</c>: how much an analysis replay may slow live analysis, 1 to 100 percent. Global only.</summary>
    public int? ReplayLiveImpactPercent { get; init; }

    /// <summary><c>faces.match_threshold</c>: 0.2 to 0.99.</summary>
    public double? FaceMatchThreshold { get; init; }

    /// <summary><c>faces.min_size</c>: pixels of face height on the main stream, 16 to 400.</summary>
    public int? FaceMinSize { get; init; }

    /// <summary><c>faces.middle_tier</c>: auto, on or off.</summary>
    public MiddleTierMode? FaceMiddleTier { get; init; }

    /// <summary><c>analysis.face_embedding_days</c>: days face vectors of people who are not enrolled are kept, 0 to 3650; 0 is with their objects.</summary>
    public int? FaceEmbeddingDays { get; init; }

    /// <summary><c>faces.list_cooldown</c>: a face list's break between pushes about one person on one camera, for a list without its own; 0 to a day.</summary>
    public TimeSpan? FaceListCooldown { get; init; }

    /// <summary><c>faces.high_margin</c>: how far above the match threshold a calibrated name is high, 0.01 to 0.3. Global only.</summary>
    public double? FaceHighMargin { get; init; }
    /// <summary><c>detection.keep_weak</c>: keep detections below the camera's threshold, down to the floor, marked weak. Global only.</summary>
    public bool? DetectionKeepWeak { get; init; }

    /// <summary><c>detection.weak_floor</c>: 0.1 to 0.3. Global only.</summary>
    public double? DetectionWeakFloor { get; init; }

    /// <summary><c>detection.weak_days</c>: how long weak detections are kept, 1 to 3650 days. Global only.</summary>
    public int? DetectionWeakDays { get; init; }

    /// <summary><c>autotrack.enabled</c>: the camera may follow a target by itself (1k).</summary>
    public bool? AutotrackEnabled { get; init; }

    /// <summary><c>autotrack.move_mode</c>: how autotrack moves the camera. Per camera only.</summary>
    public AutotrackMoveMode? AutotrackMoveMode { get; init; }

    /// <summary><c>autotrack.aim</c>: which point of the target's box the camera aims at.</summary>
    public AutotrackAim? AutotrackAim { get; init; }

    /// <summary><c>autotrack.dead_zone</c>: how far off the middle a target may be before the camera moves, 0.05 to 0.4 of the picture.</summary>
    public double? AutotrackDeadZone { get; init; }

    /// <summary><c>autotrack.lost_after</c>: how long a target may be lost before the follow ends, 1 to 60 s.</summary>
    public TimeSpan? AutotrackLostAfter { get; init; }

    /// <summary><c>autotrack.cooldown</c>: after a follow ends, how long before a filter starts the next one, 0 to 600 s.</summary>
    public TimeSpan? AutotrackCooldown { get; init; }

    /// <summary><c>autotrack.max_duration</c>: the longest a follow lasts, 0 to 3600 s; zero is no limit.</summary>
    public TimeSpan? AutotrackMaxDuration { get; init; }

    /// <summary><c>autotrack.return_preset</c>: the preset key a follow goes back to; unset is home. Per camera only.</summary>
    public string? AutotrackReturnPreset { get; init; }

    /// <summary><c>autotrack.zoom</c>: zoom to keep the target's size while following.</summary>
    public bool? AutotrackZoom { get; init; }

    /// <summary><c>autotrack.prefer_people</c>: a filter's follow takes a person first.</summary>
    public bool? AutotrackPreferPeople { get; init; }

    /// <summary><c>autotrack.follow_everything</c>: any object of the camera starts a follow, with no filter. Per camera only.</summary>
    public bool? AutotrackFollowEverything { get; init; }

    /// <summary><c>analysis.smart_search</c>: off unless switched on, per camera or globally (1g D1).</summary>
    public bool? SmartSearch { get; init; }

    /// <summary><c>smart_search.scene_interval</c>: 0 (no interval scenes) or 60 to 3600 s.</summary>
    public TimeSpan? SmartSearchSceneInterval { get; init; }

    /// <summary><c>smart_search.scene_event_gap</c>: 0 to 600 s.</summary>
    public TimeSpan? SmartSearchSceneEventGap { get; init; }

    /// <summary><c>smart_search.scene_change</c>: 0 (off) to 255 of mean grey difference on a 64 px thumbnail, each brought to mean 128 and spread 40 first.</summary>
    public int? SmartSearchSceneChange { get; init; }

    /// <summary><c>smart_search.min_confidence</c>: 0.2 to 0.99.</summary>
    public double? SmartSearchMinConfidence { get; init; }

    /// <summary><c>smart_search.vector_days</c>: 0 to 3650; 0 is with their objects or footage.</summary>
    public int? SmartSearchVectorDays { get; init; }

    /// <summary><c>smart_search.model</c>: an embedding model's name, or empty for the first installed. Global only.</summary>
    public string? SmartSearchModel { get; init; }

    /// <summary><c>updates.check</c>: whether the version check asks GitHub. Global only.</summary>
    public bool? UpdatesCheck { get; init; }

    /// <summary><c>updates.channel</c>: stable or beta. Global only.</summary>
    public UpdateChannel? UpdatesChannel { get; init; }

    /// <summary><c>updates.check_interval</c>: 1 hour to 7 days between checks. Global only.</summary>
    public TimeSpan? UpdatesCheckInterval { get; init; }

    /// <summary><c>updates.auto</c>: whether the schedule installs a new release by itself. Global only.</summary>
    public UpdateAuto? UpdatesAuto { get; init; }

    /// <summary><c>updates.window</c>: HH:MM, server-local, when the hour of automatic updates starts. Global only.</summary>
    public string? UpdatesWindow { get; init; }

    /// <summary><c>updates.min_age_days</c>: days a release must have been out before the schedule installs it, 0 to 30. Global only.</summary>
    public int? UpdatesMinAgeDays { get; init; }

    /// <summary>
    /// <c>events.record.&lt;source&gt;.&lt;kind&gt;</c> (<see cref="EventRecordPaths"/>): the kinds this layer switches on or off, by path.
    /// Unlike a list setting, the entries layer one by one: a camera that sets motion still inherits every other kind. Null or
    /// empty says nothing.
    /// </summary>
    public IReadOnlyDictionary<string, bool>? EventRecording { get; init; }
}

/// <summary>
/// One camera's settings with every layer applied. The built-in defaults have this
/// same shape, so the compiler guarantees they leave nothing unset that needs a value.
/// </summary>
public sealed record EffectiveSettings
{
    public required RecordingMode Mode { get; init; }

    public required RecordedStreams Streams { get; init; }

    public required bool Audio { get; init; }

    /// <summary>The video codecs wanted of the camera, most wanted first; empty leaves it as it is.</summary>
    public required IReadOnlyList<string> PreferVideoCodecs { get; init; }

    /// <summary>The audio codecs wanted of the camera, most wanted first; empty leaves it as it is.</summary>
    public required IReadOnlyList<string> PreferAudioCodecs { get; init; }

    /// <summary>How loud a talk reaches the camera's speaker, 1 to 100 percent of the captured voice.</summary>
    public required double TalkVolume { get; init; }

    /// <summary>How long recorded audio is kept (D18); null is the video's retention.</summary>
    public int? AudioRetentionDays { get; init; }

    public required TimeSpan SegmentLength { get; init; }

    public required TimeSpan PreRoll { get; init; }

    public required TimeSpan PostRoll { get; init; }

    public required TimeSpan HoldWindow { get; init; }

    public required TimeSpan MaxEventDuration { get; init; }

    public required int RetentionTotalDays { get; init; }

    public required bool RetentionTiered { get; init; }

    /// <summary>Used only when <see cref="RetentionTiered"/>; never more than <see cref="RetentionTotalDays"/>.</summary>
    public required int RetentionHighQualityDays { get; init; }

    /// <summary>The space limit as a share of the recordings volume, in percent.</summary>
    public required double SpaceLimitPercent { get; init; }

    /// <summary>When set, replaces <see cref="SpaceLimitPercent"/>.</summary>
    public long? SpaceLimitBytes { get; init; }

    /// <summary>Null when unset: 1/16 of RAM, at least 64 MiB, decided by the media host.</summary>
    public long? WriteQueueBudgetBytes { get; init; }

    public required SlowDiskPriority SlowDiskPriority { get; init; }

    /// <summary>Warn when locked clips pass this share of the space limit, in percent.</summary>
    public required double LockedShareWarningPercent { get; init; }

    public required TimeSpan MainSilenceTimeout { get; init; }

    public required TimeSpan SubSilenceTimeout { get; init; }

    public IReadOnlyList<LogRuleSetting> LogRules { get; init; } = [];

    public required string Jurisdiction { get; init; }

    public required bool FaceRecognition { get; init; }

    public required UnknownFaceRetention UnknownFaceRetention { get; init; }

    public required CameraTlsTrust TlsTrust { get; init; }

    public required bool Multicast { get; init; }

    public required bool NetworkScan { get; init; }

    /// <summary>Empty: the box's own network.</summary>
    public required string NetworkScanRange { get; init; }

    /// <summary>How footage ages out. Under <see cref="RetentionStrategy.Space"/> the total, high-quality and event days are not applied.</summary>
    public required RetentionStrategy RetentionStrategy { get; init; }

    /// <summary>Used under the space strategy: the percent of a camera's space for its main stream, 10 to 90.</summary>
    public required int RetentionHighQualityShare { get; init; }

    /// <summary>Used under the space strategy: null is no cap on age.</summary>
    public int? RetentionMaxDays { get; init; }

    /// <summary>Under both strategies: regular footage of the main stream is kept no longer than this many hours; null is no cap.</summary>
    public int? RetentionCapRegularHq { get; init; }

    /// <summary>Under both strategies: regular footage of the sub stream is kept no longer than this many hours; null is no cap.</summary>
    public int? RetentionCapRegularLq { get; init; }

    /// <summary>Under both strategies: event footage of the main stream is kept no longer than this many hours; null is no cap.</summary>
    public int? RetentionCapEventHq { get; init; }

    /// <summary>Under both strategies: event footage of the sub stream is kept no longer than this many hours; null is no cap.</summary>
    public int? RetentionCapEventLq { get; init; }

    /// <summary>Under both strategies: how event footage is kept. Off by default: it ages like any other footage.</summary>
    public required RetentionEventMode RetentionEventMode { get; init; }

    /// <summary>In days mode: how long the main stream's event footage is kept, 1 to 3650.</summary>
    public required int RetentionEventHqDays { get; init; }

    /// <summary>In days mode: how long the sub stream's event footage is kept, 1 to 3650.</summary>
    public required int RetentionEventLqDays { get; init; }

    /// <summary>In share mode: the most of the space for recordings event footage takes, 1 to 90 percent.</summary>
    public required int RetentionEventSpacePercent { get; init; }

    /// <summary>Unless the mode is off: which streams' event footage it keeps.</summary>
    public required RetentionEventQuality RetentionEventQuality { get; init; }

    /// <summary>In share mode, both streams: false follows the camera's own split; true splits by <see cref="RetentionEventHqShare"/>.</summary>
    public required bool RetentionEventQualityOwn { get; init; }

    /// <summary>With <see cref="RetentionEventQualityOwn"/>: the main stream's part of the share, 10 to 90 percent.</summary>
    public required int RetentionEventHqShare { get; init; }

    /// <summary>Used under the space strategy: how the disk is shared between cameras.</summary>
    public required RetentionCameraSharing RetentionCameraSharing { get; init; }

    /// <summary>Used under the space strategy: what the high quality share divides.</summary>
    public required RetentionQualitySplit RetentionQualitySplit { get; init; }

    public required bool SeamlessTiles { get; init; }

    public required LiveQuality LiveQuality { get; init; }

    public required LiveLabels LiveLabels { get; init; }

    public required bool DimWhenCatchingUp { get; init; }

    public required bool ThumbnailsFollowPlayback { get; init; }

    public required PictureFit LiveFit { get; init; }
    public required bool PtzEnabled { get; init; }
    public required TimeSpan PtzReturnHomeAfter { get; init; }
    public required bool PtzSwapAxes { get; init; }
    public required bool PtzInvertPan { get; init; }
    public required bool PtzInvertTilt { get; init; }
    public required PtzPad PtzPad { get; init; }
    public required double PtzButtonSpeed { get; init; }
    public required PtzMoveMode PtzMoveMode { get; init; }

    /// <summary>Null until the camera is calibrated: the absolute move then takes <see cref="Ptz.PtzGeometry.WidePanShare"/>.</summary>
    public double? PtzViewPanShare { get; init; }

    /// <summary>Null until the camera is calibrated: the absolute move then takes <see cref="Ptz.PtzGeometry.WideTiltShare"/>.</summary>
    public double? PtzViewTiltShare { get; init; }

    public required CameraTimestamps Timestamps { get; init; }

    public required TimeSpan StreamDownAfter { get; init; }

    public required int FlapCount { get; init; }

    public required TimeSpan FlapWindow { get; init; }

    public required int LostMinutesPerHour { get; init; }

    public required int GroupCount { get; init; }

    public required TimeSpan GroupWindow { get; init; }

    public required TimeSpan MergeWithin { get; init; }

    /// <summary>The address people outside the box open it by, or null when none is set.</summary>
    public required Uri? PublicUrl { get; init; }

    public required int LogsAuditDays { get; init; }

    public required int LogsEventDays { get; init; }

    public required TimeSpan SessionIdleLimit { get; init; }

    public required TimeSpan SessionLongest { get; init; }

    public required ClockSyncMode ClockSync { get; init; }

    /// <summary>The NTP server, or null when none is set.</summary>
    public required string? ClockNtpServer { get; init; }

    public required TimeZoneInfo TimeZone { get; init; }

    public required ClockFormat TimeClockFormat { get; init; }

    public required DateFormat TimeDateFormat { get; init; }

    public required bool DetectionEnabled { get; init; }

    /// <summary>What wakes the detector, each value once; never empty.</summary>
    public required IReadOnlyList<string> DetectionWake { get; init; }

    public required int MotionSensitivity { get; init; }

    public required int MotionEventSensitivity { get; init; }

    public required int DetectionRateFps { get; init; }

    /// <summary>The labels the detector reports, each once; empty reports none.</summary>
    public required IReadOnlyList<string> DetectionLabels { get; init; }

    public required double DetectionMinScore { get; init; }

    /// <summary>Percent of the frame height (D27); the AI host's own fraction is made from it there.</summary>
    public required double DetectionMinBoxHeight { get; init; }

    /// <summary>The seconds before a server-motion wake the detector also looks at (<c>detection.motion_lookback_seconds</c>); 0 is off.</summary>
    public required double MotionLookbackSeconds { get; init; }

    public required bool PtzAwayAlerts { get; init; }

    /// <summary>Whether the frames the detector was too busy for are looked at again later (<c>detection.recheck_skipped</c>).</summary>
    public required bool DetectionRecheckSkipped { get; init; }

    public required HardwareDecodeMode HardwareDecode { get; init; }

    public required string DetectionModel { get; init; }

    public required TimeSpan NotificationBreakTime { get; init; }

    public required bool Plates { get; init; }

    public required double PlateMinConfidence { get; init; }

    /// <summary>Pixels of plate height on the main stream's picture.</summary>
    public required int PlateMinHeight { get; init; }

    /// <summary>The plate format ids reads are fitted to, first preferred (the plates module's <c>plate-formats.json</c> ids).</summary>
    public required IReadOnlyList<string> PlateFormats { get; init; }

    /// <summary>The admin's own plate formats; none by default.</summary>
    public IReadOnlyList<OwnPlateFormat> PlateOwnFormats { get; init; } = [];

    /// <summary>Seconds of tier-2 work (whole jobs, wall time) per rolling hour: the box's on the global level, a camera's on its own.</summary>
    public required int Tier2HourlySeconds { get; init; }

    /// <summary>When the night's budget starts, HH:MM in the box's zone.</summary>
    public required string OvernightFrom { get; init; }

    /// <summary>When the night's budget ends, HH:MM in the box's zone.</summary>
    public required string OvernightTo { get; init; }

    /// <summary>The night's extra seconds of tier-2 work.</summary>
    public required int OvernightSeconds { get; init; }

    /// <summary>How far before its start opening an event plays from (<c>playback.event_lead_in</c>); clips and exports keep the pre-roll.</summary>
    public required TimeSpan EventLeadIn { get; init; }

    /// <summary>The longest span an analysis replay runs (<c>analysis.replay_max_seconds</c>); its pre-roll is not counted.</summary>
    public required TimeSpan ReplayMax { get; init; }

    /// <summary>How far before its span an analysis replay starts (<c>analysis.replay_preroll_seconds</c>), so the tracker is warm.</summary>
    public required TimeSpan ReplayPreroll { get; init; }

    /// <summary>How much an analysis replay may slow live analysis (<c>analysis.replay_live_impact_percent</c>), percent of its pace.</summary>
    public required int ReplayLiveImpactPercent { get; init; }

    public required double FaceMatchThreshold { get; init; }

    /// <summary>Pixels of face height on the main stream's picture.</summary>
    public required int FaceMinSize { get; init; }

    public required MiddleTierMode FaceMiddleTier { get; init; }

    /// <summary>Days face vectors of people who are not enrolled are kept; 0 is as long as their objects.</summary>
    public required int FaceEmbeddingDays { get; init; }

    /// <summary>The break between pushes about one person of a face list on one camera, for a list without its own (<c>faces.list_cooldown</c>).</summary>
    public required TimeSpan FaceListCooldown { get; init; }

    /// <summary>How far above the match threshold a name is high once the threshold is calibrated (<c>faces.high_margin</c>).</summary>
    public required double FaceHighMargin { get; init; }
    /// <summary>Whether detections below the camera's threshold are kept, down to <see cref="DetectionWeakFloor"/>, marked weak (<c>detection.keep_weak</c>).</summary>
    public required bool DetectionKeepWeak { get; init; }

    /// <summary>The least confidence a weak detection is kept at (<c>detection.weak_floor</c>).</summary>
    public required double DetectionWeakFloor { get; init; }

    /// <summary>How long weak detections are kept (<c>detection.weak_days</c>).</summary>
    public required int DetectionWeakDays { get; init; }

    /// <summary>Whether the camera may follow a target by itself (<c>autotrack.enabled</c>).</summary>
    public required bool AutotrackEnabled { get; init; }

    /// <summary>How autotrack moves the camera (<c>autotrack.move_mode</c>).</summary>
    public required AutotrackMoveMode AutotrackMoveMode { get; init; }

    /// <summary>Which point of the target's box the camera aims at (<c>autotrack.aim</c>).</summary>
    public required AutotrackAim AutotrackAim { get; init; }

    /// <summary>The dead zone, a share of the picture from its middle (<c>autotrack.dead_zone</c>).</summary>
    public required double AutotrackDeadZone { get; init; }

    /// <summary>How long a target may be lost (<c>autotrack.lost_after</c>).</summary>
    public required TimeSpan AutotrackLostAfter { get; init; }

    /// <summary>The wait before the next automatic start (<c>autotrack.cooldown</c>).</summary>
    public required TimeSpan AutotrackCooldown { get; init; }

    /// <summary>The longest follow; zero is no limit (<c>autotrack.max_duration</c>).</summary>
    public required TimeSpan AutotrackMaxDuration { get; init; }

    /// <summary>The preset key a follow goes back to; null is home (<c>autotrack.return_preset</c>).</summary>
    public string? AutotrackReturnPreset { get; init; }

    /// <summary>Zoom to keep the target's size (<c>autotrack.zoom</c>).</summary>
    public required bool AutotrackZoom { get; init; }

    /// <summary>A filter's follow takes a person first (<c>autotrack.prefer_people</c>).</summary>
    public required bool AutotrackPreferPeople { get; init; }

    /// <summary>Any object of the camera starts a follow, with no filter (<c>autotrack.follow_everything</c>).</summary>
    public required bool AutotrackFollowEverything { get; init; }

    /// <summary>Whether smart search runs (<c>analysis.smart_search</c>).</summary>
    public required bool SmartSearch { get; init; }

    /// <summary>How often a scene is described when nothing else made one; zero for none (<c>smart_search.scene_interval</c>).</summary>
    public required TimeSpan SmartSearchSceneInterval { get; init; }

    /// <summary>The least gap between event, motion and change scenes (<c>smart_search.scene_event_gap</c>).</summary>
    public required TimeSpan SmartSearchSceneEventGap { get; init; }

    /// <summary>The picture change that makes a scene with no event; zero is off (<c>smart_search.scene_change</c>).</summary>
    public required int SmartSearchSceneChange { get; init; }

    /// <summary>The least confidence an attribute passes a condition at (<c>smart_search.min_confidence</c>).</summary>
    public required double SmartSearchMinConfidence { get; init; }

    /// <summary>Days smart search's vectors and scenes are kept; zero is with their objects or footage (<c>smart_search.vector_days</c>).</summary>
    public required int SmartSearchVectorDays { get; init; }

    /// <summary>The embedding model smart search uses, by name; empty for the first installed in the library's order (<c>smart_search.model</c>).</summary>
    public required string SmartSearchModel { get; init; }

    /// <summary>Whether the version check asks GitHub for the newest release (<c>updates.check</c>).</summary>
    public required bool UpdatesCheck { get; init; }

    /// <summary>The releases offered: stable only, or prereleases too (<c>updates.channel</c>).</summary>
    public required UpdateChannel UpdatesChannel { get; init; }

    /// <summary>The time between two version checks (<c>updates.check_interval</c>).</summary>
    public required TimeSpan UpdatesCheckInterval { get; init; }

    /// <summary>Whether the schedule installs a new release by itself, in the window (<c>updates.auto</c>).</summary>
    public required UpdateAuto UpdatesAuto { get; init; }

    /// <summary>When the hour of automatic updates starts, HH:MM on the server's clock (<c>updates.window</c>).</summary>
    public required string UpdatesWindow { get; init; }

    /// <summary>How many days a release must have been out before the schedule installs it (<c>updates.min_age_days</c>).</summary>
    public required int UpdatesMinAgeDays { get; init; }

    /// <summary>
    /// The kinds some layer switches on or off, by <see cref="EventRecordPaths"/> path, with every layer applied entry by entry. A kind
    /// that is not here has its default: on, except those of <see cref="Events.DetectOffByDefault"/> (<see cref="RecordsEvent"/>).
    /// </summary>
    public IReadOnlyDictionary<string, bool> EventRecording { get; init; } = new Dictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>
    /// Whether the server makes an event of this source and kind: the layers' entry, or the default for this scope's
    /// <see cref="DetectionEnabled"/> (<see cref="EventRecordPaths.DefaultOf(string, bool)"/>).
    /// </summary>
    public bool RecordsEvent(string source, string kind) =>
        EventRecordPaths.Records(EventRecording, source, kind, DetectionEnabled);

    /// <summary>Whether the server makes an event of this path of the family (<see cref="RecordsEvent(string, string)"/>).</summary>
    public bool RecordsEvent(string path) =>
        EventRecordPaths.Records(EventRecording, path, DetectionEnabled);

    /// <summary>
    /// The most days any event footage can be kept protected under these settings: in days mode the larger stream's event
    /// days; in share mode no age bound, so null; off, none, so zero. The event log keeps a counted event's row at least this long after
    /// its end (with the footage's own days, see <see cref="EventFootage"/>), so that what the media core may still protect is never
    /// forgotten while it is.
    /// </summary>
    public int? EventProtectionDays => RetentionEventMode switch
    {
        RetentionEventMode.Days => RetentionEventQuality switch
        {
            RetentionEventQuality.High => RetentionEventHqDays,
            RetentionEventQuality.Low => RetentionEventLqDays,
            _ => Math.Max(RetentionEventHqDays, RetentionEventLqDays),
        },
        RetentionEventMode.Share => null,
        _ => 0,
    };

    /// <summary>How long the main stream is kept: the high-quality days when tiered, else the total age.</summary>
    public int MainRetentionDays => RetentionTiered ? RetentionHighQualityDays : RetentionTotalDays;

    /// <summary>These settings written out as a layer with every setting that has a value set.</summary>
    public SettingsLayer AsLayer() => new()
    {
        Mode = Mode,
        Streams = Streams,
        Audio = Audio,
        PreferVideoCodecs = PreferVideoCodecs,
        PreferAudioCodecs = PreferAudioCodecs,
        TalkVolume = TalkVolume,
        AudioRetentionDays = OptionalValue.From(AudioRetentionDays),
        SegmentLength = SegmentLength,
        PreRoll = PreRoll,
        PostRoll = PostRoll,
        HoldWindow = HoldWindow,
        MaxEventDuration = MaxEventDuration,
        RetentionTotalDays = RetentionTotalDays,
        RetentionTiered = RetentionTiered,
        RetentionHighQualityDays = RetentionHighQualityDays,
        SpaceLimitPercent = SpaceLimitPercent,
        SpaceLimitBytes = OptionalValue.From(SpaceLimitBytes),
        WriteQueueBudgetBytes = OptionalValue.From(WriteQueueBudgetBytes),
        SlowDiskPriority = SlowDiskPriority,
        LockedShareWarningPercent = LockedShareWarningPercent,
        MainSilenceTimeout = MainSilenceTimeout,
        SubSilenceTimeout = SubSilenceTimeout,
        LogRules = LogRules,

        Jurisdiction = Jurisdiction,
        FaceRecognition = FaceRecognition,
        UnknownFaceRetention = UnknownFaceRetention,
        TlsTrust = TlsTrust,
        Multicast = Multicast,
        NetworkScan = NetworkScan,
        NetworkScanRange = NetworkScanRange,
        RetentionStrategy = RetentionStrategy,
        RetentionHighQualityShare = RetentionHighQualityShare,
        RetentionMaxDays = OptionalValue.From(RetentionMaxDays),
        RetentionCapRegularHq = OptionalValue.From(RetentionCapRegularHq),
        RetentionCapRegularLq = OptionalValue.From(RetentionCapRegularLq),
        RetentionCapEventHq = OptionalValue.From(RetentionCapEventHq),
        RetentionCapEventLq = OptionalValue.From(RetentionCapEventLq),
        RetentionEventMode = RetentionEventMode,
        RetentionEventHqDays = RetentionEventHqDays,
        RetentionEventLqDays = RetentionEventLqDays,
        RetentionEventSpacePercent = RetentionEventSpacePercent,
        RetentionEventQuality = RetentionEventQuality,
        RetentionEventQualityOwn = RetentionEventQualityOwn,
        RetentionEventHqShare = RetentionEventHqShare,
        RetentionCameraSharing = RetentionCameraSharing,
        RetentionQualitySplit = RetentionQualitySplit,
        SeamlessTiles = SeamlessTiles,
        LiveQuality = LiveQuality,
        LiveLabels = LiveLabels,
        DimWhenCatchingUp = DimWhenCatchingUp,
        ThumbnailsFollowPlayback = ThumbnailsFollowPlayback,
        LiveFit = LiveFit,
        PtzEnabled = PtzEnabled,
        PtzReturnHomeAfter = PtzReturnHomeAfter,
        PtzSwapAxes = PtzSwapAxes,
        PtzInvertPan = PtzInvertPan,
        PtzInvertTilt = PtzInvertTilt,
        PtzPad = PtzPad,
        PtzButtonSpeed = PtzButtonSpeed,
        PtzMoveMode = PtzMoveMode,
        PtzViewPanShare = PtzViewPanShare,
        PtzViewTiltShare = PtzViewTiltShare,
        Timestamps = Timestamps,
        StreamDownAfter = StreamDownAfter,
        FlapCount = FlapCount,
        FlapWindow = FlapWindow,
        LostMinutesPerHour = LostMinutesPerHour,
        GroupCount = GroupCount,
        GroupWindow = GroupWindow,
        MergeWithin = MergeWithin,
        PublicUrl = PublicUrl is null ? null : SettingsCodec.PublicUrlText(PublicUrl),
        LogsAuditDays = LogsAuditDays,
        LogsEventDays = LogsEventDays,
        SessionIdleLimit = SessionIdleLimit,
        SessionLongest = SessionLongest,
        ClockSync = ClockSync,
        ClockNtpServer = ClockNtpServer,
        TimeZone = SettingTimeZones.NameOf(TimeZone),
        TimeClockFormat = TimeClockFormat,
        TimeDateFormat = TimeDateFormat,
        DetectionEnabled = DetectionEnabled,
        DetectionWake = DetectionWake,
        MotionSensitivity = MotionSensitivity,
        MotionEventSensitivity = MotionEventSensitivity,
        DetectionRateFps = DetectionRateFps,

        // An empty list is a value here (no label reported).
        DetectionLabels = DetectionLabels,
        DetectionMinScore = DetectionMinScore,
        DetectionMinBoxHeight = DetectionMinBoxHeight,
        MotionLookbackSeconds = MotionLookbackSeconds,
        PtzAwayAlerts = PtzAwayAlerts,
        DetectionRecheckSkipped = DetectionRecheckSkipped,
        HardwareDecode = HardwareDecode,
        DetectionModel = DetectionModel,
        NotificationBreakTime = NotificationBreakTime,
        Plates = Plates,
        PlateMinConfidence = PlateMinConfidence,
        PlateMinHeight = PlateMinHeight,
        PlateFormats = PlateFormats,
        PlateOwnFormats = PlateOwnFormats,
        Tier2HourlySeconds = Tier2HourlySeconds,
        OvernightFrom = OvernightFrom,
        OvernightTo = OvernightTo,
        OvernightSeconds = OvernightSeconds,
        EventLeadIn = EventLeadIn,
        ReplayMax = ReplayMax,
        ReplayPreroll = ReplayPreroll,
        ReplayLiveImpactPercent = ReplayLiveImpactPercent,
        FaceMatchThreshold = FaceMatchThreshold,
        FaceMinSize = FaceMinSize,
        FaceMiddleTier = FaceMiddleTier,
        FaceEmbeddingDays = FaceEmbeddingDays,
        FaceListCooldown = FaceListCooldown,
        FaceHighMargin = FaceHighMargin,
        DetectionKeepWeak = DetectionKeepWeak,
        DetectionWeakFloor = DetectionWeakFloor,
        DetectionWeakDays = DetectionWeakDays,
        AutotrackEnabled = AutotrackEnabled,
        AutotrackMoveMode = AutotrackMoveMode,
        AutotrackAim = AutotrackAim,
        AutotrackDeadZone = AutotrackDeadZone,
        AutotrackLostAfter = AutotrackLostAfter,
        AutotrackCooldown = AutotrackCooldown,
        AutotrackMaxDuration = AutotrackMaxDuration,
        AutotrackReturnPreset = AutotrackReturnPreset,
        AutotrackZoom = AutotrackZoom,
        AutotrackPreferPeople = AutotrackPreferPeople,
        AutotrackFollowEverything = AutotrackFollowEverything,
        SmartSearch = SmartSearch,
        SmartSearchSceneInterval = SmartSearchSceneInterval,
        SmartSearchSceneEventGap = SmartSearchSceneEventGap,
        SmartSearchSceneChange = SmartSearchSceneChange,
        SmartSearchMinConfidence = SmartSearchMinConfidence,
        SmartSearchVectorDays = SmartSearchVectorDays,
        SmartSearchModel = SmartSearchModel,
        UpdatesCheck = UpdatesCheck,
        UpdatesChannel = UpdatesChannel,
        UpdatesCheckInterval = UpdatesCheckInterval,
        UpdatesAuto = UpdatesAuto,
        UpdatesWindow = UpdatesWindow,
        UpdatesMinAgeDays = UpdatesMinAgeDays,
        EventRecording = EventRecording.Count > 0 ? EventRecording : null,
    };
}

/// <summary>
/// The defaults shipped with the release: layer 1. Most are the table the owner
/// accepted on 2026-10-13. That table does not cover everything; the rest are declared
/// here so that nobody takes them for the owner's:
/// <list type="bullet">
/// <item>Silence timeouts, 20 s: the media host's own default, copied.</item>
/// <item>Hold window, 10 minutes: the coordinator's ruling; the spec lists it as open.</item>
/// <item>Longest camera event, 10 minutes: the owner's decision of 2026-10-28.</item>
/// <item>Unknown faces, 14 days: the coordinator's ruling.</item>
/// <item>Face recognition, off: a project decision, "off by default, switched on per camera".</item>
/// <item>Jurisdiction, "none": no preset until one is picked.</item>
/// </list>
/// </summary>
public static class BuiltInDefaults
{
    public static EffectiveSettings Settings { get; } = new()
    {
        Mode = RecordingMode.Always,
        Streams = RecordedStreams.Both,
        Audio = false,
        PreferVideoCodecs = [],
        PreferAudioCodecs = [],

        // The voice as captured: the browser's gain already evens microphones out.
        TalkVolume = 100,
        SegmentLength = TimeSpan.FromSeconds(60),
        PreRoll = TimeSpan.FromSeconds(5),
        PostRoll = TimeSpan.FromSeconds(10),

        HoldWindow = TimeSpan.FromMinutes(10),
        MaxEventDuration = TimeSpan.FromMinutes(10),
        RetentionTotalDays = 30,
        RetentionTiered = false,
        RetentionHighQualityDays = 14,
        SpaceLimitPercent = 90,
        SlowDiskPriority = SlowDiskPriority.ProtectLowQuality,
        LockedShareWarningPercent = 20,
        MainSilenceTimeout = TimeSpan.FromSeconds(20),
        SubSilenceTimeout = TimeSpan.FromSeconds(20),
        Jurisdiction = "none",
        FaceRecognition = false,
        UnknownFaceRetention = UnknownFaceRetention.OfDays(14),

        // trust on first use by default. Multicast on, the network scan off.
        TlsTrust = CameraTlsTrust.TrustOnFirstUse,
        Multicast = true,
        NetworkScan = false,
        NetworkScanRange = string.Empty,

        // the box manages the proportion by default; 30 percent of a camera's space for the main stream.
        RetentionStrategy = RetentionStrategy.Space,
        RetentionHighQualityShare = 30,

        // A project decision, and the Standard preset: event footage is kept by its share, a fifth of the space, both
        // streams, split as the camera's own footage is, so it outlives continuous footage within it. The days start at the total
        // days' default. Only the built-in value changed: a stored off stays off.
        RetentionEventMode = RetentionEventMode.Share,
        RetentionEventHqDays = RetentionLimits.DefaultEventDays,
        RetentionEventLqDays = RetentionLimits.DefaultEventDays,
        RetentionEventSpacePercent = RetentionLimits.DefaultEventSpacePercent,
        RetentionEventQuality = RetentionEventQuality.Split,
        RetentionEventQualityOwn = false,
        RetentionEventHqShare = RetentionLimits.DefaultHighQualityShare,

        // Every camera keeps the same history, and high quality is a part of that history.
        RetentionCameraSharing = RetentionCameraSharing.EqualTime,
        RetentionQualitySplit = RetentionQualitySplit.Time,
        // Task 52 and Task 79: auto quality (sub in the grid, main in the large view); labels on hover, no dimming, stretched pictures and seamless tiles, as the owner chose.
        SeamlessTiles = true,
        LiveQuality = LiveQuality.Auto,
        LiveLabels = LiveLabels.Hover,
        DimWhenCatchingUp = false,
        // Task 84: while the large view plays a recording, the thumbnails play the same moment.
        ThumbnailsFollowPlayback = true,
        // Fit by default, now that the Live grid's cells are any shape (the cells
        // fill the screen): the whole picture, never distorted. A stored value stays as it is.
        LiveFit = PictureFit.Contain,
        // A camera that reports PTZ has its controls, as before the switch; off only for a fixed camera that says it has PTZ.
        PtzEnabled = true,
        PtzReturnHomeAfter = TimeSpan.Zero,
        // Task 89: a PTZ camera goes the way it says, with the joystick; a held button moves at half speed.
        PtzSwapAxes = false,
        PtzInvertPan = false,
        PtzInvertTilt = false,
        PtzPad = Bullseye.Control.Domain.Settings.PtzPad.Joystick,
        PtzButtonSpeed = 0.5,
        PtzMoveMode = Bullseye.Control.Domain.Settings.PtzMoveMode.Auto,
        // Task 69: the camera's own timestamps, corrected only when its clock is found plainly off.
        Timestamps = CameraTimestamps.Auto,
        // Recording health: a stream is down after 30 s without video, flapping at 3 drops in 10 min, recording
        // has gaps past 2 lost minutes an hour, 2 cameras down within a minute are one network problem, and a problem back within
        // 5 min is the same problem. No public address and no NTP server until given.
        StreamDownAfter = TimeSpan.FromSeconds(30),
        FlapCount = 3,
        FlapWindow = TimeSpan.FromSeconds(600),
        LostMinutesPerHour = 2,
        GroupCount = 2,
        GroupWindow = TimeSpan.FromSeconds(60),
        MergeWithin = TimeSpan.FromSeconds(300),
        PublicUrl = null,
        LogsAuditDays = 365,
        LogsEventDays = 90,
        // Sign out after 30 days without use, and after 90 days in all (the limits before they were settings).
        SessionIdleLimit = TimeSpan.FromDays(30),
        SessionLongest = TimeSpan.FromDays(90),
        ClockSync = ClockSyncMode.Box,
        ClockNtpServer = null,
        // The container's own zone, UTC when it has none the database knows.
        TimeZone = SettingTimeZones.ContainerZoneOrUtc(TimeZoneInfo.Local),
        TimeClockFormat = ClockFormat.H24,
        TimeDateFormat = DateFormat.Dmy,
        // 1d D20: detection off until switched on; the box's own motion wakes it; every label; the ByteTrack thresholds of D13
        // derive from 0.5; objects under 3 % of the picture's height dropped (D27). D4: the decoder picks itself. The model is the
        // registry's default (yolo26n since 2026-11-02, src/Bullseye.Ai.Inference/models.json; a test keeps them equal).
        DetectionEnabled = false,
        DetectionWake = Analysis.DetectorWake.Default,
        MotionSensitivity = 50,
        MotionEventSensitivity = 50,
        DetectionRateFps = 5,
        DetectionLabels = Analysis.DetectorLabels.All,
        DetectionMinScore = 0.5,
        DetectionMinBoxHeight = 3,
        MotionLookbackSeconds = 1,
        PtzAwayAlerts = false,
        DetectionRecheckSkipped = false,
        HardwareDecode = HardwareDecodeMode.Auto,
        DetectionModel = "yolo26n",

        // A minute between pushes about one camera, across its triggers.
        NotificationBreakTime = TimeSpan.FromSeconds(60),

        // Licence plates (1f): off; the least confidence is the 1f spike's starting value. The least height (2026-11-10, the owner's dune clips:
        // every read of a plate box under 38 px high had 3 or more of its characters wrong, every read at 38 px or more 4 at most, most 1 or 2).
        Plates = false,
        PlateMinConfidence = 0.6,
        PlateMinHeight = 38,

        // The plate formats: Russian first and alone for now; the formats file marks the same as on by default.
        PlateFormats = ["ru-car"],

        // The tier-2 budget (1f Task 1's starting values, owner to confirm on the box).
        Tier2HourlySeconds = 600,
        OvernightFrom = "01:00",
        OvernightTo = "06:00",
        OvernightSeconds = 3600,

        // ("3 s for everyone"), 2 s since 2026-11-18: an event opens 2 s before it starts.
        EventLeadIn = TimeSpan.FromSeconds(2),

        // The analysis replay: two minutes is a long look at one moment; five seconds warms the tracker (a track confirms in a few frames).
        ReplayMax = TimeSpan.FromSeconds(120),
        ReplayPreroll = TimeSpan.FromSeconds(5),

        // Start at 10 % and let Task 12 check it on the box.
        ReplayLiveImpactPercent = 10,

        // Face recognition (1h): the threshold is the 1h spike's provisional one (Q1) until calibration replaces it: MobileFaceNet's,
        // the default embedder, at a false-match rate of 1 in 10,000 on LFW (0.284; ResNet-50's is 0.259, so stricter for it). The least
        // face stays 80 px (smaller faces risk misses and, worse, false matches; a band for small faces may come later).
        // The middle tier on for small cameras; vectors of people not enrolled kept as their faces are.
        FaceMatchThreshold = 0.28,
        FaceMinSize = 80,
        FaceMiddleTier = MiddleTierMode.Auto,
        FaceEmbeddingDays = 14,
        FaceListCooldown = TimeSpan.FromSeconds(60),
        // 1h D10: a name is high 0.05 above a calibrated threshold.
        FaceHighMargin = 0.05,
        // F7: off, as before (owner: by default only what is most likely really there). The floor is the tracker's low threshold's double.
        DetectionKeepWeak = false,
        DetectionWeakFloor = 0.2,
        DetectionWeakDays = 7,

        // Autotrack (1k): off; auto moves (calibrated steps unless continuous moves were measured to work); the plan's dead zone; lost
        // 10 s, a follow at most 300 s; 30 s between automatic starts (owner); unset return point (home); no zoom (owner: built last).
        AutotrackEnabled = false,
        AutotrackMoveMode = Bullseye.Control.Domain.Settings.AutotrackMoveMode.Auto,
        AutotrackAim = Bullseye.Control.Domain.Settings.AutotrackAim.HeadBody,
        AutotrackDeadZone = Autotrack.AutotrackFigures.DeadZone,
        AutotrackLostAfter = Autotrack.AutotrackFigures.LostAfter,
        AutotrackCooldown = Autotrack.AutotrackFigures.Cooldown,
        AutotrackMaxDuration = Autotrack.AutotrackFigures.MaxDuration,
        AutotrackReturnPreset = null,
        AutotrackZoom = false,
        AutotrackPreferPeople = true,
        AutotrackFollowEverything = false,

        // Smart search (1g; Q8): off; a scene every 300 s when nothing else made one; at most one event, motion or change scene
        // per 30 s; picture change 12 (a guess until the spike's V6); the attribute confidence 0.5 (a placeholder until Task 1); vectors kept as long
        // as their objects or footage.
        SmartSearch = false,
        SmartSearchSceneInterval = TimeSpan.FromSeconds(300),
        SmartSearchSceneEventGap = TimeSpan.FromSeconds(30),
        SmartSearchSceneChange = 8,
        SmartSearchMinConfidence = 0.5,
        SmartSearchVectorDays = 0,
        SmartSearchModel = string.Empty,

        // Release plumbing: the version check is on (it sends nothing but the version), stable channel, once a day.
        UpdatesCheck = true,
        UpdatesChannel = UpdateChannel.Stable,
        UpdatesCheckInterval = TimeSpan.FromHours(24),
        // Release plumbing, Task 10: automatic updates are off until an admin turns them on; the window opens at 03:00.
        UpdatesAuto = UpdateAuto.Notify,
        UpdatesMinAgeDays = 3,
        UpdatesWindow = "03:00",
    };
}

/// <summary>
/// An admin's own plate format (<c>plates.own_formats</c>): its id (<c>own-</c>, then lower-case letters and digits, as
/// <c>plates.formats</c> lists it), its name, its country if any (ISO 3166-1 alpha-2), the script its letters are in, its mask and its region's
/// (one syntax: a set's name, <c>9</c> a digit, <c>?</c> after a position optional, space <c>-</c> <c>.</c> <c>/</c> separators), and its sets'
/// letters, typed in its script. The plates module compiles it; the core keeps and checks it.
/// </summary>
public sealed record OwnPlateFormat(
    string Id,
    string Name,
    string? Country,
    string Script,
    string Mask,
    string? Region,
    IReadOnlyList<OwnPlateSet> Sets)
{
    public bool Equals(OwnPlateFormat? other) =>
        other is not null && Id == other.Id && Name == other.Name && Country == other.Country && Script == other.Script && Mask == other.Mask
        && Region == other.Region && Sets.SequenceEqual(other.Sets);

    public override int GetHashCode() => HashCode.Combine(Id, Name, Mask);
}

/// <summary>One set of an own plate format: its name (one capital letter, as the mask names it) and its letters.</summary>
public sealed record OwnPlateSet(string Name, string Characters);
