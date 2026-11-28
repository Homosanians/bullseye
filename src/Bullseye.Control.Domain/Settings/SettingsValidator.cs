using System.Globalization;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// One thing wrong: the setting's path and what is wrong with it. A problem between
/// two settings also names where each of the two values came from.
/// </summary>
public sealed record SettingProblem(string Path, string Message, IReadOnlyList<SettingSource>? Sources = null);

/// <summary>A problem found in an installation: which camera it is about, or null for the global layer.</summary>
public sealed record InstallationProblem(string? CameraId, SettingProblem Problem);

/// <summary>
/// The ranges the validator enforces. Both ends are allowed values. Days, percents and
/// bytes follow the owner's retention table of 2026-10-13, which gives days no upper end.
/// </summary>
public static class SettingLimits
{
    public const int MinRetentionDays = RetentionLimits.MinDays;

    /// <summary>The most days the retention planner takes; more would be an invalid policy there.</summary>
    public const int MaxRetentionDays = RetentionLimits.MaxDays;
    public const double MinPercent = 1;
    public const double MaxPercent = 100;

    /// <summary>A set write-queue budget is at least the 64 MiB the unset default never goes below.</summary>
    public const long MinWriteQueueBudgetBytes = 64L * 1024 * 1024;

    public const int MaxJurisdictionLength = 64;

    /// <summary>The longest network a scan range is written as; <c>255.255.255.255/32</c> is 18 characters.</summary>
    public const int MaxNetworkScanRangeLength = 256;

    /// <summary>The longest time zone name, host name and public address the settings take.</summary>
    public const int MaxTimeZoneLength = 64;

    /// <summary>The most event types (<c>events.record.&lt;source&gt;.&lt;kind&gt;</c>) one layer may switch on or off.</summary>
    public const int MaxEventRecordEntries = 256;

    public const int MaxHostNameLength = 253;

    public const int MaxPublicUrlLength = 2048;

    public const int MinAuditDays = 30;

    public const int MinEventLogDays = 7;

    public const int MaxLogDays = 3650;

    /// <summary><c>sessions.idle_limit</c> and <c>sessions.longest</c>: 1 hour to 365 days.</summary>
    public static TimeSpan MinSessionLimit { get; } = TimeSpan.FromHours(1);

    public static TimeSpan MaxSessionLimit { get; } = TimeSpan.FromDays(365);

    public static bool IsSessionLimit(TimeSpan value) => value >= MinSessionLimit && value <= MaxSessionLimit;

    /// <summary>A stream counts as down after 10 seconds to an hour without video.</summary>
    public static TimeSpan MinStreamDownAfter { get; } = TimeSpan.FromSeconds(10);

    public static TimeSpan MaxStreamDownAfter { get; } = TimeSpan.FromSeconds(3600);

    /// <summary><c>health.flap_count</c>: 2 to 100 session ends.</summary>
    public const int MinFlapCount = 2;

    public const int MaxFlapCount = 100;

    /// <summary><c>health.flap_window</c>: 1 minute to an hour.</summary>
    public static TimeSpan MinFlapWindow { get; } = TimeSpan.FromSeconds(60);

    public static TimeSpan MaxFlapWindow { get; } = TimeSpan.FromSeconds(3600);

    /// <summary><c>health.lost_minutes_per_hour</c>: 1 to 59 minutes.</summary>
    public const int MinLostMinutesPerHour = 1;

    public const int MaxLostMinutesPerHour = 59;

    /// <summary><c>health.group_count</c>: 2 to 1000 cameras.</summary>
    public const int MinGroupCount = 2;

    public const int MaxGroupCount = 1000;

    /// <summary><c>health.group_window</c>: 10 seconds to 10 minutes.</summary>
    public static TimeSpan MinGroupWindow { get; } = TimeSpan.FromSeconds(10);

    public static TimeSpan MaxGroupWindow { get; } = TimeSpan.FromSeconds(600);

    /// <summary><c>health.merge_within</c>: 0 to an hour.</summary>
    public static TimeSpan MaxMergeWithin { get; } = TimeSpan.FromSeconds(3600);

    public static TimeSpan MaxRoll { get; } = TimeSpan.FromMinutes(10);

    /// <summary>The longest event lead-in: 30 seconds.</summary>
    public static TimeSpan MaxEventLeadIn { get; } = TimeSpan.FromSeconds(30);

    /// <summary><c>analysis.replay_max_seconds</c>: 10 s to 10 minutes of recording per analysis replay.</summary>
    public static TimeSpan MinReplayMax { get; } = TimeSpan.FromSeconds(10);

    public static TimeSpan MaxReplayMax { get; } = TimeSpan.FromSeconds(600);

    /// <summary><c>analysis.replay_preroll_seconds</c>: 0 to 30 s before the span.</summary>
    public static TimeSpan MaxReplayPreroll { get; } = TimeSpan.FromSeconds(30);

    /// <summary><c>analysis.replay_live_impact_percent</c>: 1 to 100 percent of live analysis's pace.</summary>
    public const int MinReplayLiveImpactPercent = 1;

    public const int MaxReplayLiveImpactPercent = 100;

    /// <summary>
    /// <c>events.hold_window</c>: 2 minutes to 24 hours. Under 2 minutes a kept event could reach the media core after
    /// its own footage was cut: the event footage set is rebuilt at most every 30 s, and retention runs every minute.
    /// </summary>
    public static TimeSpan MinHoldWindow { get; } = TimeSpan.FromMinutes(2);

    public static TimeSpan MaxHoldWindow { get; } = TimeSpan.FromHours(24);

    /// <summary>A camera event is ended by the box after five seconds to two hours open (down to seconds, for a camera whose end time cannot be trusted).</summary>
    public static TimeSpan MinEventDuration { get; } = TimeSpan.FromSeconds(5);

    public static TimeSpan MaxEventDuration { get; } = TimeSpan.FromHours(2);

    public static TimeSpan MinSegmentLength { get; } = TimeSpan.FromSeconds(2);

    public static TimeSpan MaxSegmentLength { get; } = TimeSpan.FromMinutes(10);

    /// <summary>The silence range is the media host's: 1 to 3600 seconds.</summary>
    public static TimeSpan MinSilenceTimeout { get; } = TimeSpan.FromSeconds(1);

    public static TimeSpan MaxSilenceTimeout { get; } = TimeSpan.FromSeconds(3600);

    /// <summary>The longest idle time before a PTZ camera goes home: an hour. Zero is never.</summary>
    public static TimeSpan MaxReturnHomeAfter { get; } = TimeSpan.FromSeconds(3600);

    /// <summary>The longest break between pushes about one camera: an hour. Zero is off.</summary>
    public static TimeSpan MaxNotificationBreak { get; } = TimeSpan.FromSeconds(3600);

    /// <summary>A held PTZ button moves the camera at 0.1 to 1 of its speed.</summary>
    public const double MinPtzButtonSpeed = 0.1;

    public const double MaxPtzButtonSpeed = 1;

    /// <summary>A PTZ camera's widest picture spans 0.01 to 1 of its absolute pan or tilt range (<c>ptz.view_pan_share</c>, <c>ptz.view_tilt_share</c>).</summary>
    public const double MinPtzViewShare = 0.01;

    public const double MaxPtzViewShare = 1;

    /// <summary><c>autotrack.dead_zone</c>: 0.05 to 0.4 of the picture from its middle (1k).</summary>
    public const double MinAutotrackDeadZone = 0.05;

    public const double MaxAutotrackDeadZone = 0.4;

    /// <summary><c>autotrack.lost_after</c>: 1 to 60 seconds (1k).</summary>
    public static TimeSpan MinAutotrackLostAfter { get; } = TimeSpan.FromSeconds(1);

    public static TimeSpan MaxAutotrackLostAfter { get; } = TimeSpan.FromSeconds(60);

    /// <summary><c>autotrack.cooldown</c>: 0 to 600 seconds (1k).</summary>
    public static TimeSpan MaxAutotrackCooldown { get; } = TimeSpan.FromSeconds(600);

    /// <summary><c>autotrack.max_duration</c>: 0 (no limit) to an hour (1k).</summary>
    public static TimeSpan MaxAutotrackDuration { get; } = TimeSpan.FromSeconds(3600);

    /// <summary><c>smart_search.scene_interval</c>: 0 (no interval scenes), or 60 seconds to an hour (1g).</summary>
    public static TimeSpan MinSceneInterval { get; } = TimeSpan.FromSeconds(60);

    public static TimeSpan MaxSceneInterval { get; } = TimeSpan.FromSeconds(3600);

    /// <summary><c>smart_search.scene_event_gap</c>: 0 to 600 seconds (1g).</summary>
    public static TimeSpan MaxSceneEventGap { get; } = TimeSpan.FromSeconds(600);

    /// <summary><c>smart_search.scene_change</c>: 0 (off) to 255, a mean grey difference (1g).</summary>
    public const int MaxSceneChange = 255;

    /// <summary><c>smart_search.min_confidence</c>: from the attribute floor 0.2 (nothing weaker is stored) to 0.99 (1g).</summary>
    public const double MinSmartSearchConfidence = 0.2;

    public const double MaxSmartSearchConfidence = 0.99;

    /// <summary><c>smart_search.vector_days</c>: up to ten years; 0 keeps them as long as their objects or footage (1g).</summary>
    public const int MaxSmartSearchVectorDays = 3650;

    /// <summary><c>updates.check_interval</c>: from an hour, far inside GitHub's anonymous limit, to a week.</summary>
    public static TimeSpan MinUpdatesCheckInterval { get; } = TimeSpan.FromHours(1);

    public static TimeSpan MaxUpdatesCheckInterval { get; } = TimeSpan.FromDays(7);

    /// <summary><c>detection.motion_sensitivity</c> and <c>detection.motion_event_sensitivity</c>: 1 to 100 (1d D20).</summary>
    public const int MinMotionSensitivity = 1;

    public const int MaxMotionSensitivity = 100;

    /// <summary><c>detection.rate_fps</c>: 1 to 10 frames a second, the cap of D11.</summary>
    public const int MinDetectionRateFps = 1;

    public const int MaxDetectionRateFps = 10;

