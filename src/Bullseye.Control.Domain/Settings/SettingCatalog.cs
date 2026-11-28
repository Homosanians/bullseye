namespace Bullseye.Control.Domain.Settings;

/// <summary>The layers that may set a setting.</summary>
[Flags]
public enum SettingLevels
{
    None = 0,
    Global = 1,
    Camera = 2,
    Mode = 4,
}

/// <summary>
/// The path of every setting. Paths name a setting in provenance, validation problems
/// and change lists, and follow the keys of the YAML export. The retention and storage
/// names are the ones the retention planner's policy uses.
/// </summary>
public static class SettingPaths
{
    public const string Mode = "recording.mode";
    public const string Streams = "recording.streams";
    public const string Audio = "recording.audio";
    public const string PreferVideoCodecs = "camera.prefer.video_codecs";
    public const string PreferAudioCodecs = "camera.prefer.audio_codecs";
    public const string TalkVolume = "audio.talk_volume";
    public const string AudioRetentionDays = "recording.audio_retention_days";
    public const string SegmentLength = "recording.segment_length";
    public const string PreRoll = "events.pre_roll";
    public const string PostRoll = "events.post_roll";
    /// <summary>Retired (F8 item 7): its Alert column became the "Camera alarms" filters and its Keep footage their keep-footage rules.</summary>
    public const string CountedEvents = "events.counted";
    public const string HoldWindow = "events.hold_window";
    public const string MaxEventDuration = "events.max_duration";
    public const string RetentionTotalDays = "retention.total_days";
    public const string RetentionTiered = "retention.tiered";
    public const string RetentionHighQualityDays = "retention.high_quality_days";
    public const string SpaceLimitPercent = "storage.space_limit_percent";
    public const string SpaceLimitBytes = "storage.space_limit_bytes";
    public const string WriteQueueBudgetBytes = "storage.write_queue_budget_bytes";
    public const string SlowDiskPriority = "storage.slow_disk_priority";
    public const string LockedShareWarningPercent = "storage.locked_share_warning_percent";
    public const string MainSilenceTimeout = "streams.main.silence_timeout";
    public const string SubSilenceTimeout = "streams.sub.silence_timeout";
    public const string LogRules = "system.log_rules";
    public const string Jurisdiction = "privacy.jurisdiction";
    public const string FaceRecognition = "analysis.face_recognition";
    public const string UnknownFaceDays = "analysis.unknown_face_days";
    public const string TlsTrust = "cameras.tls_trust";
    public const string Multicast = "discovery.multicast";
    public const string NetworkScan = "discovery.network_scan";
    public const string NetworkScanRange = "discovery.network_scan_range";
    public const string RetentionStrategy = "retention.strategy";
    public const string RetentionHighQualityShare = "retention.high_quality_share";
    public const string RetentionMaxDays = "retention.max_days";
    public const string RetentionCapRegularHq = "retention.cap_regular_hq";
    public const string RetentionCapRegularLq = "retention.cap_regular_lq";
    public const string RetentionCapEventHq = "retention.cap_event_hq";
    public const string RetentionCapEventLq = "retention.cap_event_lq";
    public const string RetentionEventMode = "retention.event_mode";
    public const string RetentionEventHqDays = "retention.event_hq_days";
    public const string RetentionEventLqDays = "retention.event_lq_days";
    public const string RetentionEventSpacePercent = "retention.event_space_percent";
    public const string RetentionEventQuality = "retention.event_quality";
    public const string RetentionEventQualityOwn = "retention.event_quality_own";
    public const string RetentionEventHqShare = "retention.event_hq_share";
    public const string RetentionCameraSharing = "retention.camera_sharing";
    public const string RetentionQualitySplit = "retention.quality_split";
    public const string SeamlessTiles = "liveview.seamless_tiles";
    public const string LiveQuality = "liveview.quality";
    public const string LiveLabels = "liveview.labels";
    public const string DimWhenCatchingUp = "liveview.dim_when_catching_up";
    public const string ThumbnailsFollowPlayback = "liveview.thumbnails_follow_playback";
    public const string LiveFit = "liveview.fit";
    public const string PtzEnabled = "ptz.enabled";
    public const string PtzReturnHomeAfter = "ptz.return_home_after";
    public const string PtzSwapAxes = "ptz.swap_axes";
    public const string PtzInvertPan = "ptz.invert_pan";
    public const string PtzInvertTilt = "ptz.invert_tilt";
    public const string PtzPad = "ptz.pad";
    public const string PtzButtonSpeed = "ptz.button_speed";
    public const string PtzMoveMode = "ptz.move_mode";
    public const string PtzViewPanShare = "ptz.view_pan_share";
    public const string PtzViewTiltShare = "ptz.view_tilt_share";
    public const string Timestamps = "cameras.timestamps";
    public const string HealthStreamDownAfter = "health.stream_down_after";
    public const string HealthFlapCount = "health.flap_count";
    public const string HealthFlapWindow = "health.flap_window";
    public const string HealthLostMinutesPerHour = "health.lost_minutes_per_hour";
    public const string HealthGroupCount = "health.group_count";
    public const string HealthGroupWindow = "health.group_window";
    public const string HealthMergeWithin = "health.merge_within";
    public const string PublicUrl = "network.public_url";
    public const string LogsAuditDays = "logs.audit_days";
    public const string LogsEventDays = "logs.event_days";
    public const string SessionIdleLimit = "sessions.idle_limit";
    public const string SessionLongest = "sessions.longest";
    public const string ClockSync = "clock.sync";
    public const string ClockNtpServer = "clock.ntp_server";
    public const string TimeZone = "time.zone";
    public const string TimeClockFormat = "time.clock_format";
    public const string TimeDateFormat = "time.date_format";
    public const string DetectionEnabled = "detection.enabled";
    public const string DetectionWake = "detection.wake";
    public const string MotionSensitivity = "detection.motion_sensitivity";
    public const string MotionEventSensitivity = "detection.motion_event_sensitivity";
    public const string DetectionRateFps = "detection.rate_fps";
    public const string DetectionLabels = "detection.labels";
    public const string DetectionMinScore = "detection.min_score";
    public const string DetectionMinBoxHeight = "detection.min_box_height";
    public const string MotionLookbackSeconds = "detection.motion_lookback_seconds";
    public const string PtzAwayAlerts = "detection.ptz_away_alerts";
    public const string DetectionRecheckSkipped = "detection.recheck_skipped";
    public const string HardwareDecode = "analysis.hw_decode";
    public const string DetectionModel = "detection.model";
    public const string NotificationBreakTime = "notifications.break_time";
    public const string Plates = "analysis.plates";
    public const string PlateMinConfidence = "plates.min_confidence";
    public const string PlateMinHeight = "plates.min_height";
    public const string PlateFormats = "plates.formats";
    public const string PlateOwnFormats = "plates.own_formats";
    public const string Tier2HourlySeconds = "analysis.tier2_hourly_seconds";
    public const string OvernightFrom = "analysis.overnight_from";
    public const string OvernightTo = "analysis.overnight_to";
    public const string OvernightSeconds = "analysis.overnight_seconds";
    public const string EventLeadIn = "playback.event_lead_in";
    public const string ReplayMaxSeconds = "analysis.replay_max_seconds";
    public const string ReplayPrerollSeconds = "analysis.replay_preroll_seconds";
    public const string ReplayLiveImpactPercent = "analysis.replay_live_impact_percent";
    public const string FaceMatchThreshold = "faces.match_threshold";
    public const string FaceMinSize = "faces.min_size";
    public const string FaceMiddleTier = "faces.middle_tier";
    public const string FaceEmbeddingDays = "analysis.face_embedding_days";
    public const string FaceListCooldown = "faces.list_cooldown";
    public const string FaceHighMargin = "faces.high_margin";
    public const string DetectionKeepWeak = "detection.keep_weak";
    public const string DetectionWeakFloor = "detection.weak_floor";
    public const string DetectionWeakDays = "detection.weak_days";
    public const string AutotrackEnabled = "autotrack.enabled";
    public const string AutotrackMoveMode = "autotrack.move_mode";
    public const string AutotrackAim = "autotrack.aim";
    public const string AutotrackDeadZone = "autotrack.dead_zone";
    public const string AutotrackLostAfter = "autotrack.lost_after";
    public const string AutotrackCooldown = "autotrack.cooldown";
    public const string AutotrackMaxDuration = "autotrack.max_duration";
    public const string AutotrackReturnPreset = "autotrack.return_preset";
    public const string AutotrackZoom = "autotrack.zoom";
    public const string AutotrackPreferPeople = "autotrack.prefer_people";
    public const string AutotrackFollowEverything = "autotrack.follow_everything";
    public const string SmartSearch = "analysis.smart_search";
    public const string SmartSearchSceneInterval = "smart_search.scene_interval";
    public const string SmartSearchSceneEventGap = "smart_search.scene_event_gap";
    public const string SmartSearchSceneChange = "smart_search.scene_change";
    public const string SmartSearchMinConfidence = "smart_search.min_confidence";
    public const string SmartSearchVectorDays = "smart_search.vector_days";
    public const string SmartSearchModel = "smart_search.model";
    public const string UpdatesCheck = "updates.check";
    public const string UpdatesChannel = "updates.channel";
    public const string UpdatesCheckInterval = "updates.check_interval";
    public const string UpdatesAuto = "updates.auto";
    public const string UpdatesWindow = "updates.window";
    public const string UpdatesMinAgeDays = "updates.min_age_days";

