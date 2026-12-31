using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// Settings as JSON keyed by setting path, which is how the API, the database and the export carry
/// them, to and from <see cref="SettingsLayer"/>. One table row per setting says how to read it,
/// write it and show its effective value; the table has a row for every setting of
/// <see cref="SettingCatalog"/> (a test fails when one is missing).
/// <para>
/// A layer is a flat object: <c>{ "retention.total_days": 14, "storage.space_limit_bytes": null }</c>.
/// A setting the layer leaves out is inherited. A setting with a value is written as that value.
/// Some settings can also have no value at all (<c>retention.max_days</c>, the four <c>retention.cap_*</c>,
/// <c>storage.space_limit_bytes</c>, <c>storage.write_queue_budget_bytes</c>); a layer that says so
/// writes <c>null</c>, which is different from leaving the key out: "unset here" is a statement that
/// returns a camera to "no value" when the global layer gives a number.
/// </para>
/// <para>
/// Durations are numbers of seconds, enumerations are lower-case names with underscores, a list is
/// an array, and a counted event or a log rule is an object. Numbers are read and written with the
/// invariant culture. The keys are written in the catalog's order and nothing is indented, so the
/// same layer is always the same text.
/// </para>
/// <para>
/// This checks kinds only (a number where a number belongs). Ranges and the rules between settings
/// are <see cref="SettingsValidator"/>'s, which the caller runs on the result. Nothing in the
/// layer's JSON is ever dropped without a word: a key that is not a setting, a value of the wrong
/// kind and a key that appears twice are each a <see cref="SettingProblem"/> with the path. The one exception is a value an older release
/// wrote and this one retired (<see cref="Retired"/>), which a stored layer leaves out so the setting is inherited.
/// Settings hold no secrets, and nothing here treats them as if they did.
/// </para>
/// </summary>
public static class SettingsCodec
{
    private const double LargestSeconds = 1e11;