    /// <summary><c>detection.min_score</c>: 0.3 to 0.85, narrowed so that the tracker's new-track threshold stays below 0.95 (D13).</summary>
    public const double MinDetectionScore = 0.3;

    public const double MaxDetectionScore = 0.85;

    /// <summary>
    /// <c>detection.weak_floor</c>: from the tracker's low threshold (0.1, D13: the detector reports nothing below it) to the least
    /// <c>detection.min_score</c>, so the floor is never above any camera's threshold.
    /// </summary>
    public const double MinWeakFloor = 0.1;

    public const double MaxWeakFloor = MinDetectionScore;

    /// <summary>The smallest object kept, in percent of the frame height: <c>detection.min_box_height</c> and a zone's own minimum (D27).</summary>
    public const double MinBoxHeightPercent = 0;

    public const double MaxBoxHeightPercent = 30;

    /// <summary><c>detection.motion_lookback_seconds</c>: 0 (off) to 3 s of frames before a server-motion wake; the AI host keeps that many at the detection rate.</summary>
    public const double MinMotionLookbackSeconds = 0;

    public const double MaxMotionLookbackSeconds = 3;

    /// <summary>The longest model name <c>detection.model</c> takes.</summary>
    public const int MaxModelNameLength = 64;

    /// <summary><c>plates.min_confidence</c>: 0.5 to 0.99; a read below it is kept and never alerts.</summary>
    public const double MinPlateConfidence = 0.5;

    public const double MaxPlateConfidence = 0.99;

    /// <summary><c>plates.min_height</c>: 8 to 200 pixels of plate height on the main stream's picture.</summary>
    public const int MinPlateHeight = 8;

    public const int MaxPlateHeight = 200;

    /// <summary>
    /// <c>plates.formats</c>: at most this many format ids, each at most this long: every format the formats file may hold
    /// (<see cref="MaxBuiltinPlateFormats"/>) and every own one (<see cref="MaxOwnPlateFormats"/>), so all of them can be listed.
    /// </summary>
    public const int MaxPlateFormats = MaxBuiltinPlateFormats + MaxOwnPlateFormats;

    /// <summary>The most formats the plates module's formats file may hold (its <c>PlateFormats.MaxBuiltin</c>, kept equal by a test).</summary>
    public const int MaxBuiltinPlateFormats = 48;

    public const int MaxPlateFormatIdLength = 32;

    /// <summary>
    /// <c>plates.own_formats</c>: at most this many own formats; a name of at most this many characters; at most this many sets of at most
    /// this many letters; a mask (its region's too) of at most this many characters, and of the two together at most the reader's slots of
    /// positions (fpo-cct-xs-v2 reads 10), at most this many of them optional (each doubles the templates tried). The plates module's
    /// <c>PlateMask</c> holds the same.
    /// </summary>
    public const int MaxOwnPlateFormats = 16;

    public const int MaxOwnPlateFormatName = 40;

    public const int MaxOwnPlateSets = 8;

    public const int MaxOwnPlateSetLetters = 64;

    public const int MaxOwnPlateMask = 24;

    public const int MaxOwnPlatePositions = 10;

    public const int MaxOwnPlateOptional = 4;

    /// <summary><c>analysis.tier2_hourly_seconds</c>: 0 to the hour's 3600 seconds.</summary>
    public const int MaxTier2HourlySeconds = 3600;

    /// <summary><c>analysis.overnight_seconds</c>: 0 to a day's 86400 seconds.</summary>
    public const int MaxOvernightSeconds = 86_400;

    /// <summary><c>faces.match_threshold</c>: 0.2 to 0.99 of similarity to an enrolled person's closest sample.</summary>
    public const double MinFaceMatchThreshold = 0.2;

    public const double MaxFaceMatchThreshold = 0.99;

    /// <summary><c>faces.min_size</c>: 16 to 400 pixels of face height on the main stream's picture.</summary>
    public const int MinFaceSize = 16;

    public const int MaxFaceSize = 400;

    /// <summary><c>analysis.face_embedding_days</c>: up to ten years; 0 keeps them as long as their objects.</summary>
    public const int MaxFaceEmbeddingDays = 3650;

    /// <summary><c>faces.list_cooldown</c>: up to a day, the longest an alert rule's own cooldown may be.</summary>
    public static TimeSpan MaxFaceListCooldown => Alerts.AlertRuleRules.MaxCooldown;

    /// <summary><c>faces.high_margin</c>: 0.01 to 0.3 above the match threshold.</summary>
    public const double MinFaceHighMargin = 0.01;

    public const double MaxFaceHighMargin = 0.3;
}