    /// <summary>The weekly schedule of modes. Not a layered setting; see <see cref="ModeSchedule"/>.</summary>
    public const string ModeSchedule = "modes.schedule";

    /// <summary>The mode switched to by hand. Not a layered setting; see <see cref="ManualModeSelection"/>.</summary>
    public const string ManualMode = "modes.manual";
}

/// <summary>One setting: where it may be set, its unit and what it does.</summary>
public sealed record SettingInfo(string Path, SettingLevels Levels, string Unit, string Description)
{
    public bool AllowedAt(SettingLayer layer) => layer switch
    {
        SettingLayer.Default => true,
        SettingLayer.Global => Levels.HasFlag(SettingLevels.Global),
        SettingLayer.Camera => Levels.HasFlag(SettingLevels.Camera),
        SettingLayer.Mode => Levels.HasFlag(SettingLevels.Mode),
        _ => false,
    };
}

/// <summary>
/// Every setting the control domain knows. The resolver and the validator both read
/// levels from here, so a setting's levels are stated once.
///
/// Owner ruling, 2026-10-13, updated 2026-11-23 (modes spec): a mode changes recording, alerts and automatic autotrack; retention never
/// depends on the mode. Alerts follow the mode through a filter's Mode condition, not a setting. So the mode level holds the recording
/// mode and <c>autotrack.enabled</c>, and nothing else; only automatic follows read the mode's <c>autotrack.enabled</c>.
/// </summary>
public static class SettingCatalog
{
    private const SettingLevels GlobalOnly = SettingLevels.Global;
    private const SettingLevels CameraOnly = SettingLevels.Camera;
    private const SettingLevels GlobalAndCamera = SettingLevels.Global | SettingLevels.Camera;
    private const SettingLevels AllLevels = GlobalAndCamera | SettingLevels.Mode;

    /// <summary>
    /// The settings a module owns outside its namespace (<c>&lt;id&gt;.*</c>), by path, with the module's id. They were named before
    /// the module rule and keep their paths, so values already stored keep working. A manifest may own one only when it is listed
    /// here for that module: a manifest alone never claims a core setting. The switch, which may sit with its kind, needs no entry.
    /// The faces module owns face vector retention.
    /// </summary>
    public static IReadOnlyDictionary<string, string> OwnedOutsideNamespace { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [SettingPaths.FaceEmbeddingDays] = "faces",
    };

    public static SettingInfo Mode { get; } = new(
        SettingPaths.Mode, AllLevels, "mode", "Always, Events only or Never.");

    public static SettingInfo Streams { get; } = new(
        SettingPaths.Streams, GlobalAndCamera, "streams", "Record main, sub or both.");

    public static SettingInfo Audio { get; } = new(
        SettingPaths.Audio, GlobalAndCamera, "on/off", "Record audio.");

    public static SettingInfo PreferVideoCodecs { get; } = new(
        SettingPaths.PreferVideoCodecs, GlobalAndCamera, "codecs", "The video codecs wanted of the camera, most wanted first: any of H265, H264 and MJPEG. At adoption and at each refresh of its audio, each stream is set to the first one it offers. Empty leaves the camera as it is.");

    public static SettingInfo PreferAudioCodecs { get; } = new(
        SettingPaths.PreferAudioCodecs, GlobalAndCamera, "codecs", "The audio codecs wanted of the camera, most wanted first: any of AAC, G711 and G726. At adoption and at each refresh of its audio, each stream whose audio is on is set to the first one it offers; audio is never turned on. Empty leaves the camera as it is.");

    public static SettingInfo TalkVolume { get; } = new(
        SettingPaths.TalkVolume, GlobalAndCamera, "percent", "How loud your voice reaches the camera's speaker, 1 to 100 percent of what the browser captured. Lower it for a speaker that is too loud.");

    public static SettingInfo AudioRetentionDays { get; } = new(
        SettingPaths.AudioRetentionDays, GlobalAndCamera, "days", "Removes the sound from older footage and keeps its picture: past this many days a segment's audio is overwritten in place. At most the video's retention; unset means the video's retention.");

    public static SettingInfo SegmentLength { get; } = new(
        SettingPaths.SegmentLength, GlobalOnly, "seconds", "Seconds per segment file.");

    public static SettingInfo PreRoll { get; } = new(
        SettingPaths.PreRoll, GlobalAndCamera, "seconds", "Kept before an event starts.");

    public static SettingInfo PostRoll { get; } = new(
        SettingPaths.PostRoll, GlobalAndCamera, "seconds", "Kept after an event ends.");

    public static SettingInfo HoldWindow { get; } = new(
        SettingPaths.HoldWindow, GlobalAndCamera, "seconds", "How long footage outside events is kept in Events only, 2 minutes to 24 hours.");

    public static SettingInfo MaxEventDuration { get; } = new(
        SettingPaths.MaxEventDuration, GlobalAndCamera, "seconds", "The longest a camera event stays open; the camera's own end time is used when it comes earlier.");

    public static SettingInfo RetentionTotalDays { get; } = new(
        SettingPaths.RetentionTotalDays, GlobalAndCamera, "days", "How long anything recorded is kept.");

    public static SettingInfo RetentionTiered { get; } = new(
        SettingPaths.RetentionTiered, GlobalAndCamera, "on/off", "Keep high quality for fewer days than low quality.");

    public static SettingInfo RetentionHighQualityDays { get; } = new(
        SettingPaths.RetentionHighQualityDays, GlobalAndCamera, "days", "How long the main stream is kept when tiered; at most the total days.");

    public static SettingInfo SpaceLimitPercent { get; } = new(
        SettingPaths.SpaceLimitPercent, GlobalOnly, "percent", "Space limit as a share of the recordings volume; 1 to 100.");

    public static SettingInfo SpaceLimitBytes { get; } = new(
        SettingPaths.SpaceLimitBytes, GlobalOnly, "bytes", "Space limit in bytes; when set, replaces the percent.");

    public static SettingInfo WriteQueueBudgetBytes { get; } = new(
        SettingPaths.WriteQueueBudgetBytes, GlobalOnly, "bytes", "Memory shared by all write queues, at least 64 MiB when set; unset means 1/16 of RAM, at least 64 MiB.");

    public static SettingInfo SlowDiskPriority { get; } = new(
        SettingPaths.SlowDiskPriority, GlobalOnly, "priority", "Which stream keeps its queue when the disk is too slow.");

    public static SettingInfo LockedShareWarningPercent { get; } = new(
        SettingPaths.LockedShareWarningPercent, GlobalOnly, "percent", "Warn when locked clips pass this share of the space limit; 1 to 100.");