    private static readonly Binding[] Bindings =
    [
        new Plain<RecordingMode>(SettingPaths.Mode, layer => layer.Mode, (layer, value) => layer with { Mode = value }, Kinds.Mode, settings => settings.Mode),
        new Plain<RecordedStreams>(SettingPaths.Streams, layer => layer.Streams, (layer, value) => layer with { Streams = value }, Kinds.Streams, settings => settings.Streams),
        new Plain<bool>(SettingPaths.Audio, layer => layer.Audio, (layer, value) => layer with { Audio = value }, Kinds.Boolean, settings => settings.Audio),
        new Reference<IReadOnlyList<string>>(SettingPaths.PreferVideoCodecs, layer => layer.PreferVideoCodecs, (layer, value) => layer with { PreferVideoCodecs = value }, Kinds.Labels, settings => settings.PreferVideoCodecs),
        new Reference<IReadOnlyList<string>>(SettingPaths.PreferAudioCodecs, layer => layer.PreferAudioCodecs, (layer, value) => layer with { PreferAudioCodecs = value }, Kinds.Labels, settings => settings.PreferAudioCodecs),
        new Plain<double>(SettingPaths.TalkVolume, layer => layer.TalkVolume, (layer, value) => layer with { TalkVolume = value }, Kinds.Number, settings => settings.TalkVolume),
        new Optional<int>(SettingPaths.AudioRetentionDays, layer => layer.AudioRetentionDays, (layer, value) => layer with { AudioRetentionDays = value }, Kinds.Int, settings => settings.AudioRetentionDays),
        new Plain<TimeSpan>(SettingPaths.SegmentLength, layer => layer.SegmentLength, (layer, value) => layer with { SegmentLength = value }, Kinds.Seconds, settings => settings.SegmentLength),
        new Plain<TimeSpan>(SettingPaths.PreRoll, layer => layer.PreRoll, (layer, value) => layer with { PreRoll = value }, Kinds.Seconds, settings => settings.PreRoll),
        new Plain<TimeSpan>(SettingPaths.PostRoll, layer => layer.PostRoll, (layer, value) => layer with { PostRoll = value }, Kinds.Seconds, settings => settings.PostRoll),
        new Plain<TimeSpan>(SettingPaths.HoldWindow, layer => layer.HoldWindow, (layer, value) => layer with { HoldWindow = value }, Kinds.Seconds, settings => settings.HoldWindow),
        new Plain<TimeSpan>(SettingPaths.MaxEventDuration, layer => layer.MaxEventDuration, (layer, value) => layer with { MaxEventDuration = value }, Kinds.Seconds, settings => settings.MaxEventDuration),
        new Plain<int>(SettingPaths.RetentionTotalDays, layer => layer.RetentionTotalDays, (layer, value) => layer with { RetentionTotalDays = value }, Kinds.Int, settings => settings.RetentionTotalDays),
        new Plain<bool>(SettingPaths.RetentionTiered, layer => layer.RetentionTiered, (layer, value) => layer with { RetentionTiered = value }, Kinds.Boolean, settings => settings.RetentionTiered),
        new Plain<int>(SettingPaths.RetentionHighQualityDays, layer => layer.RetentionHighQualityDays, (layer, value) => layer with { RetentionHighQualityDays = value }, Kinds.Int, settings => settings.RetentionHighQualityDays),
        new Plain<double>(SettingPaths.SpaceLimitPercent, layer => layer.SpaceLimitPercent, (layer, value) => layer with { SpaceLimitPercent = value }, Kinds.Number, settings => settings.SpaceLimitPercent),
        new Optional<long>(SettingPaths.SpaceLimitBytes, layer => layer.SpaceLimitBytes, (layer, value) => layer with { SpaceLimitBytes = value }, Kinds.Long, settings => settings.SpaceLimitBytes),
        new Optional<long>(SettingPaths.WriteQueueBudgetBytes, layer => layer.WriteQueueBudgetBytes, (layer, value) => layer with { WriteQueueBudgetBytes = value }, Kinds.Long, settings => settings.WriteQueueBudgetBytes),
        new Plain<SlowDiskPriority>(SettingPaths.SlowDiskPriority, layer => layer.SlowDiskPriority, (layer, value) => layer with { SlowDiskPriority = value }, Kinds.SlowDisk, settings => settings.SlowDiskPriority),
        new Plain<double>(SettingPaths.LockedShareWarningPercent, layer => layer.LockedShareWarningPercent, (layer, value) => layer with { LockedShareWarningPercent = value }, Kinds.Number, settings => settings.LockedShareWarningPercent),
        new Plain<TimeSpan>(SettingPaths.MainSilenceTimeout, layer => layer.MainSilenceTimeout, (layer, value) => layer with { MainSilenceTimeout = value }, Kinds.Seconds, settings => settings.MainSilenceTimeout),
        new Plain<TimeSpan>(SettingPaths.SubSilenceTimeout, layer => layer.SubSilenceTimeout, (layer, value) => layer with { SubSilenceTimeout = value }, Kinds.Seconds, settings => settings.SubSilenceTimeout),
        new Reference<IReadOnlyList<LogRuleSetting>>(SettingPaths.LogRules, layer => layer.LogRules, (layer, value) => layer with { LogRules = value }, Kinds.LogRules, settings => settings.LogRules),
        new Reference<string>(SettingPaths.Jurisdiction, layer => layer.Jurisdiction, (layer, value) => layer with { Jurisdiction = value }, Kinds.Text, settings => settings.Jurisdiction),
        new Plain<bool>(SettingPaths.FaceRecognition, layer => layer.FaceRecognition, (layer, value) => layer with { FaceRecognition = value }, Kinds.Boolean, settings => settings.FaceRecognition),
        new Plain<UnknownFaceRetention>(SettingPaths.UnknownFaceDays, layer => layer.UnknownFaceRetention, (layer, value) => layer with { UnknownFaceRetention = value }, Kinds.UnknownFaces, settings => settings.UnknownFaceRetention),
        new Plain<CameraTlsTrust>(SettingPaths.TlsTrust, layer => layer.TlsTrust, (layer, value) => layer with { TlsTrust = value }, Kinds.TlsTrust, settings => settings.TlsTrust),
        new Plain<bool>(SettingPaths.Multicast, layer => layer.Multicast, (layer, value) => layer with { Multicast = value }, Kinds.Boolean, settings => settings.Multicast),
        new Plain<bool>(SettingPaths.NetworkScan, layer => layer.NetworkScan, (layer, value) => layer with { NetworkScan = value }, Kinds.Boolean, settings => settings.NetworkScan),
        new Reference<string>(SettingPaths.NetworkScanRange, layer => layer.NetworkScanRange, (layer, value) => layer with { NetworkScanRange = value }, Kinds.Text, settings => settings.NetworkScanRange),
        new Plain<RetentionStrategy>(SettingPaths.RetentionStrategy, layer => layer.RetentionStrategy, (layer, value) => layer with { RetentionStrategy = value }, Kinds.Strategy, settings => settings.RetentionStrategy),
        new Plain<int>(SettingPaths.RetentionHighQualityShare, layer => layer.RetentionHighQualityShare, (layer, value) => layer with { RetentionHighQualityShare = value }, Kinds.Int, settings => settings.RetentionHighQualityShare),
        new Optional<int>(SettingPaths.RetentionMaxDays, layer => layer.RetentionMaxDays, (layer, value) => layer with { RetentionMaxDays = value }, Kinds.Int, settings => settings.RetentionMaxDays),
        new Optional<int>(SettingPaths.RetentionCapRegularHq, layer => layer.RetentionCapRegularHq, (layer, value) => layer with { RetentionCapRegularHq = value }, Kinds.Int, settings => settings.RetentionCapRegularHq),
        new Optional<int>(SettingPaths.RetentionCapRegularLq, layer => layer.RetentionCapRegularLq, (layer, value) => layer with { RetentionCapRegularLq = value }, Kinds.Int, settings => settings.RetentionCapRegularLq),
        new Optional<int>(SettingPaths.RetentionCapEventHq, layer => layer.RetentionCapEventHq, (layer, value) => layer with { RetentionCapEventHq = value }, Kinds.Int, settings => settings.RetentionCapEventHq),
        new Optional<int>(SettingPaths.RetentionCapEventLq, layer => layer.RetentionCapEventLq, (layer, value) => layer with { RetentionCapEventLq = value }, Kinds.Int, settings => settings.RetentionCapEventLq),
        new Plain<RetentionEventMode>(SettingPaths.RetentionEventMode, layer => layer.RetentionEventMode, (layer, value) => layer with { RetentionEventMode = value }, Kinds.EventMode, settings => settings.RetentionEventMode),
        new Plain<int>(SettingPaths.RetentionEventHqDays, layer => layer.RetentionEventHqDays, (layer, value) => layer with { RetentionEventHqDays = value }, Kinds.Int, settings => settings.RetentionEventHqDays),
        new Plain<int>(SettingPaths.RetentionEventLqDays, layer => layer.RetentionEventLqDays, (layer, value) => layer with { RetentionEventLqDays = value }, Kinds.Int, settings => settings.RetentionEventLqDays),
        new Plain<int>(SettingPaths.RetentionEventSpacePercent, layer => layer.RetentionEventSpacePercent, (layer, value) => layer with { RetentionEventSpacePercent = value }, Kinds.Int, settings => settings.RetentionEventSpacePercent),
        new Plain<RetentionEventQuality>(SettingPaths.RetentionEventQuality, layer => layer.RetentionEventQuality, (layer, value) => layer with { RetentionEventQuality = value }, Kinds.EventQuality, settings => settings.RetentionEventQuality),
        new Plain<bool>(SettingPaths.RetentionEventQualityOwn, layer => layer.RetentionEventQualityOwn, (layer, value) => layer with { RetentionEventQualityOwn = value }, Kinds.Boolean, settings => settings.RetentionEventQualityOwn),
        new Plain<int>(SettingPaths.RetentionEventHqShare, layer => layer.RetentionEventHqShare, (layer, value) => layer with { RetentionEventHqShare = value }, Kinds.Int, settings => settings.RetentionEventHqShare),
        new Plain<RetentionCameraSharing>(SettingPaths.RetentionCameraSharing, layer => layer.RetentionCameraSharing, (layer, value) => layer with { RetentionCameraSharing = value }, Kinds.CameraSharing, settings => settings.RetentionCameraSharing),
        new Plain<RetentionQualitySplit>(SettingPaths.RetentionQualitySplit, layer => layer.RetentionQualitySplit, (layer, value) => layer with { RetentionQualitySplit = value }, Kinds.QualitySplit, settings => settings.RetentionQualitySplit),
        new Plain<bool>(SettingPaths.SeamlessTiles, layer => layer.SeamlessTiles, (layer, value) => layer with { SeamlessTiles = value }, Kinds.Boolean, settings => settings.SeamlessTiles),
        new Plain<LiveQuality>(SettingPaths.LiveQuality, layer => layer.LiveQuality, (layer, value) => layer with { LiveQuality = value }, Kinds.LiveQuality, settings => settings.LiveQuality),
        new Plain<LiveLabels>(SettingPaths.LiveLabels, layer => layer.LiveLabels, (layer, value) => layer with { LiveLabels = value }, Kinds.LiveLabels, settings => settings.LiveLabels),
        new Plain<bool>(SettingPaths.DimWhenCatchingUp, layer => layer.DimWhenCatchingUp, (layer, value) => layer with { DimWhenCatchingUp = value }, Kinds.Boolean, settings => settings.DimWhenCatchingUp),
        new Plain<bool>(SettingPaths.ThumbnailsFollowPlayback, layer => layer.ThumbnailsFollowPlayback, (layer, value) => layer with { ThumbnailsFollowPlayback = value }, Kinds.Boolean, settings => settings.ThumbnailsFollowPlayback),
        new Plain<PictureFit>(SettingPaths.LiveFit, layer => layer.LiveFit, (layer, value) => layer with { LiveFit = value }, Kinds.PictureFit, settings => settings.LiveFit),
        new Plain<bool>(SettingPaths.PtzEnabled, layer => layer.PtzEnabled, (layer, value) => layer with { PtzEnabled = value }, Kinds.Boolean, settings => settings.PtzEnabled),
        new Plain<TimeSpan>(SettingPaths.PtzReturnHomeAfter, layer => layer.PtzReturnHomeAfter, (layer, value) => layer with { PtzReturnHomeAfter = value }, Kinds.Seconds, settings => settings.PtzReturnHomeAfter),
        new Plain<bool>(SettingPaths.PtzSwapAxes, layer => layer.PtzSwapAxes, (layer, value) => layer with { PtzSwapAxes = value }, Kinds.Boolean, settings => settings.PtzSwapAxes),
        new Plain<bool>(SettingPaths.PtzInvertPan, layer => layer.PtzInvertPan, (layer, value) => layer with { PtzInvertPan = value }, Kinds.Boolean, settings => settings.PtzInvertPan),
        new Plain<bool>(SettingPaths.PtzInvertTilt, layer => layer.PtzInvertTilt, (layer, value) => layer with { PtzInvertTilt = value }, Kinds.Boolean, settings => settings.PtzInvertTilt),
        new Plain<PtzPad>(SettingPaths.PtzPad, layer => layer.PtzPad, (layer, value) => layer with { PtzPad = value }, Kinds.PtzPad, settings => settings.PtzPad),
        new Plain<double>(SettingPaths.PtzButtonSpeed, layer => layer.PtzButtonSpeed, (layer, value) => layer with { PtzButtonSpeed = value }, Kinds.Number, settings => settings.PtzButtonSpeed),
        new Plain<PtzMoveMode>(SettingPaths.PtzMoveMode, layer => layer.PtzMoveMode, (layer, value) => layer with { PtzMoveMode = value }, Kinds.PtzMoveMode, settings => settings.PtzMoveMode),
        new Plain<double>(SettingPaths.PtzViewPanShare, layer => layer.PtzViewPanShare, (layer, value) => layer with { PtzViewPanShare = value }, Kinds.Number, settings => settings.PtzViewPanShare),
        new Plain<double>(SettingPaths.PtzViewTiltShare, layer => layer.PtzViewTiltShare, (layer, value) => layer with { PtzViewTiltShare = value }, Kinds.Number, settings => settings.PtzViewTiltShare),
        new Plain<CameraTimestamps>(SettingPaths.Timestamps, layer => layer.Timestamps, (layer, value) => layer with { Timestamps = value }, Kinds.Timestamps, settings => settings.Timestamps),
        new Plain<TimeSpan>(SettingPaths.HealthStreamDownAfter, layer => layer.StreamDownAfter, (layer, value) => layer with { StreamDownAfter = value }, Kinds.Seconds, settings => settings.StreamDownAfter),
        new Plain<int>(SettingPaths.HealthFlapCount, layer => layer.FlapCount, (layer, value) => layer with { FlapCount = value }, Kinds.Int, settings => settings.FlapCount),
        new Plain<TimeSpan>(SettingPaths.HealthFlapWindow, layer => layer.FlapWindow, (layer, value) => layer with { FlapWindow = value }, Kinds.Seconds, settings => settings.FlapWindow),
        new Plain<int>(SettingPaths.HealthLostMinutesPerHour, layer => layer.LostMinutesPerHour, (layer, value) => layer with { LostMinutesPerHour = value }, Kinds.Int, settings => settings.LostMinutesPerHour),
        new Plain<int>(SettingPaths.HealthGroupCount, layer => layer.GroupCount, (layer, value) => layer with { GroupCount = value }, Kinds.Int, settings => settings.GroupCount),
        new Plain<TimeSpan>(SettingPaths.HealthGroupWindow, layer => layer.GroupWindow, (layer, value) => layer with { GroupWindow = value }, Kinds.Seconds, settings => settings.GroupWindow),
        new Plain<TimeSpan>(SettingPaths.HealthMergeWithin, layer => layer.MergeWithin, (layer, value) => layer with { MergeWithin = value }, Kinds.Seconds, settings => settings.MergeWithin),
        new Reference<string>(SettingPaths.PublicUrl, layer => layer.PublicUrl, (layer, value) => layer with { PublicUrl = value }, Kinds.PublicUrl, settings => settings.PublicUrl is null ? null : PublicUrlText(settings.PublicUrl)),
        new Plain<int>(SettingPaths.LogsAuditDays, layer => layer.LogsAuditDays, (layer, value) => layer with { LogsAuditDays = value }, Kinds.Int, settings => settings.LogsAuditDays),
        new Plain<int>(SettingPaths.LogsEventDays, layer => layer.LogsEventDays, (layer, value) => layer with { LogsEventDays = value }, Kinds.Int, settings => settings.LogsEventDays),
        new Plain<TimeSpan>(SettingPaths.SessionIdleLimit, layer => layer.SessionIdleLimit, (layer, value) => layer with { SessionIdleLimit = value }, Kinds.Seconds, settings => settings.SessionIdleLimit),
        new Plain<TimeSpan>(SettingPaths.SessionLongest, layer => layer.SessionLongest, (layer, value) => layer with { SessionLongest = value }, Kinds.Seconds, settings => settings.SessionLongest),
        new Plain<ClockSyncMode>(SettingPaths.ClockSync, layer => layer.ClockSync, (layer, value) => layer with { ClockSync = value }, Kinds.ClockSync, settings => settings.ClockSync),
        new Reference<string>(SettingPaths.ClockNtpServer, layer => layer.ClockNtpServer, (layer, value) => layer with { ClockNtpServer = value }, Kinds.Text, settings => settings.ClockNtpServer),
        new Reference<string>(SettingPaths.TimeZone, layer => layer.TimeZone, (layer, value) => layer with { TimeZone = value }, Kinds.Text, settings => SettingTimeZones.NameOf(settings.TimeZone)),
        new Plain<ClockFormat>(SettingPaths.TimeClockFormat, layer => layer.TimeClockFormat, (layer, value) => layer with { TimeClockFormat = value }, Kinds.ClockFormat, settings => settings.TimeClockFormat),
        new Plain<DateFormat>(SettingPaths.TimeDateFormat, layer => layer.TimeDateFormat, (layer, value) => layer with { TimeDateFormat = value }, Kinds.DateFormat, settings => settings.TimeDateFormat),
        new Plain<bool>(SettingPaths.DetectionEnabled, layer => layer.DetectionEnabled, (layer, value) => layer with { DetectionEnabled = value }, Kinds.Boolean, settings => settings.DetectionEnabled),
        new Reference<IReadOnlyList<string>>(SettingPaths.DetectionWake, layer => layer.DetectionWake, (layer, value) => layer with { DetectionWake = value }, Kinds.Labels, settings => settings.DetectionWake),
        new Plain<int>(SettingPaths.MotionSensitivity, layer => layer.MotionSensitivity, (layer, value) => layer with { MotionSensitivity = value }, Kinds.Int, settings => settings.MotionSensitivity),
        new Plain<int>(SettingPaths.MotionEventSensitivity, layer => layer.MotionEventSensitivity, (layer, value) => layer with { MotionEventSensitivity = value }, Kinds.Int, settings => settings.MotionEventSensitivity),
        new Plain<int>(SettingPaths.DetectionRateFps, layer => layer.DetectionRateFps, (layer, value) => layer with { DetectionRateFps = value }, Kinds.Int, settings => settings.DetectionRateFps),
        new Reference<IReadOnlyList<string>>(SettingPaths.DetectionLabels, layer => layer.DetectionLabels, (layer, value) => layer with { DetectionLabels = value }, Kinds.Labels, settings => settings.DetectionLabels),
        new Plain<double>(SettingPaths.DetectionMinScore, layer => layer.DetectionMinScore, (layer, value) => layer with { DetectionMinScore = value }, Kinds.Number, settings => settings.DetectionMinScore),
        new Plain<double>(SettingPaths.DetectionMinBoxHeight, layer => layer.DetectionMinBoxHeight, (layer, value) => layer with { DetectionMinBoxHeight = value }, Kinds.Number, settings => settings.DetectionMinBoxHeight),
        new Plain<double>(SettingPaths.MotionLookbackSeconds, layer => layer.MotionLookbackSeconds, (layer, value) => layer with { MotionLookbackSeconds = value }, Kinds.Number, settings => settings.MotionLookbackSeconds),
        new Plain<bool>(SettingPaths.PtzAwayAlerts, layer => layer.PtzAwayAlerts, (layer, value) => layer with { PtzAwayAlerts = value }, Kinds.Boolean, settings => settings.PtzAwayAlerts),
        new Plain<bool>(SettingPaths.DetectionRecheckSkipped, layer => layer.DetectionRecheckSkipped, (layer, value) => layer with { DetectionRecheckSkipped = value }, Kinds.Boolean, settings => settings.DetectionRecheckSkipped),
        new Plain<HardwareDecodeMode>(SettingPaths.HardwareDecode, layer => layer.HardwareDecode, (layer, value) => layer with { HardwareDecode = value }, Kinds.HardwareDecode, settings => settings.HardwareDecode),
        new Reference<string>(SettingPaths.DetectionModel, layer => layer.DetectionModel, (layer, value) => layer with { DetectionModel = value }, Kinds.Text, settings => settings.DetectionModel),
        new Plain<TimeSpan>(SettingPaths.NotificationBreakTime, layer => layer.NotificationBreakTime, (layer, value) => layer with { NotificationBreakTime = value }, Kinds.Seconds, settings => settings.NotificationBreakTime),
        new Plain<bool>(SettingPaths.Plates, layer => layer.Plates, (layer, value) => layer with { Plates = value }, Kinds.Boolean, settings => settings.Plates),
        new Plain<double>(SettingPaths.PlateMinConfidence, layer => layer.PlateMinConfidence, (layer, value) => layer with { PlateMinConfidence = value }, Kinds.Number, settings => settings.PlateMinConfidence),
        new Plain<int>(SettingPaths.PlateMinHeight, layer => layer.PlateMinHeight, (layer, value) => layer with { PlateMinHeight = value }, Kinds.Int, settings => settings.PlateMinHeight),
        new Reference<IReadOnlyList<string>>(SettingPaths.PlateFormats, layer => layer.PlateFormats, (layer, value) => layer with { PlateFormats = value }, Kinds.Labels, settings => settings.PlateFormats),
        new Reference<IReadOnlyList<OwnPlateFormat>>(SettingPaths.PlateOwnFormats, layer => layer.PlateOwnFormats, (layer, value) => layer with { PlateOwnFormats = value }, Kinds.OwnPlateFormats, settings => settings.PlateOwnFormats),
        new Plain<TimeSpan>(SettingPaths.EventLeadIn, layer => layer.EventLeadIn, (layer, value) => layer with { EventLeadIn = value }, Kinds.Seconds, settings => settings.EventLeadIn),
        new Plain<TimeSpan>(SettingPaths.ReplayMaxSeconds, layer => layer.ReplayMax, (layer, value) => layer with { ReplayMax = value }, Kinds.Seconds, settings => settings.ReplayMax),
        new Plain<TimeSpan>(SettingPaths.ReplayPrerollSeconds, layer => layer.ReplayPreroll, (layer, value) => layer with { ReplayPreroll = value }, Kinds.Seconds, settings => settings.ReplayPreroll),
        new Plain<int>(SettingPaths.ReplayLiveImpactPercent, layer => layer.ReplayLiveImpactPercent, (layer, value) => layer with { ReplayLiveImpactPercent = value }, Kinds.Int, settings => settings.ReplayLiveImpactPercent),
        new Plain<double>(SettingPaths.FaceMatchThreshold, layer => layer.FaceMatchThreshold, (layer, value) => layer with { FaceMatchThreshold = value }, Kinds.Number, settings => settings.FaceMatchThreshold),
        new Plain<int>(SettingPaths.FaceMinSize, layer => layer.FaceMinSize, (layer, value) => layer with { FaceMinSize = value }, Kinds.Int, settings => settings.FaceMinSize),
        new Plain<MiddleTierMode>(SettingPaths.FaceMiddleTier, layer => layer.FaceMiddleTier, (layer, value) => layer with { FaceMiddleTier = value }, Kinds.MiddleTier, settings => settings.FaceMiddleTier),
        new Plain<int>(SettingPaths.FaceEmbeddingDays, layer => layer.FaceEmbeddingDays, (layer, value) => layer with { FaceEmbeddingDays = value }, Kinds.Int, settings => settings.FaceEmbeddingDays),
        new Plain<TimeSpan>(SettingPaths.FaceListCooldown, layer => layer.FaceListCooldown, (layer, value) => layer with { FaceListCooldown = value }, Kinds.Seconds, settings => settings.FaceListCooldown),
        new Plain<double>(SettingPaths.FaceHighMargin, layer => layer.FaceHighMargin, (layer, value) => layer with { FaceHighMargin = value }, Kinds.Number, settings => settings.FaceHighMargin),
        new Plain<bool>(SettingPaths.DetectionKeepWeak, layer => layer.DetectionKeepWeak, (layer, value) => layer with { DetectionKeepWeak = value }, Kinds.Boolean, settings => settings.DetectionKeepWeak),
        new Plain<double>(SettingPaths.DetectionWeakFloor, layer => layer.DetectionWeakFloor, (layer, value) => layer with { DetectionWeakFloor = value }, Kinds.Number, settings => settings.DetectionWeakFloor),
        new Plain<int>(SettingPaths.DetectionWeakDays, layer => layer.DetectionWeakDays, (layer, value) => layer with { DetectionWeakDays = value }, Kinds.Int, settings => settings.DetectionWeakDays),
        new Plain<bool>(SettingPaths.AutotrackEnabled, layer => layer.AutotrackEnabled, (layer, value) => layer with { AutotrackEnabled = value }, Kinds.Boolean, settings => settings.AutotrackEnabled),
        new Plain<AutotrackMoveMode>(SettingPaths.AutotrackMoveMode, layer => layer.AutotrackMoveMode, (layer, value) => layer with { AutotrackMoveMode = value }, Kinds.AutotrackMoveMode, settings => settings.AutotrackMoveMode),
        new Plain<AutotrackAim>(SettingPaths.AutotrackAim, layer => layer.AutotrackAim, (layer, value) => layer with { AutotrackAim = value }, Kinds.AutotrackAim, settings => settings.AutotrackAim),
        new Plain<double>(SettingPaths.AutotrackDeadZone, layer => layer.AutotrackDeadZone, (layer, value) => layer with { AutotrackDeadZone = value }, Kinds.Number, settings => settings.AutotrackDeadZone),
        new Plain<TimeSpan>(SettingPaths.AutotrackLostAfter, layer => layer.AutotrackLostAfter, (layer, value) => layer with { AutotrackLostAfter = value }, Kinds.Seconds, settings => settings.AutotrackLostAfter),
        new Plain<TimeSpan>(SettingPaths.AutotrackCooldown, layer => layer.AutotrackCooldown, (layer, value) => layer with { AutotrackCooldown = value }, Kinds.Seconds, settings => settings.AutotrackCooldown),
        new Plain<TimeSpan>(SettingPaths.AutotrackMaxDuration, layer => layer.AutotrackMaxDuration, (layer, value) => layer with { AutotrackMaxDuration = value }, Kinds.Seconds, settings => settings.AutotrackMaxDuration),
        new Reference<string>(SettingPaths.AutotrackReturnPreset, layer => layer.AutotrackReturnPreset, (layer, value) => layer with { AutotrackReturnPreset = value }, Kinds.Text, settings => settings.AutotrackReturnPreset),
        new Plain<bool>(SettingPaths.AutotrackZoom, layer => layer.AutotrackZoom, (layer, value) => layer with { AutotrackZoom = value }, Kinds.Boolean, settings => settings.AutotrackZoom),
        new Plain<bool>(SettingPaths.AutotrackPreferPeople, layer => layer.AutotrackPreferPeople, (layer, value) => layer with { AutotrackPreferPeople = value }, Kinds.Boolean, settings => settings.AutotrackPreferPeople),
        new Plain<bool>(SettingPaths.AutotrackFollowEverything, layer => layer.AutotrackFollowEverything, (layer, value) => layer with { AutotrackFollowEverything = value }, Kinds.Boolean, settings => settings.AutotrackFollowEverything),
        new Plain<bool>(SettingPaths.SmartSearch, layer => layer.SmartSearch, (layer, value) => layer with { SmartSearch = value }, Kinds.Boolean, settings => settings.SmartSearch),
        new Plain<TimeSpan>(SettingPaths.SmartSearchSceneInterval, layer => layer.SmartSearchSceneInterval, (layer, value) => layer with { SmartSearchSceneInterval = value }, Kinds.Seconds, settings => settings.SmartSearchSceneInterval),
        new Plain<TimeSpan>(SettingPaths.SmartSearchSceneEventGap, layer => layer.SmartSearchSceneEventGap, (layer, value) => layer with { SmartSearchSceneEventGap = value }, Kinds.Seconds, settings => settings.SmartSearchSceneEventGap),
        new Plain<int>(SettingPaths.SmartSearchSceneChange, layer => layer.SmartSearchSceneChange, (layer, value) => layer with { SmartSearchSceneChange = value }, Kinds.Int, settings => settings.SmartSearchSceneChange),
        new Plain<double>(SettingPaths.SmartSearchMinConfidence, layer => layer.SmartSearchMinConfidence, (layer, value) => layer with { SmartSearchMinConfidence = value }, Kinds.Number, settings => settings.SmartSearchMinConfidence),
        new Plain<int>(SettingPaths.SmartSearchVectorDays, layer => layer.SmartSearchVectorDays, (layer, value) => layer with { SmartSearchVectorDays = value }, Kinds.Int, settings => settings.SmartSearchVectorDays),
        new Reference<string>(SettingPaths.SmartSearchModel, layer => layer.SmartSearchModel, (layer, value) => layer with { SmartSearchModel = value }, Kinds.Text, settings => settings.SmartSearchModel),
        new Plain<bool>(SettingPaths.UpdatesCheck, layer => layer.UpdatesCheck, (layer, value) => layer with { UpdatesCheck = value }, Kinds.Boolean, settings => settings.UpdatesCheck),
        new Plain<UpdateChannel>(SettingPaths.UpdatesChannel, layer => layer.UpdatesChannel, (layer, value) => layer with { UpdatesChannel = value }, Kinds.Channel, settings => settings.UpdatesChannel),
        new Plain<TimeSpan>(SettingPaths.UpdatesCheckInterval, layer => layer.UpdatesCheckInterval, (layer, value) => layer with { UpdatesCheckInterval = value }, Kinds.Seconds, settings => settings.UpdatesCheckInterval),
        new Plain<UpdateAuto>(SettingPaths.UpdatesAuto, layer => layer.UpdatesAuto, (layer, value) => layer with { UpdatesAuto = value }, Kinds.AutoUpdates, settings => settings.UpdatesAuto),
        new Reference<string>(SettingPaths.UpdatesWindow, layer => layer.UpdatesWindow, (layer, value) => layer with { UpdatesWindow = value }, Kinds.Text, settings => settings.UpdatesWindow),
        new Plain<int>(SettingPaths.UpdatesMinAgeDays, layer => layer.UpdatesMinAgeDays, (layer, value) => layer with { UpdatesMinAgeDays = value }, Kinds.Int, settings => settings.UpdatesMinAgeDays),
        new Plain<int>(SettingPaths.ApiRequestsPerMinute, layer => layer.ApiRequestsPerMinute, (layer, value) => layer with { ApiRequestsPerMinute = value }, Kinds.Int, settings => settings.ApiRequestsPerMinute),
        new Plain<int>(SettingPaths.ApiImagesAtOnce, layer => layer.ApiImagesAtOnce, (layer, value) => layer with { ApiImagesAtOnce = value }, Kinds.Int, settings => settings.ApiImagesAtOnce),
        new Plain<int>(SettingPaths.ApiStreamsPerToken, layer => layer.ApiStreamsPerToken, (layer, value) => layer with { ApiStreamsPerToken = value }, Kinds.Int, settings => settings.ApiStreamsPerToken),
    ];