/// <summary>
/// Checks settings before they are saved. Returns every problem at once and never
/// throws, whatever it is given: the input is whatever a client sent.
/// </summary>
public static class SettingsValidator
{
    /// <summary>Checks one layer on its own: levels, ranges and shapes.</summary>
    /// <param name="layer">The settings to check.</param>
    /// <param name="level">Which layer they would be saved to: global, camera or mode.</param>
    public static IReadOnlyList<SettingProblem> Validate(
        SettingsLayer? layer,
        SettingLayer level)
    {
        if (layer is null)
        {
            return [new SettingProblem(string.Empty, "No settings were given.")];
        }

        if (level is not (SettingLayer.Global or SettingLayer.Camera or SettingLayer.Mode))
        {
            return [new SettingProblem(string.Empty, "Settings are saved to the global, camera or mode level only.")];
        }

        var check = new Check(level);

        check.Level(SettingCatalog.Mode, layer.Mode is not null);
        check.Defined(SettingPaths.Mode, layer.Mode);

        check.Level(SettingCatalog.Streams, layer.Streams is not null);
        check.Defined(SettingPaths.Streams, layer.Streams);

        check.Level(SettingCatalog.Audio, layer.Audio is not null);
        check.Level(SettingCatalog.PreferVideoCodecs, layer.PreferVideoCodecs is not null);
        check.Codecs(SettingPaths.PreferVideoCodecs, layer.PreferVideoCodecs, WantedCodecs.Video, WantedCodecs.VideoWords);
        check.Level(SettingCatalog.PreferAudioCodecs, layer.PreferAudioCodecs is not null);
        check.Codecs(SettingPaths.PreferAudioCodecs, layer.PreferAudioCodecs, WantedCodecs.Audio, WantedCodecs.AudioWords);
        check.Level(SettingCatalog.TalkVolume, layer.TalkVolume is not null);
        check.Percent(SettingPaths.TalkVolume, layer.TalkVolume);
        check.Level(SettingCatalog.AudioRetentionDays, layer.AudioRetentionDays is not null);
        check.Days(SettingPaths.AudioRetentionDays, layer.AudioRetentionDays?.Value);

        check.Level(SettingCatalog.SegmentLength, layer.SegmentLength is not null);
        check.Range(SettingPaths.SegmentLength, layer.SegmentLength, SettingLimits.MinSegmentLength, SettingLimits.MaxSegmentLength);

        check.Level(SettingCatalog.PreRoll, layer.PreRoll is not null);
        check.Range(SettingPaths.PreRoll, layer.PreRoll, TimeSpan.Zero, SettingLimits.MaxRoll);

        check.Level(SettingCatalog.PostRoll, layer.PostRoll is not null);
        check.Range(SettingPaths.PostRoll, layer.PostRoll, TimeSpan.Zero, SettingLimits.MaxRoll);


        check.Level(SettingCatalog.HoldWindow, layer.HoldWindow is not null);
        check.Range(SettingPaths.HoldWindow, layer.HoldWindow, SettingLimits.MinHoldWindow, SettingLimits.MaxHoldWindow);

        check.Level(SettingCatalog.MaxEventDuration, layer.MaxEventDuration is not null);
        check.Range(SettingPaths.MaxEventDuration, layer.MaxEventDuration, SettingLimits.MinEventDuration, SettingLimits.MaxEventDuration);

        check.Level(SettingCatalog.RetentionTotalDays, layer.RetentionTotalDays is not null);
        check.Days(SettingPaths.RetentionTotalDays, layer.RetentionTotalDays);

        check.Level(SettingCatalog.RetentionTiered, layer.RetentionTiered is not null);

        check.Level(SettingCatalog.RetentionHighQualityDays, layer.RetentionHighQualityDays is not null);
        check.Days(SettingPaths.RetentionHighQualityDays, layer.RetentionHighQualityDays);

        check.Level(SettingCatalog.SpaceLimitPercent, layer.SpaceLimitPercent is not null);
        check.Percent(SettingPaths.SpaceLimitPercent, layer.SpaceLimitPercent);

        check.Level(SettingCatalog.SpaceLimitBytes, layer.SpaceLimitBytes is not null);
        check.AtLeast(SettingPaths.SpaceLimitBytes, layer.SpaceLimitBytes?.Value, 1, "byte");

        check.Level(SettingCatalog.WriteQueueBudgetBytes, layer.WriteQueueBudgetBytes is not null);
        check.AtLeast(SettingPaths.WriteQueueBudgetBytes, layer.WriteQueueBudgetBytes?.Value, SettingLimits.MinWriteQueueBudgetBytes, "bytes (64 MiB)");

        check.Level(SettingCatalog.SlowDiskPriority, layer.SlowDiskPriority is not null);
        check.Defined(SettingPaths.SlowDiskPriority, layer.SlowDiskPriority);

        check.Level(SettingCatalog.LockedShareWarningPercent, layer.LockedShareWarningPercent is not null);
        check.Percent(SettingPaths.LockedShareWarningPercent, layer.LockedShareWarningPercent);

        check.Level(SettingCatalog.Jurisdiction, layer.Jurisdiction is not null);
        check.Jurisdiction(layer.Jurisdiction);

        check.Level(SettingCatalog.FaceRecognition, layer.FaceRecognition is not null);

        check.Level(SettingCatalog.UnknownFaceDays, layer.UnknownFaceRetention is not null);
        check.UnknownFaces(layer.UnknownFaceRetention);

        check.Level(SettingCatalog.MainSilenceTimeout, layer.MainSilenceTimeout is not null);
        check.Range(SettingPaths.MainSilenceTimeout, layer.MainSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.SubSilenceTimeout, layer.SubSilenceTimeout is not null);
        check.Range(SettingPaths.SubSilenceTimeout, layer.SubSilenceTimeout, SettingLimits.MinSilenceTimeout, SettingLimits.MaxSilenceTimeout);

        check.Level(SettingCatalog.LogRules, layer.LogRules is not null);
        check.LogRules(layer.LogRules);

        check.Level(SettingCatalog.TlsTrust, layer.TlsTrust is not null);
        check.Defined(SettingPaths.TlsTrust, layer.TlsTrust);

        check.Level(SettingCatalog.Multicast, layer.Multicast is not null);
        check.Level(SettingCatalog.NetworkScan, layer.NetworkScan is not null);

        check.Level(SettingCatalog.NetworkScanRange, layer.NetworkScanRange is not null);
        check.NetworkScanRange(layer.NetworkScanRange);

        check.Level(SettingCatalog.RetentionStrategy, layer.RetentionStrategy is not null);
        check.Defined(SettingPaths.RetentionStrategy, layer.RetentionStrategy);

        check.Level(SettingCatalog.RetentionHighQualityShare, layer.RetentionHighQualityShare is not null);
        check.Share(layer.RetentionHighQualityShare);

        check.Level(SettingCatalog.RetentionMaxDays, layer.RetentionMaxDays is not null);
        check.MaxDays(layer.RetentionMaxDays?.Value);

        check.Level(SettingCatalog.RetentionCapRegularHq, layer.RetentionCapRegularHq is not null);
        check.CapHours(SettingPaths.RetentionCapRegularHq, layer.RetentionCapRegularHq?.Value);

        check.Level(SettingCatalog.RetentionCapRegularLq, layer.RetentionCapRegularLq is not null);
        check.CapHours(SettingPaths.RetentionCapRegularLq, layer.RetentionCapRegularLq?.Value);

        check.Level(SettingCatalog.RetentionCapEventHq, layer.RetentionCapEventHq is not null);
        check.CapHours(SettingPaths.RetentionCapEventHq, layer.RetentionCapEventHq?.Value);

        check.Level(SettingCatalog.RetentionCapEventLq, layer.RetentionCapEventLq is not null);
        check.CapHours(SettingPaths.RetentionCapEventLq, layer.RetentionCapEventLq?.Value);

        check.Level(SettingCatalog.RetentionEventMode, layer.RetentionEventMode is not null);
        check.Defined(SettingPaths.RetentionEventMode, layer.RetentionEventMode);

        check.Level(SettingCatalog.RetentionEventHqDays, layer.RetentionEventHqDays is not null);
        check.EventDays(SettingPaths.RetentionEventHqDays, layer.RetentionEventHqDays);

        check.Level(SettingCatalog.RetentionEventLqDays, layer.RetentionEventLqDays is not null);
        check.EventDays(SettingPaths.RetentionEventLqDays, layer.RetentionEventLqDays);

        check.Level(SettingCatalog.RetentionEventSpacePercent, layer.RetentionEventSpacePercent is not null);
        check.EventSpacePercent(layer.RetentionEventSpacePercent);

        check.Level(SettingCatalog.RetentionEventQuality, layer.RetentionEventQuality is not null);
        check.Defined(SettingPaths.RetentionEventQuality, layer.RetentionEventQuality);

        check.Level(SettingCatalog.RetentionEventQualityOwn, layer.RetentionEventQualityOwn is not null);

        check.Level(SettingCatalog.RetentionEventHqShare, layer.RetentionEventHqShare is not null);
        check.EventHqShare(layer.RetentionEventHqShare);

        check.Level(SettingCatalog.RetentionCameraSharing, layer.RetentionCameraSharing is not null);
        check.Defined(SettingPaths.RetentionCameraSharing, layer.RetentionCameraSharing);

        check.Level(SettingCatalog.RetentionQualitySplit, layer.RetentionQualitySplit is not null);
        check.Defined(SettingPaths.RetentionQualitySplit, layer.RetentionQualitySplit);
        check.Level(SettingCatalog.SeamlessTiles, layer.SeamlessTiles is not null);

        check.Level(SettingCatalog.LiveQuality, layer.LiveQuality is not null);
        check.Defined(SettingPaths.LiveQuality, layer.LiveQuality);
        check.Level(SettingCatalog.PtzEnabled, layer.PtzEnabled is not null);
        check.Level(SettingCatalog.PtzReturnHomeAfter, layer.PtzReturnHomeAfter is not null);
        check.Range(SettingPaths.PtzReturnHomeAfter, layer.PtzReturnHomeAfter, TimeSpan.Zero, SettingLimits.MaxReturnHomeAfter);
        check.Level(SettingCatalog.PtzSwapAxes, layer.PtzSwapAxes is not null);
        check.Level(SettingCatalog.PtzInvertPan, layer.PtzInvertPan is not null);
        check.Level(SettingCatalog.PtzInvertTilt, layer.PtzInvertTilt is not null);
        check.Level(SettingCatalog.PtzPad, layer.PtzPad is not null);
        check.Defined(SettingPaths.PtzPad, layer.PtzPad);
        check.Level(SettingCatalog.PtzButtonSpeed, layer.PtzButtonSpeed is not null);
        check.ButtonSpeed(layer.PtzButtonSpeed);
        check.Level(SettingCatalog.PtzMoveMode, layer.PtzMoveMode is not null);
        check.Defined(SettingPaths.PtzMoveMode, layer.PtzMoveMode);
        check.Level(SettingCatalog.PtzViewPanShare, layer.PtzViewPanShare is not null);
        check.ViewShare(SettingPaths.PtzViewPanShare, layer.PtzViewPanShare);
        check.Level(SettingCatalog.PtzViewTiltShare, layer.PtzViewTiltShare is not null);
        check.ViewShare(SettingPaths.PtzViewTiltShare, layer.PtzViewTiltShare);

        check.Level(SettingCatalog.AutotrackEnabled, layer.AutotrackEnabled is not null);
        check.Level(SettingCatalog.AutotrackMoveMode, layer.AutotrackMoveMode is not null);
        check.Defined(SettingPaths.AutotrackMoveMode, layer.AutotrackMoveMode);
        check.Level(SettingCatalog.AutotrackAim, layer.AutotrackAim is not null);
        check.Defined(SettingPaths.AutotrackAim, layer.AutotrackAim);
        check.Level(SettingCatalog.AutotrackDeadZone, layer.AutotrackDeadZone is not null);
        check.Number(SettingPaths.AutotrackDeadZone, layer.AutotrackDeadZone, SettingLimits.MinAutotrackDeadZone, SettingLimits.MaxAutotrackDeadZone, " of the picture");
        check.Level(SettingCatalog.AutotrackLostAfter, layer.AutotrackLostAfter is not null);
        check.Range(SettingPaths.AutotrackLostAfter, layer.AutotrackLostAfter, SettingLimits.MinAutotrackLostAfter, SettingLimits.MaxAutotrackLostAfter);
        check.Level(SettingCatalog.AutotrackCooldown, layer.AutotrackCooldown is not null);
        check.Range(SettingPaths.AutotrackCooldown, layer.AutotrackCooldown, TimeSpan.Zero, SettingLimits.MaxAutotrackCooldown);
        check.Level(SettingCatalog.AutotrackMaxDuration, layer.AutotrackMaxDuration is not null);
        check.Range(SettingPaths.AutotrackMaxDuration, layer.AutotrackMaxDuration, TimeSpan.Zero, SettingLimits.MaxAutotrackDuration);
        check.Level(SettingCatalog.AutotrackReturnPreset, layer.AutotrackReturnPreset is not null);
        check.PresetKey(SettingPaths.AutotrackReturnPreset, layer.AutotrackReturnPreset);
        check.Level(SettingCatalog.AutotrackZoom, layer.AutotrackZoom is not null);
        check.Level(SettingCatalog.AutotrackPreferPeople, layer.AutotrackPreferPeople is not null);
        check.Level(SettingCatalog.AutotrackFollowEverything, layer.AutotrackFollowEverything is not null);
        check.Level(SettingCatalog.SmartSearch, layer.SmartSearch is not null);
        check.Level(SettingCatalog.SmartSearchSceneInterval, layer.SmartSearchSceneInterval is not null);
        if (layer.SmartSearchSceneInterval != TimeSpan.Zero)
        {
            check.Range(SettingPaths.SmartSearchSceneInterval, layer.SmartSearchSceneInterval, SettingLimits.MinSceneInterval, SettingLimits.MaxSceneInterval);
        }

        check.Level(SettingCatalog.SmartSearchSceneEventGap, layer.SmartSearchSceneEventGap is not null);
        check.Range(SettingPaths.SmartSearchSceneEventGap, layer.SmartSearchSceneEventGap, TimeSpan.Zero, SettingLimits.MaxSceneEventGap);
        check.Level(SettingCatalog.SmartSearchSceneChange, layer.SmartSearchSceneChange is not null);
        check.Whole(SettingPaths.SmartSearchSceneChange, layer.SmartSearchSceneChange, 0, SettingLimits.MaxSceneChange, string.Empty);
        check.Level(SettingCatalog.SmartSearchMinConfidence, layer.SmartSearchMinConfidence is not null);
        check.Number(SettingPaths.SmartSearchMinConfidence, layer.SmartSearchMinConfidence, SettingLimits.MinSmartSearchConfidence, SettingLimits.MaxSmartSearchConfidence, string.Empty);
        check.Level(SettingCatalog.SmartSearchVectorDays, layer.SmartSearchVectorDays is not null);
        check.Whole(SettingPaths.SmartSearchVectorDays, layer.SmartSearchVectorDays, 0, SettingLimits.MaxSmartSearchVectorDays, " days");
        check.Level(SettingCatalog.SmartSearchModel, layer.SmartSearchModel is not null);
        check.ChosenModelName(SettingPaths.SmartSearchModel, layer.SmartSearchModel);
        check.Level(SettingCatalog.UpdatesCheck, layer.UpdatesCheck is not null);
        check.Level(SettingCatalog.UpdatesChannel, layer.UpdatesChannel is not null);
        check.Defined(SettingPaths.UpdatesChannel, layer.UpdatesChannel);
        check.Level(SettingCatalog.UpdatesCheckInterval, layer.UpdatesCheckInterval is not null);
        check.Range(SettingPaths.UpdatesCheckInterval, layer.UpdatesCheckInterval, SettingLimits.MinUpdatesCheckInterval, SettingLimits.MaxUpdatesCheckInterval);
        check.Level(SettingCatalog.UpdatesAuto, layer.UpdatesAuto is not null);
        check.Level(SettingCatalog.UpdatesWindow, layer.UpdatesWindow is not null);
        check.TimeOfDay(SettingPaths.UpdatesWindow, layer.UpdatesWindow);
        check.Level(SettingCatalog.UpdatesMinAgeDays, layer.UpdatesMinAgeDays is not null);
        check.Whole(SettingPaths.UpdatesMinAgeDays, layer.UpdatesMinAgeDays, 0, 30, "days");
        check.Defined(SettingPaths.UpdatesAuto, layer.UpdatesAuto);

        check.Level(SettingCatalog.LiveLabels, layer.LiveLabels is not null);
        check.Defined(SettingPaths.LiveLabels, layer.LiveLabels);
        check.Level(SettingCatalog.DimWhenCatchingUp, layer.DimWhenCatchingUp is not null);
        check.Level(SettingCatalog.ThumbnailsFollowPlayback, layer.ThumbnailsFollowPlayback is not null);
        check.Level(SettingCatalog.LiveFit, layer.LiveFit is not null);
        check.Defined(SettingPaths.LiveFit, layer.LiveFit);
        check.Level(SettingCatalog.Timestamps, layer.Timestamps is not null);
        check.Defined(SettingPaths.Timestamps, layer.Timestamps);

        check.Level(SettingCatalog.HealthStreamDownAfter, layer.StreamDownAfter is not null);
        check.Range(SettingPaths.HealthStreamDownAfter, layer.StreamDownAfter, SettingLimits.MinStreamDownAfter, SettingLimits.MaxStreamDownAfter);
        check.Level(SettingCatalog.HealthFlapCount, layer.FlapCount is not null);
        check.Whole(SettingPaths.HealthFlapCount, layer.FlapCount, SettingLimits.MinFlapCount, SettingLimits.MaxFlapCount, string.Empty);
        check.Level(SettingCatalog.HealthFlapWindow, layer.FlapWindow is not null);
        check.Range(SettingPaths.HealthFlapWindow, layer.FlapWindow, SettingLimits.MinFlapWindow, SettingLimits.MaxFlapWindow);
        check.Level(SettingCatalog.HealthLostMinutesPerHour, layer.LostMinutesPerHour is not null);
        check.Whole(SettingPaths.HealthLostMinutesPerHour, layer.LostMinutesPerHour, SettingLimits.MinLostMinutesPerHour, SettingLimits.MaxLostMinutesPerHour, " minutes");
        check.Level(SettingCatalog.HealthGroupCount, layer.GroupCount is not null);
        check.Whole(SettingPaths.HealthGroupCount, layer.GroupCount, SettingLimits.MinGroupCount, SettingLimits.MaxGroupCount, string.Empty);
        check.Level(SettingCatalog.HealthGroupWindow, layer.GroupWindow is not null);
        check.Range(SettingPaths.HealthGroupWindow, layer.GroupWindow, SettingLimits.MinGroupWindow, SettingLimits.MaxGroupWindow);
        check.Level(SettingCatalog.HealthMergeWithin, layer.MergeWithin is not null);
        check.Range(SettingPaths.HealthMergeWithin, layer.MergeWithin, TimeSpan.Zero, SettingLimits.MaxMergeWithin);

        check.Level(SettingCatalog.PublicUrl, layer.PublicUrl is not null);
        check.PublicUrl(layer.PublicUrl);

        check.Level(SettingCatalog.LogsAuditDays, layer.LogsAuditDays is not null);
        check.LogDays(SettingPaths.LogsAuditDays, layer.LogsAuditDays, SettingLimits.MinAuditDays);

        check.Level(SettingCatalog.LogsEventDays, layer.LogsEventDays is not null);
        check.LogDays(SettingPaths.LogsEventDays, layer.LogsEventDays, SettingLimits.MinEventLogDays);

        check.Level(SettingCatalog.SessionIdleLimit, layer.SessionIdleLimit is not null);
        check.SessionLimit(SettingPaths.SessionIdleLimit, layer.SessionIdleLimit);
        check.Level(SettingCatalog.SessionLongest, layer.SessionLongest is not null);
        check.SessionLimit(SettingPaths.SessionLongest, layer.SessionLongest);

        // A session cannot last longer than the longest session, so the time of inactivity is at most it: this layer's or the built-in one.
        // Said under each of the two the layer holds (the saved one and the edited one may be either), and only of values in range.
        TimeSpan idleLimit = layer.SessionIdleLimit ?? BuiltInDefaults.Settings.SessionIdleLimit;
        TimeSpan longest = layer.SessionLongest ?? BuiltInDefaults.Settings.SessionLongest;
        if (idleLimit > longest && SettingLimits.IsSessionLimit(idleLimit) && SettingLimits.IsSessionLimit(longest))
        {
            if (layer.SessionIdleLimit is not null)
            {
                check.Problems.Add(new SettingProblem(SettingPaths.SessionIdleLimit, "Must be at most the longest session (sessions.longest)."));
            }

            if (layer.SessionLongest is not null)
            {
                check.Problems.Add(new SettingProblem(SettingPaths.SessionLongest, "Must be at least the time of inactivity (sessions.idle_limit)."));
            }
        }

        check.Level(SettingCatalog.ClockSync, layer.ClockSync is not null);
        check.Defined(SettingPaths.ClockSync, layer.ClockSync);

        check.Level(SettingCatalog.ClockNtpServer, layer.ClockNtpServer is not null);
        check.NtpServer(layer.ClockNtpServer);

        check.Level(SettingCatalog.TimeZone, layer.TimeZone is not null);
        check.TimeZone(layer.TimeZone);

        check.Level(SettingCatalog.TimeClockFormat, layer.TimeClockFormat is not null);
        check.Defined(SettingPaths.TimeClockFormat, layer.TimeClockFormat);

        check.Level(SettingCatalog.TimeDateFormat, layer.TimeDateFormat is not null);
        check.Defined(SettingPaths.TimeDateFormat, layer.TimeDateFormat);

        check.Level(SettingCatalog.DetectionEnabled, layer.DetectionEnabled is not null);
        check.Level(SettingCatalog.DetectionWake, layer.DetectionWake is not null);
        check.Wake(layer.DetectionWake);
        check.Level(SettingCatalog.MotionSensitivity, layer.MotionSensitivity is not null);
        check.Whole(SettingPaths.MotionSensitivity, layer.MotionSensitivity, SettingLimits.MinMotionSensitivity, SettingLimits.MaxMotionSensitivity, string.Empty);
        check.Level(SettingCatalog.MotionEventSensitivity, layer.MotionEventSensitivity is not null);
        check.Whole(SettingPaths.MotionEventSensitivity, layer.MotionEventSensitivity, SettingLimits.MinMotionSensitivity, SettingLimits.MaxMotionSensitivity, string.Empty);
        check.Level(SettingCatalog.DetectionRateFps, layer.DetectionRateFps is not null);
        check.Whole(SettingPaths.DetectionRateFps, layer.DetectionRateFps, SettingLimits.MinDetectionRateFps, SettingLimits.MaxDetectionRateFps, " frames a second");
        check.Level(SettingCatalog.DetectionLabels, layer.DetectionLabels is not null);
        check.Labels(layer.DetectionLabels);
        check.Level(SettingCatalog.DetectionMinScore, layer.DetectionMinScore is not null);
        check.Number(SettingPaths.DetectionMinScore, layer.DetectionMinScore, SettingLimits.MinDetectionScore, SettingLimits.MaxDetectionScore, string.Empty);
        check.Level(SettingCatalog.DetectionMinBoxHeight, layer.DetectionMinBoxHeight is not null);
        check.Number(SettingPaths.DetectionMinBoxHeight, layer.DetectionMinBoxHeight, SettingLimits.MinBoxHeightPercent, SettingLimits.MaxBoxHeightPercent, " percent of the picture's height");
        check.Level(SettingCatalog.MotionLookbackSeconds, layer.MotionLookbackSeconds is not null);
        check.Number(SettingPaths.MotionLookbackSeconds, layer.MotionLookbackSeconds, SettingLimits.MinMotionLookbackSeconds, SettingLimits.MaxMotionLookbackSeconds, " seconds");
        check.Level(SettingCatalog.PtzAwayAlerts, layer.PtzAwayAlerts is not null);
        check.Level(SettingCatalog.DetectionRecheckSkipped, layer.DetectionRecheckSkipped is not null);
        check.Level(SettingCatalog.HardwareDecode, layer.HardwareDecode is not null);
        check.Defined(SettingPaths.HardwareDecode, layer.HardwareDecode);
        check.Level(SettingCatalog.DetectionModel, layer.DetectionModel is not null);
        check.ModelName(layer.DetectionModel);
        check.Level(SettingCatalog.NotificationBreakTime, layer.NotificationBreakTime is not null);
        check.Range(SettingPaths.NotificationBreakTime, layer.NotificationBreakTime, TimeSpan.Zero, SettingLimits.MaxNotificationBreak);
        check.Level(SettingCatalog.Plates, layer.Plates is not null);
        check.Level(SettingCatalog.PlateMinConfidence, layer.PlateMinConfidence is not null);
        check.Number(SettingPaths.PlateMinConfidence, layer.PlateMinConfidence, SettingLimits.MinPlateConfidence, SettingLimits.MaxPlateConfidence, string.Empty);
        check.Level(SettingCatalog.PlateMinHeight, layer.PlateMinHeight is not null);
        check.Whole(SettingPaths.PlateMinHeight, layer.PlateMinHeight, SettingLimits.MinPlateHeight, SettingLimits.MaxPlateHeight, " pixels");
        check.Level(SettingCatalog.PlateFormats, layer.PlateFormats is not null);
        check.FormatIds(SettingPaths.PlateFormats, layer.PlateFormats);
        check.Level(SettingCatalog.PlateOwnFormats, layer.PlateOwnFormats is not null);
        check.OwnPlateFormats(SettingPaths.PlateOwnFormats, layer.PlateOwnFormats);
        check.Level(SettingCatalog.Tier2HourlySeconds, layer.Tier2HourlySeconds is not null);
        check.Whole(SettingPaths.Tier2HourlySeconds, layer.Tier2HourlySeconds, 0, SettingLimits.MaxTier2HourlySeconds, " seconds");
        check.Level(SettingCatalog.OvernightFrom, layer.OvernightFrom is not null);
        check.TimeOfDay(SettingPaths.OvernightFrom, layer.OvernightFrom);
        check.Level(SettingCatalog.OvernightTo, layer.OvernightTo is not null);
        check.TimeOfDay(SettingPaths.OvernightTo, layer.OvernightTo);
        check.Level(SettingCatalog.OvernightSeconds, layer.OvernightSeconds is not null);
        check.Whole(SettingPaths.OvernightSeconds, layer.OvernightSeconds, 0, SettingLimits.MaxOvernightSeconds, " seconds");
        check.Level(SettingCatalog.EventLeadIn, layer.EventLeadIn is not null);
        check.Range(SettingPaths.EventLeadIn, layer.EventLeadIn, TimeSpan.Zero, SettingLimits.MaxEventLeadIn);
        check.Level(SettingCatalog.ReplayMaxSeconds, layer.ReplayMax is not null);
        check.Range(SettingPaths.ReplayMaxSeconds, layer.ReplayMax, SettingLimits.MinReplayMax, SettingLimits.MaxReplayMax);
        check.Level(SettingCatalog.ReplayPrerollSeconds, layer.ReplayPreroll is not null);
        check.Range(SettingPaths.ReplayPrerollSeconds, layer.ReplayPreroll, TimeSpan.Zero, SettingLimits.MaxReplayPreroll);
        check.Level(SettingCatalog.ReplayLiveImpactPercent, layer.ReplayLiveImpactPercent is not null);
        check.Whole(SettingPaths.ReplayLiveImpactPercent, layer.ReplayLiveImpactPercent, SettingLimits.MinReplayLiveImpactPercent, SettingLimits.MaxReplayLiveImpactPercent, " percent");
        check.Level(SettingCatalog.FaceMatchThreshold, layer.FaceMatchThreshold is not null);
        check.Number(SettingPaths.FaceMatchThreshold, layer.FaceMatchThreshold, SettingLimits.MinFaceMatchThreshold, SettingLimits.MaxFaceMatchThreshold, string.Empty);
        check.Level(SettingCatalog.FaceMinSize, layer.FaceMinSize is not null);
        check.Whole(SettingPaths.FaceMinSize, layer.FaceMinSize, SettingLimits.MinFaceSize, SettingLimits.MaxFaceSize, " pixels");
        check.Level(SettingCatalog.FaceMiddleTier, layer.FaceMiddleTier is not null);
        check.Defined(SettingPaths.FaceMiddleTier, layer.FaceMiddleTier);
        check.Level(SettingCatalog.FaceEmbeddingDays, layer.FaceEmbeddingDays is not null);
        check.Whole(SettingPaths.FaceEmbeddingDays, layer.FaceEmbeddingDays, 0, SettingLimits.MaxFaceEmbeddingDays, " days");
        check.Level(SettingCatalog.FaceListCooldown, layer.FaceListCooldown is not null);
        check.Range(SettingPaths.FaceListCooldown, layer.FaceListCooldown, TimeSpan.Zero, SettingLimits.MaxFaceListCooldown);
        check.Level(SettingCatalog.FaceHighMargin, layer.FaceHighMargin is not null);
        check.Number(SettingPaths.FaceHighMargin, layer.FaceHighMargin, SettingLimits.MinFaceHighMargin, SettingLimits.MaxFaceHighMargin, string.Empty);
        check.Level(SettingCatalog.DetectionKeepWeak, layer.DetectionKeepWeak is not null);
        check.Level(SettingCatalog.DetectionWeakFloor, layer.DetectionWeakFloor is not null);
        check.Number(SettingPaths.DetectionWeakFloor, layer.DetectionWeakFloor, SettingLimits.MinWeakFloor, SettingLimits.MaxWeakFloor, string.Empty);
        check.Level(SettingCatalog.DetectionWeakDays, layer.DetectionWeakDays is not null);
        check.LogDays(SettingPaths.DetectionWeakDays, layer.DetectionWeakDays, 1);

        // Weak detections never outlive the event log: at most logs.event_days, this layer's or the built-in one.
        if (layer.DetectionWeakDays is int weakDays && weakDays > (layer.LogsEventDays ?? BuiltInDefaults.Settings.LogsEventDays))
        {
            check.Problems.Add(new SettingProblem(SettingPaths.DetectionWeakDays, "Must be at most the event log's days (logs.event_days)."));
        }

        // Each kind that is switched on or off is a setting of its own, refused at a mode like any other the mode may not change. A layer
        // holds a bounded number of them: every entry is parsed with every read of the settings.
        int entries = layer.EventRecording?.Count ?? 0;
        if (entries > SettingLimits.MaxEventRecordEntries)
        {
            check.Problems.Add(new SettingProblem(
                EventRecordPaths.Prefix + "*",
                $"A layer switches at most {SettingLimits.MaxEventRecordEntries.ToString(CultureInfo.InvariantCulture)} event types on or off; this one would hold {entries.ToString(CultureInfo.InvariantCulture)}."));
        }

        foreach (string path in (layer.EventRecording ?? new Dictionary<string, bool>()).Keys.Order(StringComparer.Ordinal))
        {
            if (!EventRecordPaths.IsValid(path))
            {
                check.Problems.Add(new SettingProblem(path, EventRecordPaths.Refusal(path)));
            }
            else
            {
                check.Level(SettingCatalog.EventRecord with { Path = path }, true);
            }
        }

        return check.Problems;
    }