    public static SettingInfo MainSilenceTimeout { get; } = new(
        SettingPaths.MainSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the main stream before its session is restarted.");

    public static SettingInfo SubSilenceTimeout { get; } = new(
        SettingPaths.SubSilenceTimeout, GlobalAndCamera, "seconds", "Silence on the sub stream before its session is restarted.");

    public static SettingInfo LogRules { get; } = new(
        SettingPaths.LogRules, GlobalOnly, "rules", "Minimum log level by component or by attribute.");

    public static SettingInfo FaceRecognition { get; } = new(
        SettingPaths.FaceRecognition, GlobalAndCamera, "on/off", "Recognize faces; off unless switched on.");

    public static SettingInfo Jurisdiction { get; } = new(
        SettingPaths.Jurisdiction, GlobalOnly, "preset", "Jurisdiction preset that suggests starting values; \"none\" for no preset.");

    public static SettingInfo UnknownFaceDays { get; } = new(
        SettingPaths.UnknownFaceDays, GlobalAndCamera, "days", "How long faces of unknown people are kept: 0 discards at once, or indefinitely.");

    public static SettingInfo TlsTrust { get; } = new(
        SettingPaths.TlsTrust, GlobalAndCamera, "trust", "How a camera's HTTPS certificate is trusted: on first use, after you check its fingerprint, or only when the server trusts it already.");

    public static SettingInfo Multicast { get; } = new(
        SettingPaths.Multicast, GlobalOnly, "on/off", "Look for cameras with WS-Discovery multicast when Add camera opens.");

    public static SettingInfo NetworkScan { get; } = new(
        SettingPaths.NetworkScan, GlobalOnly, "on/off", "Also scan the network for cameras when Add camera opens.");

    public static SettingInfo NetworkScanRange { get; } = new(
        SettingPaths.NetworkScanRange, GlobalOnly, "network", "The private network the scan covers, at most a /16, or a list of them; empty means the server's own network.");

    public static SettingInfo SeamlessTiles { get; } = new(
        SettingPaths.SeamlessTiles, GlobalOnly, "on/off", "Live view tiles touch, with no gaps, rounded corners or padding, like a video wall.");

    public static SettingInfo LiveQuality { get; } = new(
        SettingPaths.LiveQuality, GlobalAndCamera, "quality", "Which stream the live view plays: auto (sub in the grid, main in the large view), high (main everywhere) or low (sub everywhere).");

    public static SettingInfo LiveLabels { get; } = new(
        SettingPaths.LiveLabels, GlobalOnly, "labels", "When a live picture shows the camera name and status: always, on hover (any status besides live always shows) or off (a problem still shows as a badge).");

    public static SettingInfo DimWhenCatchingUp { get; } = new(
        SettingPaths.DimWhenCatchingUp, GlobalOnly, "on/off", "Dim the picture while a live picture is catching up or holding a frame; when off only the status label says so.");

    public static SettingInfo ThumbnailsFollowPlayback { get; } = new(
        SettingPaths.ThumbnailsFollowPlayback, GlobalOnly, "on/off", "While the large view plays a recording, the small pictures beside it play the same moment of their own cameras; when off they stay live.");

    public static SettingInfo LiveFit { get; } = new(
        SettingPaths.LiveFit, GlobalAndCamera, "fit", "How a picture fills its frame: contain (the whole picture, with bars), cover (fills the frame, cropped) or stretch (fills the frame, distorted).");
    public static SettingInfo PtzEnabled { get; } = new(
        SettingPaths.PtzEnabled, CameraOnly, "on/off", "Set per camera only. Off makes a camera that reports PTZ count as fixed everywhere: no PTZ controls in Live, no autotrack, follow rules or move home, and its zones never pause as away. For a fixed camera that says it has PTZ. On unless switched off; a camera that reports no PTZ is fixed either way.");

    public static SettingInfo PtzReturnHomeAfter { get; } = new(
        SettingPaths.PtzReturnHomeAfter, GlobalAndCamera, "seconds", "Seconds without control after which a PTZ camera goes home, 0 to 3600; 0 means never.");

    public static SettingInfo PtzSwapAxes { get; } = new(
        SettingPaths.PtzSwapAxes, GlobalAndCamera, "on/off", "For a PTZ camera whose up and down move it left and right. Pan and tilt trade places. The server applies it before a move is sent.");

    public static SettingInfo PtzInvertPan { get; } = new(
        SettingPaths.PtzInvertPan, GlobalAndCamera, "on/off", "For a PTZ camera that pans the wrong way: left and right trade places. The server applies it before a move is sent.");

    public static SettingInfo PtzInvertTilt { get; } = new(
        SettingPaths.PtzInvertTilt, GlobalAndCamera, "on/off", "For a PTZ camera that tilts the wrong way: up and down trade places. The server applies it before a move is sent.");

    public static SettingInfo PtzPad { get; } = new(
        SettingPaths.PtzPad, GlobalAndCamera, "pad", "The PTZ control: a joystick (drag to move) or buttons (up, down, left, right, zoom and home; a button moves the camera while it is held and stops it when let go).");

    public static SettingInfo PtzButtonSpeed { get; } = new(
        SettingPaths.PtzButtonSpeed, GlobalAndCamera, "speed", "How fast a held PTZ button moves the camera, 0.1 to 1; the joystick does not use it.");

    public static SettingInfo PtzMoveMode { get; } = new(
        SettingPaths.PtzMoveMode, CameraOnly, "mode", "Set per camera only, since it depends on the camera. How a click on the picture moves the camera: auto (the best the camera has; absolute once both view shares are measured by the calibration), fov (a move by a share of the view) or absolute (to a computed position). A camera with only continuous moves has no click to move; its pad still works. The buttons do not use it: they move the camera from the press to the release. The foundation of autotracking.");

    public static SettingInfo PtzViewPanShare { get; } = new(
        SettingPaths.PtzViewPanShare, CameraOnly, "share", "Set per camera only, by the calibration in its PTZ settings. The share of the camera's absolute pan range its widest picture spans, 0.01 to 1. The absolute move mode uses it, and auto uses the absolute move once both shares are measured; the fov and relative modes do not. Unset: a rough 0.25.");

    public static SettingInfo PtzViewTiltShare { get; } = new(
        SettingPaths.PtzViewTiltShare, CameraOnly, "share", "Set per camera only, by the calibration in its PTZ settings. The share of the camera's absolute tilt range its widest picture spans, 0.01 to 1. The absolute move mode uses it, and auto uses the absolute move once both shares are measured; the fov and relative modes do not. Unset: a rough 0.15.");

    public static SettingInfo RetentionStrategy { get; } = new(
        SettingPaths.RetentionStrategy, GlobalOnly, "strategy", "How footage ages out: automatically by space (the server shares the disk by each camera's bitrate), or after a fixed number of days.");

    public static SettingInfo RetentionHighQualityShare { get; } = new(
        SettingPaths.RetentionHighQualityShare, GlobalAndCamera, "percent", "Automatic retention: the share of a camera's space kept for the main stream, 10 to 90; the rest keeps the sub stream longer.");

    public static SettingInfo RetentionMaxDays { get; } = new(
        SettingPaths.RetentionMaxDays, GlobalAndCamera, "days", "Automatic retention: never keep footage longer than this, whatever the space; 1 to 3650, unset means no cap.");

    public static SettingInfo RetentionCapRegularHq { get; } = new(
        SettingPaths.RetentionCapRegularHq, GlobalAndCamera, "hours", "Regular footage of the main stream is removed once it is older than this, even while there is room. Regular footage is every main stream segment the event footage mode does not keep apart: with the mode off, or keeping only the sub stream's events, that includes footage a kept event overlaps. Read under either strategy: it only shortens what the age limit or the main stream's days keep. It can shorten event footage the mode keeps, but never below that footage's own rule: its event days in days mode, its stream's days without this cap in share mode, or the age limit under automatic retention, each shortened only by the event cap. 1 to 87600 hours (3650 days); unset means no cap.");

    public static SettingInfo RetentionCapRegularLq { get; } = new(
        SettingPaths.RetentionCapRegularLq, GlobalAndCamera, "hours", "Regular footage of the sub stream is removed once it is older than this, even while there is room. Regular footage is every sub stream segment the event footage mode does not keep apart: with the mode off, or keeping only the main stream's events, that includes footage a kept event overlaps. Read under either strategy: it only shortens what the age limit or the total days keep. It can shorten event footage the mode keeps, but never below that footage's own rule: its event days in days mode, its stream's days without this cap in share mode, or the age limit under automatic retention, each shortened only by the event cap. 1 to 87600 hours (3650 days); unset means no cap.");

    public static SettingInfo RetentionCapEventHq { get; } = new(
        SettingPaths.RetentionCapEventHq, GlobalAndCamera, "hours", "Event footage of the main stream is removed once it is older than this, even while there is room. Read under either strategy, and only while the event footage mode keeps the main stream's events. Event footage always lives at least as long as the main stream's regular footage, so this shortens only how much longer events are kept. 1 to 87600 hours (3650 days); unset means no cap.");

    public static SettingInfo RetentionCapEventLq { get; } = new(
        SettingPaths.RetentionCapEventLq, GlobalAndCamera, "hours", "Event footage of the sub stream is removed once it is older than this, even while there is room. Read under either strategy, and only while the event footage mode keeps the sub stream's events. Event footage always lives at least as long as the sub stream's regular footage, so this shortens only how much longer events are kept. 1 to 87600 hours (3650 days); unset means no cap.");

    public static SettingInfo RetentionEventMode { get; } = new(
        SettingPaths.RetentionEventMode, GlobalAndCamera, "mode", "How event footage is kept, under either strategy: off (it ages like any other footage), days (each stream's event footage is kept for its own number of days, and goes for space after the regular footage) or share (event footage may take at most a share of the space for recordings, and within it goes for space after the regular footage).");

    public static SettingInfo RetentionEventHqDays { get; } = new(
        SettingPaths.RetentionEventHqDays, GlobalAndCamera, "days", "Event footage in days mode: how long the main stream's event footage is kept, 1 to 3650; never less than the main stream's own days.");

    public static SettingInfo RetentionEventLqDays { get; } = new(
        SettingPaths.RetentionEventLqDays, GlobalAndCamera, "days", "Event footage in days mode: how long the sub stream's event footage is kept, 1 to 3650; never less than the sub stream's own days.");

    public static SettingInfo RetentionEventSpacePercent { get; } = new(
        SettingPaths.RetentionEventSpacePercent, GlobalAndCamera, "percent", "Event footage in share mode: the most of the space for recordings event footage may take, 1 to 90; the oldest beyond it goes like regular footage.");

    public static SettingInfo RetentionEventQuality { get; } = new(
        SettingPaths.RetentionEventQuality, GlobalAndCamera, "quality", "Which event footage the mode keeps: split (both streams), hq (the main stream only) or lq (the sub stream only); the other stream's event footage ages like regular footage.");

    public static SettingInfo RetentionEventQualityOwn { get; } = new(
        SettingPaths.RetentionEventQualityOwn, GlobalAndCamera, "on/off", "Event footage in share mode, both streams: off splits the share as the camera's own footage is split; on splits it by the event high quality share.");

    public static SettingInfo RetentionEventHqShare { get; } = new(
        SettingPaths.RetentionEventHqShare, GlobalAndCamera, "percent", "Event footage in share mode with its own split: the part of the share, 10 to 90 percent, for the main stream.");

    public static SettingInfo Timestamps { get; } = new(
        SettingPaths.Timestamps, GlobalAndCamera, "clock", "Which clock a camera's footage follows: auto (the camera's own, corrected when it is found to run at the wrong rate), camera (always the camera's) or arrival (when the frames arrive).");

    public static SettingInfo RetentionCameraSharing { get; } = new(
        SettingPaths.RetentionCameraSharing, GlobalOnly, "sharing", "Automatic retention: how the disk is shared between cameras. equal_time gives every camera the same number of days (busy cameras get more disk); equal_space gives every camera the same space.");

    public static SettingInfo RetentionQualitySplit { get; } = new(
        SettingPaths.RetentionQualitySplit, GlobalAndCamera, "split", "Automatic retention: what the high quality share divides. time keeps high quality for that part of the history; space gives that part of the camera's space to high quality.");

    public static SettingInfo HealthStreamDownAfter { get; } = new(
        SettingPaths.HealthStreamDownAfter, GlobalAndCamera, "seconds", "How long a stream sends no video before it counts as down, 10 to 3600; a camera whose streams are all down is offline. Replaces events.offline_after.");

    public static SettingInfo HealthFlapCount { get; } = new(
        SettingPaths.HealthFlapCount, GlobalAndCamera, "count", "How many times a stream's connection may break off within the flapping window before the stream counts as flapping, 2 to 100.");

    public static SettingInfo HealthFlapWindow { get; } = new(
        SettingPaths.HealthFlapWindow, GlobalAndCamera, "seconds", "The window the flapping count is taken over, 60 to 3600 seconds.");

    public static SettingInfo HealthLostMinutesPerHour { get; } = new(
        SettingPaths.HealthLostMinutesPerHour, GlobalAndCamera, "minutes", "How many minutes of expected recording may be missing within a rolling hour before it is a problem, 1 to 59.");

    public static SettingInfo HealthGroupCount { get; } = new(
        SettingPaths.HealthGroupCount, GlobalOnly, "count", "How many cameras going down together count as one network problem, 2 to 1000; half of all cameras when that is fewer, never below 2.");

    public static SettingInfo HealthGroupWindow { get; } = new(
        SettingPaths.HealthGroupWindow, GlobalOnly, "seconds", "How close together cameras must go down to count as going down together, 10 to 600 seconds. A camera's own problem is told once this has passed without a group.");

    public static SettingInfo HealthMergeWithin { get; } = new(
        SettingPaths.HealthMergeWithin, GlobalAndCamera, "seconds", "A problem that clears and comes back within this long is the same problem, counted once more, 0 to 3600 seconds; it ends only once it has stayed clear this long.");

    public static SettingInfo PublicUrl { get; } = new(
        SettingPaths.PublicUrl, GlobalOnly, "address", "The address people outside your network open Bullseye by; share and invite links are built from it.");

    public static SettingInfo LogsAuditDays { get; } = new(
        SettingPaths.LogsAuditDays, GlobalOnly, "days", "How long the audit log keeps who did what.");

    public static SettingInfo LogsEventDays { get; } = new(
        SettingPaths.LogsEventDays, GlobalOnly, "days", "How long the event log keeps events.");

    public static SettingInfo SessionIdleLimit { get; } = new(
        SettingPaths.SessionIdleLimit, GlobalOnly, "seconds", "Sign out after inactivity: a session not used for this long ends; every use starts it again. 1 hour to 365 days, at most the longest session.");

    public static SettingInfo SessionLongest { get; } = new(
        SettingPaths.SessionLongest, GlobalOnly, "seconds", "Longest session: a session ends this long after the sign-in, however much it is used. 1 hour to 365 days, at least the time of inactivity.");

    public static SettingInfo ClockSync { get; } = new(
        SettingPaths.ClockSync, GlobalAndCamera, "choice", "How the server keeps a camera's clock right: set it from the server, point it at an NTP server, or leave it alone.");

    public static SettingInfo ClockNtpServer { get; } = new(
        SettingPaths.ClockNtpServer, GlobalOnly, "host name or address", "The NTP server cameras are pointed at, and the one Bullseye checks its own time against. Unset means Bullseye uses a public pool for its check and points no camera at it.");

    public static SettingInfo TimeZone { get; } = new(
        SettingPaths.TimeZone, GlobalOnly, "IANA name", "The time zone the server shows times in and sets cameras to.");

    public static SettingInfo TimeClockFormat { get; } = new(
        SettingPaths.TimeClockFormat, GlobalOnly, "choice", "Whether times show on a 24-hour or a 12-hour clock.");

    public static SettingInfo TimeDateFormat { get; } = new(
        SettingPaths.TimeDateFormat, GlobalOnly, "choice", "The order of day, month and year in dates.");

    // The Detection group (1d, D20): global with a per-camera override, except the decoder and the model, which the AI host has one of.
    public static SettingInfo DetectionEnabled { get; } = new(
        SettingPaths.DetectionEnabled, GlobalAndCamera, "on/off", "Look for people, vehicles and animals in the camera's sub stream; off unless switched on.");

    public static SettingInfo DetectionWake { get; } = new(
        SettingPaths.DetectionWake, GlobalAndCamera, "wake", "What wakes the detector: always (it runs at the frame-rate cap all the time, the full cost), or any of motion (Bullseye looks for motion in the sub stream), camera_events (the camera's own motion and object events) and sound (the camera's audio alarm), at least one.");

    public static SettingInfo MotionSensitivity { get; } = new(
        SettingPaths.MotionSensitivity, GlobalAndCamera, "sensitivity", "How little change in the picture counts as motion for Bullseye, 1 to 100; higher finds smaller changes.");

    public static SettingInfo MotionEventSensitivity { get; } = new(
        SettingPaths.MotionEventSensitivity, GlobalAndCamera, "sensitivity", "How little change in the picture Bullseye keeps as a motion event of its own, 1 to 100; higher finds smaller changes. Motion sensitivity decides what wakes the detector; this decides what is kept as a motion event.");

    public static SettingInfo DetectionRateFps { get; } = new(
        SettingPaths.DetectionRateFps, GlobalAndCamera, "frames per second", "The most frames a second the detector looks at on this camera, 1 to 10.");

    public static SettingInfo DetectionLabels { get; } = new(
        SettingPaths.DetectionLabels, GlobalAndCamera, "labels", "What the detector reports: any of person, vehicle and animal. An empty list reports nothing, so only motion is recorded.");

    public static SettingInfo DetectionMinScore { get; } = new(
        SettingPaths.DetectionMinScore, GlobalAndCamera, "score", "How sure the detector must be before it reports an object, 0.3 to 0.85.");

    public static SettingInfo DetectionMinBoxHeight { get; } = new(
        SettingPaths.DetectionMinBoxHeight, GlobalAndCamera, "percent", "Objects shorter than this share of the picture's height are ignored, 0 to 30 percent; insects at the infrared lights at night are the usual reason to raise it.");

    public static SettingInfo MotionLookbackSeconds { get; } = new(
        SettingPaths.MotionLookbackSeconds, GlobalAndCamera, "seconds", "When motion the server finds itself wakes the detector, it also looks at the frames of this many seconds before, so a fast object half across the picture before motion built up is still found. 0 to 3; 0 is off. Each such camera keeps those frames in memory, at most 16 MB.");

    public static SettingInfo DetectionRecheckSkipped { get; } = new(
        SettingPaths.DetectionRecheckSkipped, GlobalAndCamera, "on/off", "When the detector is too busy for some frames, look at those moments again later from the recording, alongside the live cameras and slowing down whenever live frames would be skipped for it. What this finds is marked as found later: it never notifies, fires a rule or keeps footage. Costs about 14 seconds of detector time per skipped minute on a fast PC, more on a small server.");

    public static SettingInfo PtzAwayAlerts { get; } = new(
        SettingPaths.PtzAwayAlerts, GlobalAndCamera, "on/off", "While a PTZ camera is away from its home position its zones pause; when on, an alert label anywhere in the picture alerts instead.");

    public static SettingInfo NotificationBreakTime { get; } = new(
        SettingPaths.NotificationBreakTime, GlobalAndCamera, "seconds", "After a push about a camera, the next push about it waits this long; what comes in between is counted into it. Tamper, Bullseye's own notices and critical notices are never held. 0 to 3600; 0 is off.");

    // Licence plates (1f, D10): the plates module's switch and the reader's thresholds, global with a per-camera override.
    public static SettingInfo Plates { get; } = new(
        SettingPaths.Plates, GlobalAndCamera, "on/off", "Read the licence plates of vehicles from the camera's recorded main stream; off unless switched on. It reads once its models are installed on Settings › Intelligence.");

    public static SettingInfo PlateMinConfidence { get; } = new(
        SettingPaths.PlateMinConfidence, GlobalAndCamera, "score", "How sure the plate reader must be of a read before it can alert, 0.5 to 0.99. A read below it is kept as a low-confidence read and never alerts.");

    public static SettingInfo PlateMinHeight { get; } = new(
        SettingPaths.PlateMinHeight, GlobalAndCamera, "pixels", "Plates shorter than this many pixels on the main stream's picture are not read, 8 to 200.");

    public static SettingInfo PlateFormats { get; } = new(
        SettingPaths.PlateFormats, GlobalAndCamera, "plate formats", "The plate formats reads are fitted to, first preferred: each read takes the one it fits best, and the order settles only near-ties, so a foreign plate is never forced into the first. A read that fits none is kept as unknown format and never alerts. Empty fits none.");

    public static SettingInfo PlateOwnFormats { get; } = new(
        SettingPaths.PlateOwnFormats, GlobalOnly, "own plate formats", "Plate formats of your own, for plates no listed country has: each a name, its letters in its script and a mask (a set's letter for one of its letters, 9 for a digit, ? after either when it may be left out, spaces and dashes as on the plate). Each joins the plate formats list, where it is switched on and ranked.");

    // The tier-2 budget (1f D6, D6b, Q3): one cap shared by every tier-2 module, counted in whole-job wall time (decoding included).
    public static SettingInfo Tier2HourlySeconds { get; } = new(
        SettingPaths.Tier2HourlySeconds, GlobalAndCamera, "seconds", "How many seconds of recorded-footage analysis (plates, faces) may run in any hour, 0 to 3600: globally Bullseye's total, on a camera that camera's share. Alerts are never held by it, only counted; other work waits for the next hour or the night.");

    public static SettingInfo OvernightFrom { get; } = new(
        SettingPaths.OvernightFrom, GlobalOnly, "HH:MM", "When the night's catch-up budget starts, in the server's time zone.");

    public static SettingInfo OvernightTo { get; } = new(
        SettingPaths.OvernightTo, GlobalOnly, "HH:MM", "When the night's catch-up budget ends, in the server's time zone; before the start means the next morning.");

    public static SettingInfo OvernightSeconds { get; } = new(
        SettingPaths.OvernightSeconds, GlobalOnly, "seconds", "How many seconds of held analysis work may run over the night, on top of the hourly cap, 0 to 86400.");

    // The event lead-in ("3 s for everyone"): one value for every user,
    // given to each in the session, since only admins read the settings.
    public static SettingInfo EventLeadIn { get; } = new(
        SettingPaths.EventLeadIn, GlobalOnly, "seconds", "Opening an event plays from this many seconds before it starts, for everyone: a mark, a detection, a picture, an alert or a search result. A clip or an export keeps the camera's pre-roll. 0 to 30.");

    // The analysis replay (an admin runs a span of recording through the camera's detection again, nothing stored): the box's one replay
    // at a time is capped, and starts a little before the span so objects already there are followed from its first frame.
    public static SettingInfo ReplayMaxSeconds { get; } = new(
        SettingPaths.ReplayMaxSeconds, GlobalOnly, "seconds", "The longest span of recording an analysis replay runs through detection again, 10 to 600 seconds. A longer span is refused.");

    public static SettingInfo ReplayPrerollSeconds { get; } = new(
        SettingPaths.ReplayPrerollSeconds, GlobalOnly, "seconds", "How many seconds before the chosen span an analysis replay starts, so objects already in the picture are followed from the span's first frame, 0 to 30. Never shown and not counted against the longest span.");

    // The most a replay may slow live analysis. Since 2026-11-25 it is also the replay's share of the detector while
    // live cameras keep it busy: without one a replay on a saturated box never got an inference (the AI host's InferenceWorker).
    public static SettingInfo ReplayLiveImpactPercent { get; } = new(
        SettingPaths.ReplayLiveImpactPercent, GlobalOnly, "percent",
        "The most an analysis replay may slow live analysis, 1 to 100 percent of the detector's time. While live cameras keep the detector busy, a replay gets this share of it, never ahead of a camera with a track in an alert zone.");

    // Face recognition (1h, D1 to D5): the matcher's thresholds and the middle tier, global with a per-camera override. The threshold's
    // starting value is provisional until the 1h spike measures it and calibration on reviewed matches replaces it (1h Q1).
    public static SettingInfo FaceMatchThreshold { get; } = new(
        SettingPaths.FaceMatchThreshold, GlobalAndCamera, "score", "How close a face must be to an enrolled person to name them, 0.2 to 0.99. Below it the face stays unknown. The starting value is provisional until an administrator accepts one calibrated from reviewed matches.");

    public static SettingInfo FaceMinSize { get; } = new(
        SettingPaths.FaceMinSize, GlobalAndCamera, "pixels", "Faces shorter than this many pixels on the main stream's picture never name or suggest anyone, 16 to 400. The middle tier may still use them to link a person's track.");

    public static SettingInfo FaceMiddleTier { get; } = new(
        SettingPaths.FaceMiddleTier, GlobalAndCamera, "mode", "Check the face crops of one track by body re-identification within that track. Small faces only link the track; they never name anyone. Needs the body re-ID model: auto (on for cameras whose main stream is 4 MP or less, when the model is installed), on or off.");

    // Embedding retention (1h Q5): face vectors of people who are not enrolled; an enrolled person's samples stay until they are deleted.
    public static SettingInfo FaceEmbeddingDays { get; } = new(
        SettingPaths.FaceEmbeddingDays, GlobalAndCamera, "days", "How long face vectors of people who are not enrolled are kept, 0 to 3650 days: 0 keeps them as long as their objects.");

    // A face list's break between pushes about one person on one camera (1h Task 11), for a list without a break of its own.
    // It starts at the break of a project decision (notifications.break_time's starting value), the one value a project decision had for every list.
    public static SettingInfo FaceListCooldown { get; } = new(
        SettingPaths.FaceListCooldown, GlobalOnly, "seconds", "After a push about a person on a face list, the next push about that person on the same camera waits this long; what comes in between is counted into it. For a list without a break of its own, 0 to a day; 0 is off.");

    // The confidence words of a face name (1h Task 9, D10): high at the camera's match threshold plus this, once an admin has accepted a
    // calibrated threshold; likely from the threshold up. One value for every camera, so a margin always means the same.
    public static SettingInfo FaceHighMargin { get; } = new(
        SettingPaths.FaceHighMargin, GlobalOnly, "score", "How far above the match threshold a face must score to be called a high-confidence match, 0.01 to 0.3. Below it a name is a likely match. Until the threshold is calibrated from reviewed matches, no match is called high.");

    public static SettingInfo HardwareDecode { get; } = new(
        SettingPaths.HardwareDecode, GlobalOnly, "decoder", "How Bullseye decodes video for detection: auto (VA-API when it works, else software), software or vaapi.");

    public static SettingInfo DetectionModel { get; } = new(
        SettingPaths.DetectionModel, GlobalOnly, "model name", "The detector model, by its name in the model registry. A change ends the objects being followed and loads the new model; stored objects keep theirs.");

    // Weaker detections (filters rework F7; owner: "An admin setting; by default only what is most likely really there, as now"): off by default, so only what passes the camera's threshold is kept, as before.
    public static SettingInfo DetectionKeepWeak { get; } = new(
        SettingPaths.DetectionKeepWeak, GlobalOnly, "on/off", "Also keep detections below a camera's least score (detection.min_score), down to the weak floor, marked weak. Every screen still shows only detections at or above the least score; only a filter whose label condition asks for a lower confidence finds weak ones. The camera's own detections are the same whether this is on or off.");

    public static SettingInfo DetectionWeakFloor { get; } = new(
        SettingPaths.DetectionWeakFloor, GlobalOnly, "score", "With weaker detections kept, the least confidence a detection below the least score is kept at, 0.1 to 0.3.");

    // F7: weak detections age out sooner than the event log (like logs.event_days, but their own); they never count toward its row cap.
    public static SettingInfo DetectionWeakDays { get; } = new(
        SettingPaths.DetectionWeakDays, GlobalOnly, "days", "How long weak detections are kept, from 1 day to the event log's days (logs.event_days); they never count toward the event log's limit.");

    // Autotrack (1k): a PTZ camera follows a person or a vehicle by itself, driven by its detector's box.
    public static SettingInfo AutotrackEnabled { get; } = new(
        SettingPaths.AutotrackEnabled, AllLevels, "on/off", "Lets a PTZ camera follow a person or a vehicle by itself, from a click on its live picture or from a filter. It also needs detection on for the camera, and a PTZ that moves by steps or continuously. Off unless switched on. A mode's value acts on automatic follows only; a click on the picture follows in every mode.");

    public static SettingInfo AutotrackMoveMode { get; } = new(
        SettingPaths.AutotrackMoveMode, CameraOnly, "mode", "Set per camera only, since it depends on the camera. How autotrack moves the camera: auto (continuous where the camera's response measurement found continuous moves with a table of speeds, else steps), steps (moves by an amount through the camera's move mode) or continuous (velocity moves; refused until the measurement found them).");

    // Which point of the followed box the camera aims at. head_body is the behaviour before the setting.
    public static SettingInfo AutotrackAim { get; } = new(
        SettingPaths.AutotrackAim, GlobalAndCamera, "aim", "Which part of the followed target the camera keeps in the picture: head_body (a person's head and body, the middle of anything else), centre (the middle of the box) or edges (the camera moves only when an edge of the box nears the edge of the picture, just enough to bring it back; a box too big to fit keeps a person's head, else the middle).");

    public static SettingInfo AutotrackDeadZone { get; } = new(
        SettingPaths.AutotrackDeadZone, GlobalAndCamera, "share", "How far from the middle of the picture, as a share of it, a followed target may be before the camera moves, 0.05 to 0.4.");

    public static SettingInfo AutotrackLostAfter { get; } = new(
        SettingPaths.AutotrackLostAfter, GlobalAndCamera, "seconds", "Seconds a followed target may be out of sight before the follow ends and the camera goes back to its return point, 1 to 60.");

    public static SettingInfo AutotrackCooldown { get; } = new(
        SettingPaths.AutotrackCooldown, GlobalAndCamera, "seconds", "After a follow ends, seconds before a filter may start the next one on the camera, counted once it is back at its return point, 0 to 600. A click to follow never waits for it.");

    public static SettingInfo AutotrackMaxDuration { get; } = new(
        SettingPaths.AutotrackMaxDuration, GlobalAndCamera, "seconds", "The longest a follow lasts before the camera goes back to its return point, 0 to 3600 seconds; 0 means no limit.");

    public static SettingInfo AutotrackReturnPreset { get; } = new(
        SettingPaths.AutotrackReturnPreset, CameraOnly, "preset", "Set per camera only. The preset the camera goes back to when a followed target is lost, a follow reaches its longest or detection stops; unset is the camera's home. After Stop or when a person takes the camera, it stays where it is.");

    public static SettingInfo AutotrackZoom { get; } = new(
        SettingPaths.AutotrackZoom, GlobalAndCamera, "on/off", "While following, zoom to keep the target's size in the picture. Off unless switched on.");

    public static SettingInfo AutotrackPreferPeople { get; } = new(
        SettingPaths.AutotrackPreferPeople, GlobalAndCamera, "on/off", "When a filter starts follows and several objects match, follow a person first: a follow starts on a person before a vehicle, and a follow of a vehicle moves to a person who comes into view. On unless switched off. A click where boxes overlap picks the person either way.");

    // The camera's Follow automatically may be Everything, so following the whole picture needs no filter. Per camera only, beside the
    // camera's filter rule (ptz_autotrack): one select chooses Off, Everything or a filter, never two, so a global value could not stay apart from a filter.
    public static SettingInfo AutotrackFollowEverything { get; } = new(
        SettingPaths.AutotrackFollowEverything, CameraOnly, "on/off", "Set per camera only. Follow automatically everything the camera detects, with no filter: any object starts a follow, a person first (autotrack.prefer_people), wherever it is in the picture. Chosen in the camera's Follow automatically, where it takes the place of a filter's rule. Off unless chosen.");

    // Smart search (1g): search by description, one module off by default. Its values wait for the 1g spike (Task 1).
    public static SettingInfo SmartSearch { get; } = new(
        SettingPaths.SmartSearch, GlobalAndCamera, "on/off", "Describe people, vehicles and scenes so they can be found by their colours or by a sentence; off unless switched on.");

    public static SettingInfo SmartSearchSceneInterval { get; } = new(
        SettingPaths.SmartSearchSceneInterval, GlobalAndCamera, "seconds", "How long a picture may go undescribed: a whole picture is described this long after the last one, whatever made it, 60 to 3600 seconds; 0 turns this timer off (detections, motion and picture changes still describe it).");

    public static SettingInfo SmartSearchSceneEventGap { get; } = new(
        SettingPaths.SmartSearchSceneEventGap, GlobalAndCamera, "seconds", "The least time between two pictures described for a detection, motion or a change of the picture, 0 to 600 seconds.");

    public static SettingInfo SmartSearchSceneChange { get; } = new(
        SettingPaths.SmartSearchSceneChange, GlobalAndCamera, "difference", "How much the picture must change, with no detection, to be described again: checked every 10 seconds against the last picture described, 1 to 255 of mean grey difference on a small copy of it, after both copies are brought to one brightness and contrast, so a change of light alone does not count; 0 is off.");

    public static SettingInfo SmartSearchMinConfidence { get; } = new(
        SettingPaths.SmartSearchMinConfidence, GlobalAndCamera, "score", "How sure a description must be to pass a filter, 0.2 to 0.99. A weaker one is kept but finds nothing. A starting value until it is measured.");

    public static SettingInfo SmartSearchVectorDays { get; } = new(
        SettingPaths.SmartSearchVectorDays, GlobalAndCamera, "days", "How long descriptions are kept, 0 to 3650 days: 0 keeps them as long as their objects or footage.");

    // Global only: the AI host loads one image model for every camera, and a sentence is searched across them all with one model's text tower.
    public static SettingInfo SmartSearchModel { get; } = new(
        SettingPaths.SmartSearchModel, GlobalOnly, "model name", "The embedding model descriptions are made and searched with, by its name in the model library (its image and text models go together). Empty uses the first one installed in the library's order. Descriptions made with another model are found again only after a re-index.");

    // Global only, like every updates.* setting: the version check is the server's, not a camera's (release plumbing, Task 8).
    public static SettingInfo UpdatesCheck { get; } = new(
        SettingPaths.UpdatesCheck, GlobalOnly, "on/off", "Ask GitHub now and then whether a newer release is out. It reads the list of releases and the newest one's release.json, and sends nothing about this server but its version. Off: no request leaves the server for this.");

    public static SettingInfo UpdatesChannel { get; } = new(
        SettingPaths.UpdatesChannel, GlobalOnly, "channel", "Which releases are offered: stable (releases only) or beta (prereleases too).");

    public static SettingInfo UpdatesCheckInterval { get; } = new(
        SettingPaths.UpdatesCheckInterval, GlobalOnly, "seconds", "How often the version check asks, 1 hour to 7 days.");

    // Release plumbing, Task 10: off unless an admin turns it on, and global only, like every updates.* setting.
    public static SettingInfo UpdatesAuto { get; } = new(
        SettingPaths.UpdatesAuto, GlobalOnly, "off, notify or install", "What Bullseye does about a new release. Notify (the default): admins are told it is out. Install: also installs it by itself, in the window, through the updater, once it has been out updates.min_age_days: only one Update now could install (same compose file, not breaking), on the chosen channel, never a version rolled back on this server. Off: admins are not told; an update runs only when an admin asks.");

    public static SettingInfo UpdatesMinAgeDays { get; } = new(
        SettingPaths.UpdatesMinAgeDays, GlobalOnly, "days", "How many days a release must have been out before automatic updates install it, 0 to 30. Update now never waits.");

    public static SettingInfo UpdatesWindow { get; } = new(
        SettingPaths.UpdatesWindow, GlobalOnly, "HH:MM", "When automatic updates may start, in the server's time zone; the window lasts one hour, and one update is asked for at most in each.");

    /// <summary>
    /// The levels, unit and description every path of <see cref="EventRecordPaths"/> shares. Not in <see cref="All"/>: the family has a
    /// path per source and kind, which the codec, the resolver and the settings list name one by one.
    /// </summary>
    public static SettingInfo EventRecord { get; } = new(
        EventRecordPaths.Prefix + "<source>.<kind>", GlobalAndCamera, "on/off", "Record events of this type. Off makes no event, no timeline mark and no notification; video recording goes on.");

    public static IReadOnlyList<SettingInfo> All { get; } =
    [
        Mode,
        Streams,
        Audio,
        PreferVideoCodecs,
        PreferAudioCodecs,
        TalkVolume,
        AudioRetentionDays,
        SegmentLength,
        PreRoll,
        PostRoll,
        HoldWindow,
        MaxEventDuration,
        RetentionTotalDays,
        RetentionTiered,
        RetentionHighQualityDays,
        SpaceLimitPercent,
        SpaceLimitBytes,
        WriteQueueBudgetBytes,
        SlowDiskPriority,
        LockedShareWarningPercent,
        MainSilenceTimeout,
        SubSilenceTimeout,
        LogRules,
        Jurisdiction,
        FaceRecognition,
        UnknownFaceDays,
        TlsTrust,
        Multicast,
        NetworkScan,
        NetworkScanRange,
        RetentionStrategy,
        RetentionHighQualityShare,
        RetentionMaxDays,
        RetentionCapRegularHq,
        RetentionCapRegularLq,
        RetentionCapEventHq,
        RetentionCapEventLq,
        RetentionEventMode,
        RetentionEventHqDays,
        RetentionEventLqDays,
        RetentionEventSpacePercent,
        RetentionEventQuality,
        RetentionEventQualityOwn,
        RetentionEventHqShare,
        RetentionCameraSharing,
        RetentionQualitySplit,
        SeamlessTiles,
        LiveQuality,
        LiveLabels,
        DimWhenCatchingUp,
        ThumbnailsFollowPlayback,
        LiveFit,
        PtzEnabled,
        PtzReturnHomeAfter,
        PtzSwapAxes,
        PtzInvertPan,
        PtzInvertTilt,
        PtzPad,
        PtzButtonSpeed,
        PtzMoveMode,
        PtzViewPanShare,
        PtzViewTiltShare,
        Timestamps,
        HealthStreamDownAfter,
        HealthFlapCount,
        HealthFlapWindow,
        HealthLostMinutesPerHour,
        HealthGroupCount,
        HealthGroupWindow,
        HealthMergeWithin,
        PublicUrl,
        LogsAuditDays,
        LogsEventDays,
        SessionIdleLimit,
        SessionLongest,
        ClockSync,
        ClockNtpServer,
        TimeZone,
        TimeClockFormat,
        TimeDateFormat,
        DetectionEnabled,
        DetectionWake,
        MotionSensitivity,
        MotionEventSensitivity,
        DetectionRateFps,
        DetectionLabels,
        DetectionMinScore,
        DetectionMinBoxHeight,
        MotionLookbackSeconds,
        PtzAwayAlerts,
        DetectionRecheckSkipped,
        HardwareDecode,
        DetectionModel,
        NotificationBreakTime,
        Plates,
        PlateMinConfidence,
        PlateMinHeight,
        PlateFormats,
        PlateOwnFormats,
        Tier2HourlySeconds,
        OvernightFrom,
        OvernightTo,
        OvernightSeconds,
        EventLeadIn,
        ReplayMaxSeconds,
        ReplayPrerollSeconds,
        ReplayLiveImpactPercent,
        FaceMatchThreshold,
        FaceMinSize,
        FaceMiddleTier,
        FaceEmbeddingDays,
        FaceListCooldown,
        FaceHighMargin,
        DetectionKeepWeak,
        DetectionWeakFloor,
        DetectionWeakDays,
        AutotrackEnabled,
        AutotrackMoveMode,
        AutotrackAim,
        AutotrackDeadZone,
        AutotrackLostAfter,
        AutotrackCooldown,
        AutotrackMaxDuration,
        AutotrackReturnPreset,
        AutotrackZoom,
        AutotrackPreferPeople,
        AutotrackFollowEverything,
        SmartSearch,
        SmartSearchSceneInterval,
        SmartSearchSceneEventGap,
        SmartSearchSceneChange,
        SmartSearchMinConfidence,
        SmartSearchVectorDays,
        SmartSearchModel,
        UpdatesCheck,
        UpdatesChannel,
        UpdatesCheckInterval,
        UpdatesAuto,
        UpdatesWindow,
        UpdatesMinAgeDays,
    ];
}

/// <summary>
/// The family of settings that say whether a camera's events of one source and kind are recorded at all:
/// <c>events.record.&lt;source&gt;.&lt;kind&gt;</c>, on or off, on the global layer and on a camera (after a spider web
/// set off motion on one camera). One path per source and kind, so that each kind has its own value, its own provenance and its own
/// reset, and the two camera sources are never one setting. A kind no layer sets is recorded. Off means the server makes no
/// event of it: no row in the log, no mark on the timeline and no notification; the camera and its video recording are left as they are.
/// <para>
/// The source never holds a dot, so the path splits at the first dot after the prefix and the rest is the kind, which may hold dots and
/// slashes (<c>vendor.RuleEngine/FieldDetector</c>). A kind is what the topic map gives an event: ASCII letters, digits and
/// <c>/ _ - .</c>, of a bounded length.
/// </para>
/// <para>
/// Only a camera's alarms can be switched off. Its status reports
/// (<see cref="Events.EventClasses.Status"/>: processor load, a clock synchronisation, a restart) are diagnostics: they are always
/// recorded, so a path that names one is no setting, a layer cannot hold it, and the settings never list it.
/// </para>
/// <para>
/// Every detection is a switch, the box's own included: our motion (<c>server_motion.motion</c>) and each label of our detector (<c>server_analytics.&lt;label&gt;</c>, one
/// of <see cref="Analysis.DetectorLabels.All"/>). Off makes no event of it. Our motion still wakes the detector, which the AI host does
/// whatever the event, so motion can stop being a detection without the detector going blind. Our motion starts off everywhere
/// (<see cref="DefaultOf(string, bool)"/>).
/// </para>
/// </summary>
public static class EventRecordPaths
{
    /// <summary>The start of every path of the family.</summary>
    public const string Prefix = "events.record.";