    private static readonly Dictionary<string, Binding> ByPath = Bindings.ToDictionary(binding => binding.Path, StringComparer.Ordinal);

    /// <summary>Every setting that can be read and written as JSON, in the catalog's order, which is the order the keys are written in.</summary>
    public static IReadOnlyList<string> Paths { get; } = [.. Bindings.Select(binding => binding.Path)];

    /// <summary>True for a path a layer can hold: one of <see cref="Paths"/>, or a path of the event-recording family (<see cref="EventRecordPaths"/>).</summary>
    public static bool IsSetting(string? path) =>
        path is not null && (ByPath.ContainsKey(path) || EventRecordPaths.IsValid(path));

    /// <summary>
    /// The layer with <paramref name="changes"/> applied, as a PATCH does: a key that is not in
    /// <paramref name="changes"/> is not touched; a value sets the setting; a JSON <c>null</c> says
    /// "no value here", which for an ordinary setting is the same as inheriting it and for one of the
    /// three optional settings is "unset here" (see <see cref="Inherit"/> for going back to inherit).
    /// When any change is a problem, every problem is added to <paramref name="problems"/> and the
    /// layer is returned as it was, the same instance.
    /// </summary>
    public static SettingsLayer Apply(SettingsLayer layer, IReadOnlyDictionary<string, JsonElement> changes, ICollection<SettingProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(problems);
        SettingsLayer changed = layer;
        bool failed = false;
        foreach ((string path, JsonElement value) in changes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (MergeOne(changed, path, value, problems) is { } merged)
            {
                changed = merged;
            }
            else
            {
                failed = true;
            }
        }

        return failed ? layer : changed;
    }