    /// <summary>
    /// Checks the rules that hold between settings, on the values as they resolve for
    /// one camera. Run it on the result of resolving the layers as they would be after
    /// the save, for every camera the save touches.
    /// </summary>
    /// <remarks>
    /// <c>recording.audio_retention_days</c>, when set, must not exceed the video's retention (D18): see
    /// <see cref="AudioRetention"/>. The two rules of tiering apply only while the resolved <c>retention.tiered</c>
    /// is on (owner ruling, 2026-10-13); with tiering off the high-quality days are unused and block nothing.
    /// <list type="bullet">
    /// <item><c>retention.high_quality_days</c> must not exceed <c>retention.total_days</c>.</item>
    /// <item>The camera must record both main and sub, because tiering keeps each for a
    /// different time. Reported at <c>retention.tiered</c>.</item>
    /// </list>
    /// Each problem names the layer and path both of its values came from.
    /// </remarks>
    public static IReadOnlyList<SettingProblem> ValidateResolved(ResolvedSettings? resolved)
    {
        if (resolved?.Settings is not EffectiveSettings settings)
        {
            return [new SettingProblem(string.Empty, "No settings were given.")];
        }

        var problems = new List<SettingProblem>();
        AudioRetention(resolved, settings, problems);
        RegularCaps(resolved, settings, problems);
        if (!settings.RetentionTiered)
        {
            return problems;
        }

        SettingSource tiered = SourceOf(resolved, SettingPaths.RetentionTiered);

        if (settings.RetentionHighQualityDays > settings.RetentionTotalDays)
        {
            SettingSource high = SourceOf(resolved, SettingPaths.RetentionHighQualityDays);
            SettingSource total = SourceOf(resolved, SettingPaths.RetentionTotalDays);
            // Says where the two values came from but not what they are: a message never repeats a value a client sent.
            string message = $"{high.Path} ({Describe(high.Layer)}) must not exceed {total.Path} ({Describe(total.Layer)}).";
            problems.Add(new SettingProblem(SettingPaths.RetentionHighQualityDays, message, [high, total]));
        }

        if (settings.Streams != RecordedStreams.Both)
        {
            SettingSource streams = SourceOf(resolved, SettingPaths.Streams);
            string message =
                $"{tiered.Path} is on ({Describe(tiered.Layer)}) and needs both main and sub recorded, but {streams.Path} records only one of them ({Describe(streams.Layer)}).";
            problems.Add(new SettingProblem(SettingPaths.RetentionTiered, message, [tiered, streams]));
        }

        return problems;
    }