    /// <summary>The longest kind a path may name: the topic map's 80 characters and its <c>vendor.</c>, with room to spare.</summary>
    public const int MaxKindLength = 100;

    /// <summary>
    /// The sources whose kinds can be switched off: the camera's own two and our two (<see cref="Analysis.AnalysisSources"/>). Not
    /// <see cref="Events.CameraEventSources.All"/>, which the camera's event loop owns.
    /// </summary>
    public static IReadOnlyList<string> Sources { get; } =
        [.. Events.CameraEventSources.All, Analysis.AnalysisSources.ServerMotion, Analysis.AnalysisSources.ServerAnalytics];

    /// <summary>
    /// The kinds of <c>server_analytics</c> that the modules' reads make (1f D11), each a switch like a label: the kind of every built-in
    /// manifest's <c>tier2.event</c> of that source, read from the manifests this assembly embeds, so no module is named here. A plugin's
    /// come with Phase 3.
    /// </summary>
    public static IReadOnlyList<string> ModuleKinds => ModuleKindsOfManifests.Value;

    private static readonly Lazy<IReadOnlyList<string>> ModuleKindsOfManifests = new(ReadModuleKinds);

    private static IReadOnlyList<string> ReadModuleKinds()
    {
        var kinds = new SortedSet<string>(StringComparer.Ordinal);
        System.Reflection.Assembly assembly = typeof(EventRecordPaths).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("modules/", StringComparison.Ordinal)))
        {
            using Stream stream = assembly.GetManifestResourceStream(name)!;
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            if (document.RootElement.TryGetProperty("tier2", out System.Text.Json.JsonElement tier2)
                && tier2.TryGetProperty("event", out System.Text.Json.JsonElement made)
                && made.GetString() is { } sourceKind
                && sourceKind.StartsWith(Analysis.AnalysisSources.ServerAnalytics + ".", StringComparison.Ordinal))
            {
                kinds.Add(sourceKind[(Analysis.AnalysisSources.ServerAnalytics.Length + 1)..]);
            }
        }