    /// <summary>
    /// True for the settings that can have no value at all (<c>retention.max_days</c>, the four <c>retention.cap_*</c>,
    /// <c>recording.audio_retention_days</c>,
    /// <c>storage.space_limit_bytes</c>, <c>storage.write_queue_budget_bytes</c>), so that a layer can
    /// say "unset here" with a JSON <c>null</c>. False for every other path, a path that is not a setting included.
    /// </summary>
    public static bool HasNoValueState(string path) =>
        path is not null && ByPath.TryGetValue(path, out Binding? binding) && binding.HasNoValueState;

    /// <summary>The layer without the setting, so that the setting is inherited again: the third state of an optional setting.</summary>
    /// <exception cref="ArgumentException">The path is not a setting (<see cref="IsSetting"/>).</exception>
    public static SettingsLayer Inherit(SettingsLayer layer, string path)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return Find(path).Clear(layer);
    }

    /// <summary>
    /// A layer as JSON: the keys in the catalog's order, only the settings the layer says something
    /// about, nothing indented. The same layer is always the same text.
    /// </summary>
    /// <exception cref="ArgumentException">The layer holds a value no setting can have (an enumeration out of range, an empty entry in a list). The validator reports those before a layer is saved.</exception>
    public static string ToJson(SettingsLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (Binding binding in Bindings)
            {
                binding.Write(layer, writer);
            }

            // The event-recording family after the catalog's settings, by path, so the same layer is still the same text.
            foreach (string path in (layer.EventRecording ?? new Dictionary<string, bool>()).Keys.Where(EventRecordPaths.IsValid).Order(StringComparer.Ordinal))
            {
                new EventRecordEntry(path).Write(layer, writer);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Reads a whole layer. What can be read is in the result; what cannot (text that is not a JSON
    /// object, a key that is not a setting, a key twice, a value of the wrong kind) is added to
    /// <paramref name="problems"/> with its path, and the empty path for the document itself. Nothing throws.
    /// </summary>
    public static SettingsLayer Parse(string? json, ICollection<SettingProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (string.IsNullOrWhiteSpace(json))
        {
            problems.Add(new SettingProblem(string.Empty, "The settings must be a JSON object; there is no text."));
            return SettingsLayer.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new SettingProblem(string.Empty, "The settings must be a JSON object."));
                return SettingsLayer.Empty;
            }

            SettingsLayer layer = SettingsLayer.Empty;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var renamed = new List<JsonProperty>();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    problems.Add(new SettingProblem(property.Name, $"{property.Name} appears twice."));
                }
                else if (IsRetired(property))
                {
                    // A value this product wrote and has since retired: left out, so the setting is inherited, and gone from the text at the next save.
                    continue;
                }
                else if (NewNameOf(property.Name) is not null)
                {
                    // Read once every key is seen, so the new name wins wherever it stands.
                    renamed.Add(property);
                }
                else
                {
                    layer = MergeOne(layer, property.Name, property.Value, problems) ?? layer;
                }
            }

            foreach (JsonProperty property in renamed)
            {
                // An old name is read into the new one when the layer does not hold the new one itself; the next save writes the new name.
                string newName = NewNameOf(property.Name)!;
                if (!seen.Contains(newName))
                {
                    layer = MergeOne(layer, newName, property.Value, problems) ?? layer;
                }
            }

            return layer;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            problems.Add(new SettingProblem(string.Empty, "The settings are not valid JSON."));
            return SettingsLayer.Empty;
        }
    }

    /// <summary>
    /// What <see cref="ToJson"/> wrote, with whatever cannot be read left out and nothing thrown. For a
    /// caller that has no use for the reasons; <see cref="Parse"/> gives them.
    /// </summary>
    public static SettingsLayer FromJson(string? json) => Parse(json, new List<SettingProblem>());

    /// <summary>
    /// Values an older release wrote that this one no longer has: <see cref="Parse"/> (stored layers, imports) leaves them out without a problem, so the setting
    /// is inherited, and <see cref="Apply"/> (a save) refuses them like any unknown value. A null value retires the whole setting, whatever it holds.
    /// <list type="bullet">
    /// <item><c>ptz.move_mode</c> <c>generic</c>: the owner removed the generic move mode on 2026-10-29 (absolute does its job on a camera that cannot
    /// move diagonally); the setting is camera-only and inherits auto.</item>
    /// <item><c>alerts.armed</c> and <c>alerts.arm_schedule</c>: the owner removed Armed on 2026-11-06; filters and their rules do its job.
    /// A box that stored them reads and saves its settings as before, and the next save leaves them out.</item>
    /// <item><c>alerts.disabled_rules</c>: a mode's list of alert rules to switch off, retired with Home and Away. The filters
    /// took over those rules, so the ids named nothing; a filter's Mode condition does the job.</item>
    /// <item><c>analysis.tier2_hourly_seconds</c> (global or a camera's), <c>analysis.overnight_from</c>, <c>analysis.overnight_to</c> and
    /// <c>analysis.overnight_seconds</c>: the owner removed the tier-2 hourly cap and the overnight budget on 2026-11-30 (the detector sat idle for half
    /// an hour behind the cap while moments waited); background work is paced by the live load instead.</item>
    /// </list>
    /// </summary>
    private static readonly (string Path, string? Value)[] Retired =
    [
        (SettingPaths.PtzMoveMode, "generic"),
        ("alerts.armed", null),
        ("alerts.arm_schedule", null),
        ("alerts.disabled_rules", null),
        (SettingPaths.CountedEvents, null),
        ("analysis.tier2_hourly_seconds", null),
        ("analysis.overnight_from", null),
        ("analysis.overnight_to", null),
        ("analysis.overnight_seconds", null),
    ];

    /// <summary>
    /// Settings an older release stored under another name: <see cref="Parse"/> (stored layers, imports) reads the old name into the new one when
    /// the new one is absent, and <see cref="Apply"/> (a save) refuses the old name like any unknown key.
    /// <list type="bullet">
    /// <item><c>events.offline_after</c> became <c>health.stream_down_after</c> with recording health (2026-11-22): the same delay, now per stream.</item>
    /// </list>
    /// </summary>
    private static readonly (string Old, string New)[] Renamed =
    [
        ("events.offline_after", SettingPaths.HealthStreamDownAfter),
    ];

    private static string? NewNameOf(string path) => Array.Find(Renamed, renamed => renamed.Old == path).New;

    private static bool IsRetired(JsonProperty property) =>
        Array.Exists(Retired, retired => retired.Path == property.Name
            && (retired.Value is null || (property.Value.ValueKind == JsonValueKind.String && retired.Value == property.Value.GetString())));

    /// <summary>
    /// The effective value of a setting as the API shows it, in the shape the layer writes it in: a
    /// long, a double (durations are seconds), a bool, a string, a list of those and of dictionaries,
    /// or null when the setting has no value.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a setting (<see cref="IsSetting"/>).</exception>
    public static object? ValueOf(EffectiveSettings settings, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Find(path).Effective(settings);
    }

    /// <summary>The public address as the settings carry it: no trailing slash.</summary>
    public static string PublicUrlText(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static Binding Find(string path) =>
        TryFind(path) ?? throw new ArgumentException($"{path} is not a setting the codec knows.", nameof(path));

    private static Binding? TryFind(string? path) =>
        path is null ? null
        : ByPath.TryGetValue(path, out Binding? binding) ? binding
        : EventRecordPaths.IsValid(path) ? new EventRecordEntry(path)
        : null;

    /// <summary>The layer with one setting merged in, or null when the key or its value is a problem (already added).</summary>
    private static SettingsLayer? MergeOne(SettingsLayer layer, string path, JsonElement value, ICollection<SettingProblem> problems)
    {
        if (TryFind(path) is not { } binding)
        {
            problems.Add(new SettingProblem(
                path,
                EventRecordPaths.IsFamily(path) ? EventRecordPaths.Refusal(path) : $"{path} is not a setting."));
            return null;
        }

        return value.ValueKind == JsonValueKind.Null ? binding.ReadNull(layer) : binding.Read(layer, value, problems);
    }

    private static bool Wrong(string path, string kind, ICollection<SettingProblem> problems)
    {
        problems.Add(new SettingProblem(path, $"{path} must be {kind}."));
        return false;
    }

    private static string Indexed(string path, int index) => string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");

    private delegate bool Reader<T>(JsonElement element, string path, ICollection<SettingProblem> problems, out T value);

    /// <param name="Read">Reads a value; adds a problem and returns false when the JSON is not one.</param>
    /// <param name="Write">Writes the value.</param>
    /// <param name="Show">The value as the API shows it.</param>
    private sealed record Codec<T>(Reader<T> Read, Action<Utf8JsonWriter, T> Write, Func<T, object?> Show);

    private static class Kinds
    {
        public static readonly Codec<int> Int = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out int value) =>
            {
                value = 0;
                return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) || Wrong(path, "a whole number", problems);
            },
            (writer, value) => writer.WriteNumberValue(value),
            value => (long)value);

        public static readonly Codec<long> Long = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out long value) =>
            {
                value = 0;
                return element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value) || Wrong(path, "a whole number", problems);
            },
            (writer, value) => writer.WriteNumberValue(value),
            value => value);

        public static readonly Codec<double> Number = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out double value) =>
            {
                value = 0;
                return element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value) && double.IsFinite(value) || Wrong(path, "a number", problems);
            },
            (writer, value) => writer.WriteNumberValue(value),
            value => value);

        public static readonly Codec<bool> Boolean = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out bool value) =>
            {
                value = element.ValueKind == JsonValueKind.True;
                return element.ValueKind is JsonValueKind.True or JsonValueKind.False || Wrong(path, "true or false", problems);
            },
            (writer, value) => writer.WriteBooleanValue(value),
            value => value);

        public static readonly Codec<TimeSpan> Seconds = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out TimeSpan value) =>
            {
                value = TimeSpan.Zero;
                if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double seconds) && double.IsFinite(seconds) && Math.Abs(seconds) <= LargestSeconds)
                {
                    value = TimeSpan.FromSeconds(seconds);
                    return true;
                }

                return Wrong(path, "a number of seconds", problems);
            },
            (writer, value) => writer.WriteNumberValue(value.TotalSeconds),
            value => value.TotalSeconds);

        public static readonly Codec<string> Text = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out string value) =>
            {
                value = element.ValueKind == JsonValueKind.String ? element.GetString()! : string.Empty;
                return element.ValueKind == JsonValueKind.String || Wrong(path, "text", problems);
            },
            (writer, value) => writer.WriteStringValue(value),
            value => value);

        public static readonly Codec<RecordingMode> Mode = Names(
            ("always", RecordingMode.Always),
            ("events_only", RecordingMode.EventsOnly),
            ("never", RecordingMode.Never));

        public static readonly Codec<RecordedStreams> Streams = Names(
            ("main", RecordedStreams.Main),
            ("sub", RecordedStreams.Sub),
            ("both", RecordedStreams.Both));

        public static readonly Codec<SlowDiskPriority> SlowDisk = Names(
            ("protect_low_quality", SlowDiskPriority.ProtectLowQuality),
            ("protect_high_quality", SlowDiskPriority.ProtectHighQuality),
            ("equal", SlowDiskPriority.Equal));

        public static readonly Codec<RetentionStrategy> Strategy = Names(
            ("space", RetentionStrategy.Space),
            ("days", RetentionStrategy.Days));

        public static readonly Codec<RetentionCameraSharing> CameraSharing = Names(
            ("equal_time", RetentionCameraSharing.EqualTime),
            ("equal_space", RetentionCameraSharing.EqualSpace));

        public static readonly Codec<RetentionEventMode> EventMode = Names(
            ("off", RetentionEventMode.Off),
            ("days", RetentionEventMode.Days),
            ("share", RetentionEventMode.Share));

        public static readonly Codec<RetentionEventQuality> EventQuality = Names(
            ("split", RetentionEventQuality.Split),
            ("hq", RetentionEventQuality.High),
            ("lq", RetentionEventQuality.Low));

        public static readonly Codec<RetentionQualitySplit> QualitySplit = Names(
            ("time", RetentionQualitySplit.Time),
            ("space", RetentionQualitySplit.Space));

        public static readonly Codec<LiveQuality> LiveQuality = Names(
            ("auto", Settings.LiveQuality.Auto),
            ("high", Settings.LiveQuality.High),
            ("low", Settings.LiveQuality.Low));

        // Off, notify or install. A value saved while the setting was on/off is read as install (true) or off (false),
        // so an admin's earlier choice holds; it is written by its name from the next save on.
        public static readonly Codec<UpdateAuto> AutoUpdates = Earlier(
            Names(("off", UpdateAuto.Off), ("notify", UpdateAuto.Notify), ("install", UpdateAuto.Install)),
            element => element.ValueKind switch
            {
                JsonValueKind.True => UpdateAuto.Install,
                JsonValueKind.False => UpdateAuto.Off,
                _ => null,
            });

        /// <summary>A codec that also reads a value an earlier release wrote in another shape, mapped onto this one.</summary>
        private static Codec<T> Earlier<T>(Codec<T> current, Func<JsonElement, T?> earlier)
            where T : struct => current with
            {
                Read = (JsonElement element, string path, ICollection<SettingProblem> problems, out T value) =>
                {
                    if (earlier(element) is { } mapped)
                    {
                        value = mapped;
                        return true;
                    }

                    return current.Read(element, path, problems, out value);
                },
            };

        // Stable or staging. 0.1.0 called the second one beta: a server that chose it keeps it, and the next save writes the new name.
        public static readonly Codec<UpdateChannel> Channel = Earlier(
            Names(("stable", UpdateChannel.Stable), ("staging", UpdateChannel.Staging)),
            element => element.ValueKind == JsonValueKind.String && element.ValueEquals("beta") ? UpdateChannel.Staging : null);

        public static readonly Codec<LiveLabels> LiveLabels = Names(
            ("always", Settings.LiveLabels.Always),
            ("hover", Settings.LiveLabels.Hover),
            ("off", Settings.LiveLabels.Off));

        public static readonly Codec<PictureFit> PictureFit = Names(
            ("contain", Settings.PictureFit.Contain),
            ("cover", Settings.PictureFit.Cover),
            ("stretch", Settings.PictureFit.Stretch));

        public static readonly Codec<PtzPad> PtzPad = Names(
            ("joystick", Settings.PtzPad.Joystick),
            ("buttons", Settings.PtzPad.Buttons));

        public static readonly Codec<PtzMoveMode> PtzMoveMode = Names(
            ("auto", Settings.PtzMoveMode.Auto),
            ("fov", Settings.PtzMoveMode.Fov),
            ("absolute", Settings.PtzMoveMode.Absolute));

        public static readonly Codec<AutotrackMoveMode> AutotrackMoveMode = Names(
            ("auto", Settings.AutotrackMoveMode.Auto),
            ("steps", Settings.AutotrackMoveMode.Steps),
            ("continuous", Settings.AutotrackMoveMode.Continuous));

        public static readonly Codec<AutotrackAim> AutotrackAim = Names(
            ("head_body", Settings.AutotrackAim.HeadBody),
            ("centre", Settings.AutotrackAim.Centre),
            ("edges", Settings.AutotrackAim.Edges));

        public static readonly Codec<CameraTimestamps> Timestamps = Names(
            ("auto", CameraTimestamps.Auto),
            ("camera", CameraTimestamps.Camera),
            ("arrival", CameraTimestamps.Arrival));

        public static readonly Codec<CameraTlsTrust> TlsTrust = Names(
            ("trust_on_first_use", CameraTlsTrust.TrustOnFirstUse),
            ("require_trusted", CameraTlsTrust.RequireTrusted));

        public static readonly Codec<ClockSyncMode> ClockSync = Names(
            ("box", ClockSyncMode.Box),
            ("ntp", ClockSyncMode.Ntp),
            ("off", ClockSyncMode.Off));

        public static readonly Codec<ClockFormat> ClockFormat = Names(
            ("24h", Settings.ClockFormat.H24),
            ("12h", Settings.ClockFormat.H12));

        public static readonly Codec<DateFormat> DateFormat = Names(
            ("dmy", Settings.DateFormat.Dmy),
            ("mdy", Settings.DateFormat.Mdy),
            ("ymd", Settings.DateFormat.Ymd));

        /// <summary>The public address as text; one trailing slash does not matter, so none is kept (a base path such as /bullseye is).</summary>
        public static readonly Codec<string> PublicUrl = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out string value) =>
            {
                bool ok = Text.Read(element, path, problems, out value);
                value = value.TrimEnd('/');
                return ok;
            },
            Text.Write,
            Text.Show);

        public static readonly Codec<EventSource> EventSources = Names(
            ("onvif_profile_t", EventSource.OnvifProfileT),
            ("onvif_profile_m", EventSource.OnvifProfileM),
            ("server_motion", EventSource.ServerMotion),
            ("server_analytics", EventSource.ServerAnalytics));

        public static readonly Codec<LogSeverity> LogSeverities = Names(
            ("trace", LogSeverity.Trace),
            ("debug", LogSeverity.Debug),
            ("information", LogSeverity.Information),
            ("warning", LogSeverity.Warning),
            ("error", LogSeverity.Error),
            ("critical", LogSeverity.Critical),
            ("none", LogSeverity.None));

        /// <summary>A number of days, or the word "indefinite".</summary>
        public static readonly Codec<UnknownFaceRetention> UnknownFaces = new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out UnknownFaceRetention value) =>
            {
                value = default;
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int days))
                {
                    value = UnknownFaceRetention.OfDays(days);
                    return true;
                }

                if (element.ValueKind == JsonValueKind.String && element.GetString() == "indefinite")
                {
                    value = UnknownFaceRetention.Indefinite;
                    return true;
                }

                return Wrong(path, "a whole number of days or \"indefinite\"", problems);
            },
            (writer, value) =>
            {
                if (value.IsIndefinite)
                {
                    writer.WriteStringValue("indefinite");
                }
                else
                {
                    writer.WriteNumberValue(value.Days);
                }
            },
            value => value.IsIndefinite ? "indefinite" : (long)value.Days);

        /// <summary>Detector labels; which ones a list may hold is the validator's.</summary>
        public static readonly Codec<IReadOnlyList<string>> Labels = List(Text);


        public static readonly Codec<HardwareDecodeMode> HardwareDecode = Names(
            ("auto", HardwareDecodeMode.Auto),
            ("software", HardwareDecodeMode.Software),
            ("vaapi", HardwareDecodeMode.Vaapi));

        public static readonly Codec<MiddleTierMode> MiddleTier = Names(
            ("auto", MiddleTierMode.Auto),
            ("on", MiddleTierMode.On),
            ("off", MiddleTierMode.Off));

        public static readonly Codec<IReadOnlyList<LogRuleSetting>> LogRules = List(new Codec<LogRuleSetting>(
            ReadLogRule,
            (writer, value) =>
            {
                ArgumentNullException.ThrowIfNull(value);
                writer.WriteStartObject();
                writer.WritePropertyName("level");
                LogSeverities.Write(writer, value.MinimumLevel);
                WriteIfSet(writer, "category_prefix", value.CategoryPrefix);
                WriteIfSet(writer, "attribute_name", value.AttributeName);
                WriteIfSet(writer, "attribute_value", value.AttributeValue);
                writer.WriteEndObject();
            },
            value =>
            {
                var shown = new Dictionary<string, object?> { ["level"] = LogSeverities.Show(value.MinimumLevel) };
                AddIfSet(shown, "category_prefix", value.CategoryPrefix);
                AddIfSet(shown, "attribute_name", value.AttributeName);
                AddIfSet(shown, "attribute_value", value.AttributeValue);
                return shown;
            }));

        private static readonly Codec<IReadOnlyList<OwnPlateSet>> OwnPlateSets = List(new Codec<OwnPlateSet>(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out OwnPlateSet value) =>
            {
                value = null!;
                if (element.ValueKind != JsonValueKind.Object
                    || !element.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String
                    || !element.TryGetProperty("characters", out JsonElement characters) || characters.ValueKind != JsonValueKind.String
                    || element.EnumerateObject().Count() != 2)
                {
                    return Wrong(path, "a set: an object with a name and its characters", problems);
                }

                value = new OwnPlateSet(name.GetString()!, characters.GetString()!);
                return true;
            },
            (writer, value) =>
            {
                writer.WriteStartObject();
                writer.WriteString("name", value.Name);
                writer.WriteString("characters", value.Characters);
                writer.WriteEndObject();
            },
            value => new Dictionary<string, object?> { ["name"] = value.Name, ["characters"] = value.Characters }));

        public static readonly Codec<IReadOnlyList<OwnPlateFormat>> OwnPlateFormats = List(new Codec<OwnPlateFormat>(
            ReadOwnPlateFormat,
            (writer, value) =>
            {
                ArgumentNullException.ThrowIfNull(value);
                writer.WriteStartObject();
                writer.WriteString("id", value.Id);
                writer.WriteString("name", value.Name);
                WriteIfSet(writer, "country", value.Country);
                writer.WriteString("script", value.Script);
                writer.WriteString("mask", value.Mask);
                WriteIfSet(writer, "region", value.Region);
                writer.WritePropertyName("sets");
                OwnPlateSets.Write(writer, value.Sets);
                writer.WriteEndObject();
            },
            value =>
            {
                var shown = new Dictionary<string, object?> { ["id"] = value.Id, ["name"] = value.Name };
                AddIfSet(shown, "country", value.Country);
                shown["script"] = value.Script;
                shown["mask"] = value.Mask;
                AddIfSet(shown, "region", value.Region);
                shown["sets"] = OwnPlateSets.Show(value.Sets);
                return shown;
            }));

        private static Codec<T> Names<T>(params (string Name, T Value)[] names)
            where T : struct, Enum
        {
            string kind = "one of " + string.Join(", ", names.Select(pair => pair.Name));
            string NameOf(T value) => Array.Find(names, pair => EqualityComparer<T>.Default.Equals(pair.Value, value)).Name
                ?? throw new ArgumentException($"{value} is not a value this setting can have.");
            return new Codec<T>(
                (JsonElement element, string path, ICollection<SettingProblem> problems, out T value) =>
                {
                    value = default;
                    if (element.ValueKind == JsonValueKind.String && Array.FindIndex(names, pair => pair.Name == element.GetString()) is >= 0 and int index)
                    {
                        value = names[index].Value;
                        return true;
                    }

                    return Wrong(path, kind, problems);
                },
                (writer, value) => writer.WriteStringValue(NameOf(value)),
                NameOf);
        }

        /// <summary>An array of values. Every entry that is a problem is reported, with its index.</summary>
        private static Codec<IReadOnlyList<T>> List<T>(Codec<T> entry) => new(
            (JsonElement element, string path, ICollection<SettingProblem> problems, out IReadOnlyList<T> value) =>
            {
                value = [];
                if (element.ValueKind != JsonValueKind.Array)
                {
                    return Wrong(path, "a list", problems);
                }

                var entries = new List<T>();
                bool ok = true;
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (entry.Read(item, Indexed(path, index), problems, out T read))
                    {
                        entries.Add(read);
                    }
                    else
                    {
                        ok = false;
                    }

                    index++;
                }

                value = entries;
                return ok;
            },
            (writer, value) =>
            {
                writer.WriteStartArray();
                foreach (T item in value)
                {
                    entry.Write(writer, item);
                }

                writer.WriteEndArray();
            },
            value => value.Select(entry.Show).ToList());

        private static bool ReadLogRule(JsonElement element, string path, ICollection<SettingProblem> problems, out LogRuleSetting value)
        {
            value = null!;
            if (element.ValueKind != JsonValueKind.Object)
            {
                return Wrong(path, "an object with a level", problems);
            }

            LogSeverity? level = null;
            string? categoryPrefix = null;
            string? attributeName = null;
            string? attributeValue = null;
            bool ok = Members(element, path, problems, member =>
            {
                string at = $"{path}.{member.Name}";
                if (member.Name == "level")
                {
                    if (!LogSeverities.Read(member.Value, at, problems, out LogSeverity read))
                    {
                        return false;
                    }

                    level = read;
                    return true;
                }

                if (member.Name is not ("category_prefix" or "attribute_name" or "attribute_value"))
                {
                    return false;
                }

                string? text = null;
                if (member.Value.ValueKind != JsonValueKind.Null && !Text.Read(member.Value, at, problems, out text))
                {
                    return false;
                }

                switch (member.Name)
                {
                    case "category_prefix":
                        categoryPrefix = text;
                        break;
                    case "attribute_name":
                        attributeName = text;
                        break;
                    default:
                        attributeValue = text;
                        break;
                }

                return true;
            });
            if (level is null && ok)
            {
                problems.Add(new SettingProblem($"{path}.level", $"{path}.level is required."));
                ok = false;
            }

            if (ok)
            {
                value = new LogRuleSetting(level!.Value, categoryPrefix, attributeName, attributeValue);
            }

            return ok;
        }

        /// <summary>
        /// An own plate format: <c>{"id", "name", "country"?, "script", "mask", "region"?, "sets": [{"name", "characters"}]}</c>, shown the
        /// same (what the plates module reads, <c>PlateFormats.Own</c>). Its rules are the validator's.
        /// </summary>
        private static bool ReadOwnPlateFormat(JsonElement element, string path, ICollection<SettingProblem> problems, out OwnPlateFormat value)
        {
            value = null!;
            if (element.ValueKind != JsonValueKind.Object)
            {
                return Wrong(path, "an object with an id, a name, a script, a mask and sets", problems);
            }

            var texts = new Dictionary<string, string?>(StringComparer.Ordinal);
            IReadOnlyList<OwnPlateSet>? sets = null;
            bool ok = Members(element, path, problems, member =>
            {
                string at = $"{path}.{member.Name}";
                if (member.Name == "sets")
                {
                    if (!OwnPlateSets.Read(member.Value, at, problems, out IReadOnlyList<OwnPlateSet> read))
                    {
                        return false;
                    }

                    sets = read;
                    return true;
                }

                if (member.Name is not ("id" or "name" or "country" or "script" or "mask" or "region"))
                {
                    return false;
                }

                string? text = null;
                bool optional = member.Name is "country" or "region";
                if (!(optional && member.Value.ValueKind == JsonValueKind.Null) && !Text.Read(member.Value, at, problems, out text))
                {
                    return false;
                }

                texts[member.Name] = text;
                return true;
            });
            foreach (string required in (string[])["id", "name", "script", "mask"])
            {
                if (ok && !texts.ContainsKey(required))
                {
                    problems.Add(new SettingProblem($"{path}.{required}", $"{path}.{required} is required."));
                    ok = false;
                }
            }

            if (ok)
            {
                value = new OwnPlateFormat(
                    texts["id"]!, texts["name"]!, texts.GetValueOrDefault("country"), texts["script"]!, texts["mask"]!, texts.GetValueOrDefault("region"), sets ?? []);
            }

            return ok;
        }

        /// <summary>
        /// Visits the members of an object once each. A member the visitor returns false for without
        /// having added a problem is a member the object does not have.
        /// </summary>
        private static bool Members(JsonElement element, string path, ICollection<SettingProblem> problems, Func<JsonProperty, bool> visit)
        {
            bool ok = true;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty member in element.EnumerateObject())
            {
                string at = $"{path}.{member.Name}";
                if (!seen.Add(member.Name))
                {
                    problems.Add(new SettingProblem(at, $"{at} appears twice."));
                    ok = false;
                    continue;
                }

                int before = problems.Count;
                if (!visit(member))
                {
                    if (problems.Count == before)
                    {
                        problems.Add(new SettingProblem(at, $"{at} is not a member of {path}."));
                    }

                    ok = false;
                }
            }

            return ok;
        }

        private static void WriteIfSet(Utf8JsonWriter writer, string name, string? value)
        {
            if (value is not null)
            {
                writer.WriteString(name, value);
            }
        }

        private static void AddIfSet(Dictionary<string, object?> shown, string name, string? value)
        {
            if (value is not null)
            {
                shown[name] = value;
            }
        }
    }

    /// <summary>One setting: how to read it into a layer, write it from a layer and show its effective value.</summary>
    private abstract class Binding(string path)
    {
        public string Path { get; } = path;

        /// <summary>True when a JSON null says "no value here" rather than "inherit".</summary>
        public virtual bool HasNoValueState => false;

        /// <summary>The layer with the setting read from <paramref name="element"/> (never null JSON), or null with the problems added.</summary>
        public abstract SettingsLayer? Read(SettingsLayer layer, JsonElement element, ICollection<SettingProblem> problems);

        /// <summary>The layer after a JSON null: the setting is inherited, or, for an optional one, unset here.</summary>
        public abstract SettingsLayer ReadNull(SettingsLayer layer);

        public abstract SettingsLayer Clear(SettingsLayer layer);

        public abstract void Write(SettingsLayer layer, Utf8JsonWriter writer);

        public abstract object? Effective(EffectiveSettings settings);
    }

    private sealed class Plain<T>(
        string path,
        Func<SettingsLayer, T?> get,
        Func<SettingsLayer, T?, SettingsLayer> set,
        Codec<T> codec,
        Func<EffectiveSettings, T?> effective) : Binding(path)
        where T : struct
    {
        public override SettingsLayer? Read(SettingsLayer layer, JsonElement element, ICollection<SettingProblem> problems) =>
            codec.Read(element, Path, problems, out T value) ? set(layer, value) : null;

        public override SettingsLayer ReadNull(SettingsLayer layer) => Clear(layer);

        public override SettingsLayer Clear(SettingsLayer layer) => set(layer, null);

        public override void Write(SettingsLayer layer, Utf8JsonWriter writer)
        {
            if (get(layer) is T value)
            {
                writer.WritePropertyName(Path);
                codec.Write(writer, value);
            }
        }

        // Null only for a setting with no default (the PTZ view shares, unset until a camera is calibrated).
        public override object? Effective(EffectiveSettings settings) => effective(settings) is T value ? codec.Show(value) : null;
    }

    /// <summary>One path of the event-recording family (<see cref="EventRecordPaths"/>): an entry of <see cref="SettingsLayer.EventRecording"/>.</summary>
    private sealed class EventRecordEntry(string path) : Binding(path)
    {
        public override SettingsLayer? Read(SettingsLayer layer, JsonElement element, ICollection<SettingProblem> problems) =>
            Kinds.Boolean.Read(element, Path, problems, out bool on)
                ? layer with { EventRecording = new Dictionary<string, bool>(layer.EventRecording ?? new Dictionary<string, bool>(), StringComparer.Ordinal) { [Path] = on } }
                : null;

        public override SettingsLayer ReadNull(SettingsLayer layer) => Clear(layer);

        public override SettingsLayer Clear(SettingsLayer layer)
        {
            if (layer.EventRecording is null || !layer.EventRecording.ContainsKey(Path))
            {
                return layer;
            }

            Dictionary<string, bool> rest = layer.EventRecording.Where(entry => entry.Key != Path).ToDictionary(StringComparer.Ordinal);
            return layer with { EventRecording = rest.Count > 0 ? rest : null };
        }

        // The family is written as a whole, after the catalog's settings (ToJson).
        public override void Write(SettingsLayer layer, Utf8JsonWriter writer)
        {
            if (layer.EventRecording is not null && layer.EventRecording.TryGetValue(Path, out bool on))
            {
                writer.WritePropertyName(Path);
                writer.WriteBooleanValue(on);
            }
        }

        public override object? Effective(EffectiveSettings settings) => settings.RecordsEvent(Path);
    }

    private sealed class Optional<T>(
        string path,
        Func<SettingsLayer, OptionalValue<T>?> get,
        Func<SettingsLayer, OptionalValue<T>?, SettingsLayer> set,
        Codec<T> codec,
        Func<EffectiveSettings, T?> effective) : Binding(path)
        where T : struct
    {
        public override bool HasNoValueState => true;

        public override SettingsLayer? Read(SettingsLayer layer, JsonElement element, ICollection<SettingProblem> problems) =>
            codec.Read(element, Path, problems, out T value) ? set(layer, new OptionalValue<T>(value)) : null;

        public override SettingsLayer ReadNull(SettingsLayer layer) => set(layer, OptionalValue.Unset<T>());

        public override SettingsLayer Clear(SettingsLayer layer) => set(layer, null);

        public override void Write(SettingsLayer layer, Utf8JsonWriter writer)
        {
            if (get(layer) is not OptionalValue<T> state)
            {
                return;
            }

            writer.WritePropertyName(Path);
            if (state.Value is T value)
            {
                codec.Write(writer, value);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        public override object? Effective(EffectiveSettings settings) => effective(settings) is T value ? codec.Show(value) : null;
    }

    private sealed class Reference<T>(
        string path,
        Func<SettingsLayer, T?> get,
        Func<SettingsLayer, T?, SettingsLayer> set,
        Codec<T> codec,
        Func<EffectiveSettings, T?> effective) : Binding(path)
        where T : class
    {
        public override SettingsLayer? Read(SettingsLayer layer, JsonElement element, ICollection<SettingProblem> problems) =>
            codec.Read(element, Path, problems, out T value) ? set(layer, value) : null;

        public override SettingsLayer ReadNull(SettingsLayer layer) => Clear(layer);

        public override SettingsLayer Clear(SettingsLayer layer) => set(layer, null);

        public override void Write(SettingsLayer layer, Utf8JsonWriter writer)
        {
            if (get(layer) is { } value)
            {
                writer.WritePropertyName(Path);
                codec.Write(writer, value);
            }
        }

        public override object? Effective(EffectiveSettings settings) => effective(settings) is { } value ? codec.Show(value) : null;
    }
}