    /// <summary>
    /// Checks a whole installation in one call, so that no caller has to remember which
    /// checks belong together: every layer on its own, and the rules between settings on
    /// the values as they resolve, for the global layer alone and for each camera.
    /// </summary>
    /// <param name="defaults">The built-in defaults the layers resolve on.</param>
    /// <param name="global">The global layer.</param>
    /// <param name="cameras">Each camera's overrides, by camera id.</param>
    /// <returns>Every problem, with the id of the camera it is about, or null for the global layer.</returns>
    /// <remarks>
    /// A problem between settings that the global layer has on its own is reported for
    /// the global layer and again for every camera that inherits it, since it is wrong
    /// for each of them. Mode layers are not part of this check: a mode can only set the
    /// recording mode and the disabled alert rules, which no rule between settings reads;
    /// check each with <see cref="Validate(SettingsLayer?, SettingLayer)"/>.
    /// </remarks>
    public static IReadOnlyList<InstallationProblem> ValidateInstallation(
        EffectiveSettings? defaults,
        SettingsLayer? global,
        IReadOnlyDictionary<string, SettingsLayer>? cameras)
    {
        if (defaults is null)
        {
            return [new InstallationProblem(null, new SettingProblem(string.Empty, "No defaults were given."))];
        }

        var problems = new List<InstallationProblem>();
        Collect(null, global, SettingLayer.Global, SettingsResolver.Resolve(defaults, global ?? SettingsLayer.Empty));

        foreach ((string cameraId, SettingsLayer? camera) in (cameras ?? new Dictionary<string, SettingsLayer>()).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            Collect(cameraId, camera, SettingLayer.Camera, SettingsResolver.Resolve(defaults, global ?? SettingsLayer.Empty, camera));
        }

        return problems;

        void Collect(string? cameraId, SettingsLayer? layer, SettingLayer level, ResolvedSettings resolved)
        {
            foreach (SettingProblem problem in Validate(layer, level).Concat(ValidateResolved(resolved)))
            {
                problems.Add(new InstallationProblem(cameraId, problem));
            }
        }
    }