        return [.. kinds];
    }

    /// <summary>The path of our motion, which starts off (<see cref="DefaultOf(string, bool)"/>).</summary>
    public static string ServerMotion { get; } = Prefix + Analysis.AnalysisSources.ServerMotion + "." + Events.CameraEventKinds.Motion;

    /// <summary>The path of one source and kind.</summary>
    public static string Of(string source, string kind)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        return Prefix + source + "." + kind;
    }

    /// <summary>
    /// What a path is when no layer sets it, in a scope whose <c>detection.enabled</c> is <paramref name="detectionEnabled"/>: on, except
    /// the types of <see cref="Events.DetectOffByDefault"/>, and our motion (motion detections are off until switched on;
    /// box motion still wakes the detector). <paramref name="detectionEnabled"/> is kept for callers; no default reads it now. A path that is not of the family is on (nothing switches it).
    /// </summary>
    public static bool DefaultOf(string path, bool detectionEnabled)
    {
        if (string.Equals(path, ServerMotion, StringComparison.Ordinal))
        {
            return false;
        }

        return !(TryShape(path, out string source, out string kind) && Events.DetectOffByDefault.Applies(source, kind));
    }

    /// <summary>
    /// Whether the resolved entries record this path: the entry a layer stored, or the default for the scope's <c>detection.enabled</c>
    /// (<see cref="DefaultOf(string, bool)"/>).
    /// </summary>
    public static bool Records(IReadOnlyDictionary<string, bool> entries, string path, bool detectionEnabled)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.TryGetValue(path, out bool on) ? on : DefaultOf(path, detectionEnabled);
    }

    /// <summary>Whether the resolved entries record this source and kind (<see cref="Records(IReadOnlyDictionary{string, bool}, string, bool)"/>).</summary>
    public static bool Records(IReadOnlyDictionary<string, bool> entries, string source, string kind, bool detectionEnabled) =>
        Records(entries, Of(source, kind), detectionEnabled);

    /// <summary>True for a path that starts like the family, whether or not it names a source and kind that can be set.</summary>
    public static bool IsFamily(string? path) => path is not null && path.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The source and kind a path names, when it is a path of the family with a camera source and an alarm kind of the topic map's shape,
    /// our motion, or a label of our detector or its plate reads (1f D11).
    /// </summary>
    public static bool TryParse(string? path, out string source, out string kind) =>
        TryShape(path, out source, out kind) && source switch
        {
            Analysis.AnalysisSources.ServerMotion => kind == Events.CameraEventKinds.Motion,
            Analysis.AnalysisSources.ServerAnalytics => Analysis.DetectorLabels.IsKnown(kind) || ModuleKinds.Contains(kind, StringComparer.Ordinal)
                // A retired kind's stored switch stays readable: it does nothing now, and a box that holds one must still load and save.
                || Events.RetiredEventKinds.Has(source, kind),
            _ => Events.EventClasses.Of(source, kind) == Events.EventClasses.Alarm,
        };

    /// <summary>True for a path of the family that names a source and kind that can be set.</summary>
    public static bool IsValid(string? path) => TryParse(path, out _, out _);

    /// <summary>Why a path of the family is not a setting: it names a status report, a kind our detector does not make, or no source and type.</summary>
    public static string Refusal(string path) =>
        !TryShape(path, out string source, out _)
            ? $"{path} is not a setting: after {Prefix} come an event source (onvif_profile_t, onvif_profile_m, server_motion or server_analytics), a dot and an event type."
            : source switch
            {
                Analysis.AnalysisSources.ServerMotion => $"{path} is not a setting: Bullseye's motion has one type, motion.",
                Analysis.AnalysisSources.ServerAnalytics => $"{path} is not a setting: Bullseye's detections are its labels ({Analysis.DetectorLabels.Words}) and its modules' reads ({string.Join(", ", ModuleKinds)}).",
                _ => $"{path} is a camera status report, which is always recorded: only a camera's alarms can be switched off.",
            };

    private static bool TryShape(string? path, out string source, out string kind)
    {
        source = string.Empty;
        kind = string.Empty;
        if (!IsFamily(path))
        {
            return false;
        }

        string rest = path![Prefix.Length..];
        int dot = rest.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == rest.Length - 1)
        {
            return false;
        }

        string named = rest[..dot];
        string what = rest[(dot + 1)..];
        if (!Sources.Contains(named, StringComparer.Ordinal) || !IsKind(what))
        {
            return false;
        }

        source = named;
        kind = what;
        return true;
    }

    private static bool IsKind(string kind) =>
        kind.Length is > 0 and <= MaxKindLength
        && kind.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.');
}