    /// <summary>Checks a manual mode switch before it is stored. No selection is valid.</summary>
    /// <param name="selection">The switch.</param>
    /// <param name="knownModes">The names of the modes that exist, or null to skip that check.</param>
    public static IReadOnlyList<SettingProblem> Validate(ManualModeSelection? selection, IReadOnlyCollection<string>? knownModes = null)
    {
        if (selection is null)
        {
            return [];
        }

        var problems = new List<SettingProblem>();
        string modePath = $"{SettingPaths.ManualMode}.mode";
        if (!IsTrimmedName(selection.Mode))
        {
            problems.Add(new SettingProblem(modePath, "A mode's name must not be empty or start or end with whitespace."));
        }
        else if (knownModes is not null && !knownModes.Contains(selection.Mode, StringComparer.Ordinal))
        {
            problems.Add(new SettingProblem(modePath, $"There is no mode '{selection.Mode}'."));
        }

        if (!Enum.IsDefined(selection.Hold))
        {
            problems.Add(new SettingProblem($"{SettingPaths.ManualMode}.hold", "Not one of the ways a switch can hold."));
        }

        return problems;
    }

    /// <summary>Checks the weekly schedule of modes.</summary>
    /// <param name="schedule">The schedule; null means there is none, which is valid.</param>
    /// <param name="knownModes">The names of the modes that exist, or null to skip that check.</param>
    public static IReadOnlyList<SettingProblem> Validate(ModeSchedule? schedule, IReadOnlyCollection<string>? knownModes = null)
    {
        if (schedule is null)
        {
            return [];
        }

        if (!schedule.IsFullWeek)
        {
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"A schedule covers a full week of {ModeSchedule.HoursPerWeek} hours; this one has {schedule.Hours?.Count ?? 0}.");
            return [new SettingProblem(SettingPaths.ModeSchedule, message)];
        }

        var problems = new List<SettingProblem>();
        for (int hour = 0; hour < schedule.Hours.Count; hour++)
        {
            string? mode = schedule.Hours[hour];
            if (!IsTrimmedName(mode))
            {
                problems.Add(new SettingProblem(Indexed(SettingPaths.ModeSchedule, hour), "Every hour needs a mode."));
            }
            else if (knownModes is not null && !knownModes.Contains(mode, StringComparer.Ordinal))
            {
                problems.Add(new SettingProblem(Indexed(SettingPaths.ModeSchedule, hour), $"There is no mode '{mode}'."));
            }
        }

        return problems;
    }

    /// <summary>What <c>discovery.network_scan_range</c> must be, in words for the person who typed it.</summary>
    public const string NetworkScanRangeRule = "Give a local IPv4 network such as 192.0.2.0/24 (at most a /16), or several separated by commas, together at most 65536 addresses; or leave it empty for the server's own network.";

    private static SettingSource SourceOf(ResolvedSettings resolved, string path) =>
        resolved.Sources is not null && resolved.Sources.TryGetValue(path, out SettingSource source)
            ? source
            : new SettingSource(SettingLayer.Default, path);

    /// <summary>
    /// <c>recording.audio_retention_days</c> can only be shorter than the video's retention (D18): at most
    /// <c>retention.total_days</c> under the days strategy, and at most <c>retention.max_days</c> under the space strategy
    /// when that is set (the space strategy has no other fixed age).
    /// </summary>
    private static void AudioRetention(ResolvedSettings resolved, EffectiveSettings settings, List<SettingProblem> problems)
    {
        if (settings.AudioRetentionDays is not int audio)
        {
            return;
        }

        (string? videoPath, int? video) = settings.RetentionStrategy == RetentionStrategy.Space
            ? (SettingPaths.RetentionMaxDays, settings.RetentionMaxDays)
            : (SettingPaths.RetentionTotalDays, (int?)settings.RetentionTotalDays);
        if (video is int limit && audio > limit)
        {
            SettingSource own = SourceOf(resolved, SettingPaths.AudioRetentionDays);
            SettingSource other = SourceOf(resolved, videoPath);
            string message = $"{own.Path} ({Describe(own.Layer)}) must not exceed the video's retention, {other.Path} ({Describe(other.Layer)}).";
            problems.Add(new SettingProblem(SettingPaths.AudioRetentionDays, message, [own, other]));
        }
    }

    /// <summary>
    /// Under the days strategy, the main stream's regular footage must not be kept longer than the sub stream's once the regular caps
    /// apply: the main stream keeps <c>min(its days × 24, retention.cap_regular_hq)</c> hours and the sub stream
    /// <c>min(retention.total_days × 24, retention.cap_regular_lq)</c>. Checked only while a regular cap bounds one of the two: otherwise
    /// the comparison is the days alone, which <c>retention.high_quality_days</c>' own rule holds, and a second problem would repeat it.
    /// Checked only for a camera that records both streams: with one stream there is nothing to compare. Reported at
    /// <c>retention.cap_regular_hq</c>, naming where each stream's hours came from. Under the space strategy the space decides each
    /// stream's life, so nothing is compared.
    /// </summary>
    private static void RegularCaps(ResolvedSettings resolved, EffectiveSettings settings, List<SettingProblem> problems)
    {
        if (settings.RetentionStrategy != RetentionStrategy.Days
            || settings.Streams != RecordedStreams.Both
            || (settings.RetentionCapRegularHq is null && settings.RetentionCapRegularLq is null))
        {
            return;
        }

        string mainDaysPath = settings.RetentionTiered ? SettingPaths.RetentionHighQualityDays : SettingPaths.RetentionTotalDays;
        (long high, string highPath) = Bounded(settings.MainRetentionDays, mainDaysPath, settings.RetentionCapRegularHq, SettingPaths.RetentionCapRegularHq);
        (long low, string lowPath) = Bounded(settings.RetentionTotalDays, SettingPaths.RetentionTotalDays, settings.RetentionCapRegularLq, SettingPaths.RetentionCapRegularLq);
        if (high <= low || (highPath != SettingPaths.RetentionCapRegularHq && lowPath != SettingPaths.RetentionCapRegularLq))
        {
            return;
        }

        SettingSource highSource = SourceOf(resolved, highPath);
        SettingSource lowSource = SourceOf(resolved, lowPath);
        // Says where the two values came from but not what they are: a message never repeats a value a client sent.
        string message =
            $"High quality regular footage must not be kept longer than low quality: {highSource.Path} ({Describe(highSource.Layer)}) keeps the main stream longer than {lowSource.Path} ({Describe(lowSource.Layer)}) keeps the sub stream.";
        problems.Add(new SettingProblem(SettingPaths.RetentionCapRegularHq, message, [highSource, lowSource]));

        static (long Hours, string Path) Bounded(int days, string daysPath, int? cap, string capPath) =>
            cap is int hours && hours < days * 24L ? (hours, capPath) : (days * 24L, daysPath);
    }

    private static string Describe(SettingLayer layer) => layer switch
    {
        SettingLayer.Global => "set at the global level",
        SettingLayer.Camera => "set on the camera",
        SettingLayer.Mode => "set by the mode",
        _ => "the built-in default",
    };

    private static bool IsTrimmedName([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? name) =>
        !string.IsNullOrEmpty(name) && !char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1]);

    private sealed class Check(SettingLayer level)
    {
        public List<SettingProblem> Problems { get; } = [];

        public void Level(SettingInfo info, bool isSet)
        {
            if (isSet && !info.AllowedAt(level))
            {
                string name = level switch
                {
                    SettingLayer.Camera => "a camera",
                    SettingLayer.Mode => "a mode",
                    _ => "the global level",
                };
                Add(info.Path, $"This setting cannot be set on {name}.");
            }
        }

        public void Defined<T>(string path, T? value)
            where T : struct, Enum
        {
            if (value is T given && !Enum.IsDefined(given))
            {
                Add(path, "Not one of the allowed values.");
            }
        }

        public void Range(string path, TimeSpan? value, TimeSpan min, TimeSpan max)
        {
            if (value is TimeSpan given && (given < min || given > max))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {min.TotalSeconds} and {max.TotalSeconds} seconds."));
            }
        }

        public void AtLeast(string path, long? value, long min, string unit)
        {
            if (value is long given && given < min)
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be at least {min} {unit}."));
            }
        }

        public void Days(string path, int? value)
        {
            if (value is int given && (given < SettingLimits.MinRetentionDays || given > SettingLimits.MaxRetentionDays))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {SettingLimits.MinRetentionDays} and {SettingLimits.MaxRetentionDays} days."));
            }
        }

        /// <summary><c>retention.high_quality_share</c>: from 10 to 90 percent, as the planner takes it.</summary>
        public void Share(int? value)
        {
            if (value is int given && (given < RetentionLimits.MinHighQualityShare || given > RetentionLimits.MaxHighQualityShare))
            {
                Add(SettingPaths.RetentionHighQualityShare, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinHighQualityShare} and {RetentionLimits.MaxHighQualityShare} percent."));
            }
        }

        /// <summary><c>retention.max_days</c>: from 1 to 3650 days, as the planner takes it.</summary>
        public void MaxDays(int? value)
        {
            if (value is int given && (given < RetentionLimits.MinDays || given > RetentionLimits.MaxCapDays))
            {
                Add(SettingPaths.RetentionMaxDays, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinDays} and {RetentionLimits.MaxCapDays} days."));
            }
        }

        /// <summary>
        /// A cell cap (<c>retention.cap_regular_hq</c> and the three others): from 1 to 87600 hours, as the planner takes it. Checked
        /// whatever the strategy, since the planner reads the caps under both.
        /// </summary>
        public void CapHours(string path, int? value)
        {
            if (value is int given && (given < RetentionLimits.MinCapHours || given > RetentionLimits.MaxCapHours))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinCapHours} and {RetentionLimits.MaxCapHours} hours."));
            }
        }

        /// <summary>
        /// <c>retention.event_hq_days</c> and <c>retention.event_lq_days</c>: from 1 to 3650 days, as the planner takes them. Checked
        /// whatever the mode, so that a value stored for later is one the planner would take.
        /// </summary>
        public void EventDays(string path, int? value)
        {
            if (value is int given && (given < RetentionLimits.MinDays || given > RetentionLimits.MaxCapDays))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinDays} and {RetentionLimits.MaxCapDays} days."));
            }
        }

        /// <summary><c>retention.event_space_percent</c>: from 1 to 90 percent, as the planner takes it.</summary>
        public void EventSpacePercent(int? value)
        {
            if (value is int given && (given < RetentionLimits.MinEventSpacePercent || given > RetentionLimits.MaxEventSpacePercent))
            {
                Add(SettingPaths.RetentionEventSpacePercent, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinEventSpacePercent} and {RetentionLimits.MaxEventSpacePercent} percent."));
            }
        }

        /// <summary><c>retention.event_hq_share</c>: from 10 to 90 percent, as the planner takes it.</summary>
        public void EventHqShare(int? value)
        {
            if (value is int given && (given < RetentionLimits.MinHighQualityShare || given > RetentionLimits.MaxHighQualityShare))
            {
                Add(SettingPaths.RetentionEventHqShare, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be between {RetentionLimits.MinHighQualityShare} and {RetentionLimits.MaxHighQualityShare} percent."));
            }
        }

        /// <summary><c>ptz.button_speed</c>: 0.1 to 1.</summary>
        public void ButtonSpeed(double? value)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (value is double given && !(given >= SettingLimits.MinPtzButtonSpeed && given <= SettingLimits.MaxPtzButtonSpeed))
            {
                Add(SettingPaths.PtzButtonSpeed, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a number between {SettingLimits.MinPtzButtonSpeed} and {SettingLimits.MaxPtzButtonSpeed}."));
            }
        }

        /// <summary>A whole number from <paramref name="min"/> to <paramref name="max"/>, both allowed; <paramref name="unit"/> follows the numbers.</summary>
        /// <summary>A time of day as HH:MM, 00:00 to 23:59, two digits each.</summary>
        public void TimeOfDay(string path, string? value)
        {
            if (value is not null && !TimeOnly.TryParseExact(value, "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                Add(path, "Must be a time of day as HH:MM, 00:00 to 23:59.");
            }
        }

        public void Whole(string path, int? value, int min, int max, string unit)
        {
            if (value is int given && (given < min || given > max))
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be a whole number from {min} to {max}{unit}."));
            }
        }

        /// <summary>A number from <paramref name="min"/> to <paramref name="max"/>, both allowed; <paramref name="unit"/> follows the numbers.</summary>
        public void Number(string path, double? value, double min, double max, string unit)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (value is double given && !(given >= min && given <= max))
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be a number from {min} to {max}{unit}."));
            }
        }

        /// <summary><c>detection.labels</c>: each of person, vehicle and animal at most once. An empty list is allowed: nothing is reported.</summary>
        public void Labels(IReadOnlyList<string>? labels)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < (labels?.Count ?? 0); i++)
            {
                string? label = labels![i];
                if (!Analysis.DetectorLabels.IsKnown(label))
                {
                    Add(Indexed(SettingPaths.DetectionLabels, i), $"Must be {Analysis.DetectorLabels.Words}.");
                }
                else if (!seen.Add(label!))
                {
                    Add(Indexed(SettingPaths.DetectionLabels, i), "Each label may be listed once.");
                }
            }
        }

        /// <summary>A list of wanted codecs: each one the box knows, each at most once. An empty list is allowed: the camera is left as it is.</summary>
        public void Codecs(string path, IReadOnlyList<string>? codecs, IReadOnlyList<string> known, string words)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < (codecs?.Count ?? 0); i++)
            {
                string? codec = codecs![i];
                if (codec is null || !known.Contains(codec, StringComparer.Ordinal))
                {
                    Add(Indexed(path, i), $"Must be {words}.");
                }
                else if (!seen.Add(codec))
                {
                    Add(Indexed(path, i), "Each codec may be listed once.");
                }
            }
        }

        /// <summary>
        /// A list of plate format ids, first preferred: each one shaped as an id (a country in lower case, then its kind), each at most once,
        /// at most <see cref="SettingLimits.MaxPlateFormats"/>. Which ids exist is the plates module's data, not the core's: an id it does
        /// not know is passed over when reads are decoded. An empty list is allowed: every read is of unknown format.
        /// </summary>
        public void FormatIds(string path, IReadOnlyList<string>? ids)
        {
            if (ids is { Count: > SettingLimits.MaxPlateFormats })
            {
                Add(path, $"At most {SettingLimits.MaxPlateFormats} formats.");
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < (ids?.Count ?? 0); i++)
            {
                string? id = ids![i];
                if (id is null || id.Length > SettingLimits.MaxPlateFormatIdLength || !IsFormatId(id))
                {
                    Add(Indexed(path, i), "Must be a format id, such as ru-car.");
                }
                else if (!seen.Add(id))
                {
                    Add(Indexed(path, i), "Each format may be listed once.");
                }
            }
        }

        /// <summary>
        /// The admin's own plate formats: each with an own id (<c>own-</c>, then lower-case letters and digits) and a
        /// name, each once; a country, if any, ISO 3166-1 alpha-2; one of the scripts (<see cref="Tier2.EnrichmentText.LookAlikes"/>); its
        /// sets, each a capital letter's name and letters or digits; its mask and region in the one syntax (a set's name, <c>9</c> a
        /// digit, <c>?</c> after a position optional, space <c>-</c> <c>.</c> <c>/</c> separators), naming only its sets, with a position
        /// that must be there, within the reader's slots. A letter the reader cannot give is not refused: the format is kept, said to need a
        /// reader of its script, and never decoded with this one.
        /// </summary>
        public void OwnPlateFormats(string path, IReadOnlyList<OwnPlateFormat>? formats)
        {
            if (formats is null)
            {
                return;
            }

            if (formats.Count > SettingLimits.MaxOwnPlateFormats)
            {
                Add(path, $"At most {SettingLimits.MaxOwnPlateFormats} formats of your own.");
                return;
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < formats.Count; i++)
            {
                OwnPlateFormat format = formats[i];
                string at = Indexed(path, i);
                if (!IsOwnFormatId(format.Id) || format.Id.Length > SettingLimits.MaxPlateFormatIdLength)
                {
                    Add($"{at}.id", "Must be an own format id: own-, then lower-case letters and digits.");
                }
                else if (!ids.Add(format.Id))
                {
                    Add($"{at}.id", "Each format may be listed once.");
                }

                string name = format.Name.Trim();
                if (name.Length == 0 || name.Length > SettingLimits.MaxOwnPlateFormatName)
                {
                    Add($"{at}.name", $"Give it a name of at most {SettingLimits.MaxOwnPlateFormatName} characters.");
                }
                else if (!names.Add(name))
                {
                    Add($"{at}.name", "Another format of your own has this name.");
                }

                if (format.Country is not null && (format.Country.Length != 2 || !format.Country.All(char.IsAsciiLetterUpper)))
                {
                    Add($"{at}.country", "Must be a country code, such as DE.");
                }

                if (!Tier2.EnrichmentText.LookAlikes.ContainsKey(format.Script))
                {
                    Add($"{at}.script", $"Must be one of {string.Join(", ", Tier2.EnrichmentText.LookAlikes.Keys)}.");
                }

                var sets = new HashSet<char>();
                if (format.Sets.Count is 0 or > SettingLimits.MaxOwnPlateSets)
                {
                    Add($"{at}.sets", $"Give it 1 to {SettingLimits.MaxOwnPlateSets} sets of letters.");
                }

                for (int s = 0; s < format.Sets.Count; s++)
                {
                    OwnPlateSet set = format.Sets[s];
                    string setAt = $"{Indexed($"{at}.sets", s)}";
                    if (set.Name.Length != 1 || !char.IsAsciiLetterUpper(set.Name[0]))
                    {
                        Add($"{setAt}.name", "Must be one capital letter, A to Z, as the mask names it.");
                    }
                    else if (!sets.Add(set.Name[0]))
                    {
                        Add($"{setAt}.name", "Each set may be named once.");
                    }

                    int letters = set.Characters.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).Distinct().Count();
                    if (letters == 0 || letters > SettingLimits.MaxOwnPlateSetLetters || set.Characters.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or ',')))
                    {
                        Add($"{setAt}.characters", $"Must be 1 to {SettingLimits.MaxOwnPlateSetLetters} letters or digits, spaces and commas between them allowed.");
                    }
                }

                (int positions, int optional)? main = MaskShape($"{at}.mask", format.Mask, sets, required: true);
                (int positions, int optional)? region = format.Region is null ? (0, 0) : MaskShape($"{at}.region", format.Region, sets, required: false);
                if (main is { } m && region is { } r)
                {
                    if (m.positions + r.positions > SettingLimits.MaxOwnPlatePositions)
                    {
                        Add($"{at}.mask", $"At most {SettingLimits.MaxOwnPlatePositions} characters with the region: the reader reads no more.");
                    }
                    else if (m.optional + r.optional > SettingLimits.MaxOwnPlateOptional)
                    {
                        Add($"{at}.mask", $"At most {SettingLimits.MaxOwnPlateOptional} characters marked ? with the region.");
                    }
                }
            }
        }

        /// <summary>A mask's positions and optional ones; null, with the problem added, when it is not a mask. An empty region is none.</summary>
        private (int Positions, int Optional)? MaskShape(string path, string mask, HashSet<char> sets, bool required)
        {
            if (!required && mask.Trim().Length == 0)
            {
                return (0, 0);
            }

            if (mask.Length > SettingLimits.MaxOwnPlateMask)
            {
                Add(path, $"At most {SettingLimits.MaxOwnPlateMask} characters.");
                return null;
            }

            int positions = 0, optional = 0;
            bool afterPosition = false;
            foreach (char c in mask)
            {
                if (c == '?' && afterPosition)
                {
                    optional++;
                    afterPosition = false;
                }
                else if (c == '9' || (char.IsAsciiLetterUpper(c) && sets.Contains(c)))
                {
                    positions++;
                    afterPosition = true;
                }
                else if (c is ' ' or '-' or '.' or '/')
                {
                    afterPosition = false;
                }
                else
                {
                    Add(path, c == '?' ? "A ? must follow the letter or 9 it makes optional."
                        : char.IsAsciiLetterUpper(c) ? $"{c} names no set of this format."
                        : $"{c} is not part of a mask: use a set's letter, 9 for a digit, ? after either when it may be left out, and spaces or dashes.");
                    return null;
                }
            }

            if (positions == optional)
            {
                Add(path, "Needs a letter or digit that is always there.");
                return null;
            }

            return (positions, optional);
        }

        private static bool IsOwnFormatId(string id)
        {
            string[] parts = id.Split('-');
            return parts.Length >= 2 && parts[0] == "own" && parts.Skip(1).All(part => part.Length > 0 && part.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character)));
        }

        /// <summary>
        /// Two lower-case letters (a country), or <c>own</c> (an admin's own format), then one or more parts of lower-case letters and
        /// digits, each after a hyphen.
        /// </summary>
        private static bool IsFormatId(string id)
        {
            string[] parts = id.Split('-');
            return parts.Length >= 2 && (parts[0] == "own" || parts[0].Length == 2) && parts[0].All(char.IsAsciiLetterLower)
                && parts.Skip(1).All(part => part.Length > 0 && part.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character)));
        }

        /// <summary><c>detection.wake</c>: always alone, or a set of motion, camera_events and sound, each once, with at least one.</summary>
        public void Wake(IReadOnlyList<string>? wake)
        {
            if (wake is null)
            {
                return;
            }

            if (wake.Count == 0)
            {
                Add(SettingPaths.DetectionWake, "Must have at least one of always, motion, camera_events and sound.");
                return;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < wake.Count; i++)
            {
                if (!Analysis.DetectorWake.IsKnown(wake[i]))
                {
                    Add(Indexed(SettingPaths.DetectionWake, i), $"Must be {Analysis.DetectorWake.Words}.");
                }
                else if (!seen.Add(wake[i]))
                {
                    Add(Indexed(SettingPaths.DetectionWake, i), "Each value may be listed once.");
                }
            }

            if (seen.Contains(Analysis.DetectorWake.Always) && wake.Count > 1)
            {
                Add(SettingPaths.DetectionWake, "Always wakes the detector by itself: it cannot be listed with motion, camera_events or sound.");
            }
        }

        /// <summary>
        /// <c>detection.model</c>: the shape of a model's name only. Which models may be named is the model library's to say (1d Task 18b):
        /// the settings API refuses a name the library does not offer, and the AI host still refuses one it cannot load.
        /// </summary>
        public void ModelName(string? name)
        {
            if (name is not null
                && (name.Length is 0 or > SettingLimits.MaxModelNameLength
                    || !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_')))
            {
                Add(SettingPaths.DetectionModel, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be the name of a model: 1 to {SettingLimits.MaxModelNameLength} letters, digits, dots, dashes or underscores."));
            }
        }

        /// <summary>
        /// A module's model choice (<c>smart_search.model</c>): empty for the first installed, or the shape of a model's name only. Which
        /// names are installed is the model library's to say; one that is not leaves the first installed in use.
        /// </summary>
        public void ChosenModelName(string path, string? name)
        {
            if (name is { Length: > 0 }
                && (name.Length > SettingLimits.MaxModelNameLength
                    || !name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_')
                    || name.Contains("..", StringComparison.Ordinal)))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be empty or the name of a model: 1 to {SettingLimits.MaxModelNameLength} letters, digits, dots, dashes or underscores."));
            }
        }

        /// <summary><c>autotrack.return_preset</c>: the key of a preset of the camera, as its presets list gives it.</summary>
        public void PresetKey(string path, string? key)
        {
            if (key is not null && !Ptz.PtzKeys.IsValid(key))
            {
                Add(path, "Must be the key of one of the camera's presets.");
            }
        }

        /// <summary><c>ptz.view_pan_share</c>, <c>ptz.view_tilt_share</c>: 0.01 to 1.</summary>
        public void ViewShare(string path, double? value)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (value is double given && !(given >= SettingLimits.MinPtzViewShare && given <= SettingLimits.MaxPtzViewShare))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a number between {SettingLimits.MinPtzViewShare} and {SettingLimits.MaxPtzViewShare}."));
            }
        }

        public void Percent(string path, double? value)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (value is double given && !(given >= SettingLimits.MinPercent && given <= SettingLimits.MaxPercent))
            {
                Add(path, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a number between {SettingLimits.MinPercent} and {SettingLimits.MaxPercent} percent."));
            }
        }

        public void Jurisdiction(string? jurisdiction)
        {
            if (jurisdiction is not null
                && (!IsTrimmedName(jurisdiction) || jurisdiction.Length > SettingLimits.MaxJurisdictionLength))
            {
                Add(SettingPaths.Jurisdiction, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Must be a preset's name of at most {SettingLimits.MaxJurisdictionLength} characters, without surrounding whitespace; \"none\" for no preset."));
            }
            else if (jurisdiction is not null
                && jurisdiction != Privacy.JurisdictionPresets.None
                && Privacy.JurisdictionPresets.Find(jurisdiction) is null)
            {
                // The value is never repeated: it may be anything a user pasted.
                Add(SettingPaths.Jurisdiction, "No such preset; \"none\" for no preset.");
            }
        }

        /// <summary>
        /// The shape only: empty, or a network written without surrounding whitespace. Which
        /// networks may be scanned (private, at most a /22) is the scan's own rule, in the host,
        /// which checks it before a save so that the setting and the scan cannot disagree.
        /// </summary>
        public void NetworkScanRange(string? range)
        {
            if (range is { Length: > 0 } && (!IsTrimmedName(range) || range.Length > SettingLimits.MaxNetworkScanRangeLength))
            {
                Add(SettingPaths.NetworkScanRange, NetworkScanRangeRule);
            }
        }

        public void SessionLimit(string path, TimeSpan? value)
        {
            if (value is TimeSpan given && !SettingLimits.IsSessionLimit(given))
            {
                Add(path, "Must be between 1 hour and 365 days.");
            }
        }

        public void LogDays(string path, int? value, int min)
        {
            if (value is int given && (given < min || given > SettingLimits.MaxLogDays))
            {
                Add(path, string.Create(CultureInfo.InvariantCulture, $"Must be between {min} and {SettingLimits.MaxLogDays} days."));
            }
        }

        /// <summary>An absolute https address without a query, a fragment or a login. Never repeats the value: it may hold a login.</summary>
        public void PublicUrl(string? address)
        {
            if (address is null)
            {
                return;
            }

            bool valid = IsTrimmedName(address)
                && address.Length <= SettingLimits.MaxPublicUrlLength
                && address.All(character => !char.IsWhiteSpace(character) && !char.IsControl(character) && character is not ('?' or '#'))
                && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && uri.UserInfo.Length == 0
                && uri.Host.Length > 0
                && uri.Query.Length == 0
                && uri.Fragment.Length == 0;
            if (!valid)
            {
                Add(SettingPaths.PublicUrl, "Must be a full https:// address such as https://nvr.example, without a login, a query or a fragment; a path such as /bullseye is fine.");
            }
        }

        /// <summary>A host name or an IP address: no scheme, port, path or login.</summary>
        public void NtpServer(string? server)
        {
            if (server is not null && !IsHostOrAddress(server))
            {
                Add(SettingPaths.ClockNtpServer, "Must be a host name or an IP address, without a scheme, a port or a login.");
            }
        }

        public void TimeZone(string? name)
        {
            // An IANA id: UTC, or Area/Location. Not a Windows id and not a posix/ or right/ alias.
            bool iana = name is not null
                && (name == "UTC"
                    || (name.Contains('/', StringComparison.Ordinal)
                        && !name.StartsWith("posix/", StringComparison.Ordinal)
                        && !name.StartsWith("right/", StringComparison.Ordinal)));
            if (name is not null && (!iana || !IsTrimmedName(name) || SettingTimeZones.Find(name) is null))
            {
                Add(SettingPaths.TimeZone, "Must be an IANA time zone name the system knows, such as Europe/Berlin or UTC.");
            }
        }

        private static bool IsHostOrAddress(string text)
        {
            if (!IsTrimmedName(text) || text.Length > SettingLimits.MaxHostNameLength)
            {
                return false;
            }

            if (text.Contains(':', StringComparison.Ordinal))
            {
                // An IPv6 address, written bare.
                return !text.Contains('%', StringComparison.Ordinal)
                    && System.Net.IPAddress.TryParse(text, out System.Net.IPAddress? v6)
                    && v6.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
            }

            if (text.All(character => char.IsAsciiDigit(character) || character == '.'))
            {
                // Digits and dots only: a dotted IPv4 address, or nothing.
                return text.Count(character => character == '.') == 3
                    && System.Net.IPAddress.TryParse(text, out System.Net.IPAddress? v4)
                    && v4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
            }

            return text.All(character => character is not ('@' or '/' or '\\' or '?' or '#' or '[' or ']' or '%') && !char.IsWhiteSpace(character) && !char.IsControl(character))
                && Uri.CheckHostName(text) == UriHostNameType.Dns;
        }

        public void UnknownFaces(UnknownFaceRetention? retention)
        {
            if (retention is { IsIndefinite: false, Days: < 0 })
            {
                Add(SettingPaths.UnknownFaceDays, "Must be 0 or more days, or indefinite.");
            }
        }

        public void LogRules(IReadOnlyList<LogRuleSetting>? rules)
        {
            for (int i = 0; i < (rules?.Count ?? 0); i++)
            {
                string path = Indexed(SettingPaths.LogRules, i);
                LogRuleSetting? rule = rules![i];
                if (rule is null)
                {
                    Add(path, "The rule is empty.");
                }
                else if (!Enum.IsDefined(rule.MinimumLevel))
                {
                    Add(path, "The minimum level is not a log level.");
                }
                else if (rule.CategoryPrefix is { Length: 0 } || rule.AttributeName is { Length: 0 })
                {
                    Add(path, "A category prefix or attribute name must not be empty; leave it out instead.");
                }
                else if ((rule.AttributeName is null) != (rule.AttributeValue is null))
                {
                    Add(path, "An attribute rule needs both the attribute's name and its value.");
                }
            }
        }

        private void Add(string path, string message) => Problems.Add(new SettingProblem(path, message));
    }

    private static string Indexed(string path, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
}
