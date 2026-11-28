namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// Where an effective value came from: the layer, and the path of the setting that
/// supplied it.
/// </summary>
public readonly record struct SettingSource(SettingLayer Layer, string Path);

/// <summary>
/// One camera's effective settings and the source of every setting, keyed by path.
/// A setting whose source is an earlier layer than the one being edited is inherited;
/// "reset to inherited" removes the value from the layer named here.
/// </summary>
public sealed record ResolvedSettings(
    EffectiveSettings Settings,
    IReadOnlyDictionary<string, SettingSource> Sources);

/// <summary>
/// Resolves the setting layers into one effective config for a camera. A pure
/// function: the same layers always give the same result, and nothing is read from
/// outside the arguments.
/// </summary>
public static class SettingsResolver
{
    /// <summary>
    /// Applies the layers in order: defaults, global, the camera's overrides, the
    /// active mode's overrides for that camera. A later layer wins. Which mode is
    /// active is not decided here; see <see cref="Modes.Active"/>.
    ///
    /// Choices:
    /// <list type="bullet">
    /// <item>A value stored at a layer the setting does not belong to (a segment length
    /// on a camera, a retention number in a mode) is ignored here; the validator reports
    /// it before it is saved.</item>
    /// <item>An optional setting (event days, the two byte limits) that no layer sets
    /// stays unset. A later layer returns it to unset with <see cref="OptionalValue.Unset{T}"/>,
    /// which is a statement of its own and not the same as leaving the setting out.</item>
    /// </list>
    /// </summary>
    public static ResolvedSettings Resolve(
        EffectiveSettings defaults,
        SettingsLayer global,
        SettingsLayer? camera = null,
        SettingsLayer? mode = null)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(global);

        var pass = new Pass(global, camera, mode);

        var settings = new EffectiveSettings
        {
            Mode = pass.Value(SettingCatalog.Mode, layer => layer.Mode, defaults.Mode),
            Streams = pass.Value(SettingCatalog.Streams, layer => layer.Streams, defaults.Streams),
            Audio = pass.Value(SettingCatalog.Audio, layer => layer.Audio, defaults.Audio),
            PreferVideoCodecs = pass.Reference(SettingCatalog.PreferVideoCodecs, layer => layer.PreferVideoCodecs, defaults.PreferVideoCodecs) ?? defaults.PreferVideoCodecs,
            PreferAudioCodecs = pass.Reference(SettingCatalog.PreferAudioCodecs, layer => layer.PreferAudioCodecs, defaults.PreferAudioCodecs) ?? defaults.PreferAudioCodecs,
            TalkVolume = pass.Value(SettingCatalog.TalkVolume, layer => layer.TalkVolume, defaults.TalkVolume),
            AudioRetentionDays = pass.Optional(SettingCatalog.AudioRetentionDays, layer => layer.AudioRetentionDays, defaults.AudioRetentionDays),
            SegmentLength = pass.Value(SettingCatalog.SegmentLength, layer => layer.SegmentLength, defaults.SegmentLength),
            PreRoll = pass.Value(SettingCatalog.PreRoll, layer => layer.PreRoll, defaults.PreRoll),
            PostRoll = pass.Value(SettingCatalog.PostRoll, layer => layer.PostRoll, defaults.PostRoll),
            HoldWindow = pass.Value(SettingCatalog.HoldWindow, layer => layer.HoldWindow, defaults.HoldWindow),
            MaxEventDuration = pass.Value(SettingCatalog.MaxEventDuration, layer => layer.MaxEventDuration, defaults.MaxEventDuration),
            RetentionTotalDays = pass.Value(SettingCatalog.RetentionTotalDays, layer => layer.RetentionTotalDays, defaults.RetentionTotalDays),
            RetentionTiered = pass.Value(SettingCatalog.RetentionTiered, layer => layer.RetentionTiered, defaults.RetentionTiered),
            RetentionHighQualityDays = pass.Value(SettingCatalog.RetentionHighQualityDays, layer => layer.RetentionHighQualityDays, defaults.RetentionHighQualityDays),
            SpaceLimitPercent = pass.Value(SettingCatalog.SpaceLimitPercent, layer => layer.SpaceLimitPercent, defaults.SpaceLimitPercent),
            SpaceLimitBytes = pass.Optional(SettingCatalog.SpaceLimitBytes, layer => layer.SpaceLimitBytes, defaults.SpaceLimitBytes),
            WriteQueueBudgetBytes = pass.Optional(SettingCatalog.WriteQueueBudgetBytes, layer => layer.WriteQueueBudgetBytes, defaults.WriteQueueBudgetBytes),
            SlowDiskPriority = pass.Value(SettingCatalog.SlowDiskPriority, layer => layer.SlowDiskPriority, defaults.SlowDiskPriority),
            LockedShareWarningPercent = pass.Value(SettingCatalog.LockedShareWarningPercent, layer => layer.LockedShareWarningPercent, defaults.LockedShareWarningPercent),
            MainSilenceTimeout = pass.Value(SettingCatalog.MainSilenceTimeout, layer => layer.MainSilenceTimeout, defaults.MainSilenceTimeout),
            SubSilenceTimeout = pass.Value(SettingCatalog.SubSilenceTimeout, layer => layer.SubSilenceTimeout, defaults.SubSilenceTimeout),
            LogRules = pass.Reference(SettingCatalog.LogRules, layer => layer.LogRules, defaults.LogRules) ?? [],
            FaceRecognition = pass.Value(SettingCatalog.FaceRecognition, layer => layer.FaceRecognition, defaults.FaceRecognition),
            Jurisdiction = pass.Reference(SettingCatalog.Jurisdiction, layer => layer.Jurisdiction, defaults.Jurisdiction) ?? "none",
            UnknownFaceRetention = pass.Value(SettingCatalog.UnknownFaceDays, layer => layer.UnknownFaceRetention, defaults.UnknownFaceRetention),
            TlsTrust = pass.Value(SettingCatalog.TlsTrust, layer => layer.TlsTrust, defaults.TlsTrust),
            Multicast = pass.Value(SettingCatalog.Multicast, layer => layer.Multicast, defaults.Multicast),
            NetworkScan = pass.Value(SettingCatalog.NetworkScan, layer => layer.NetworkScan, defaults.NetworkScan),
            RetentionStrategy = pass.Value(SettingCatalog.RetentionStrategy, layer => layer.RetentionStrategy, defaults.RetentionStrategy),
            RetentionHighQualityShare = pass.Value(SettingCatalog.RetentionHighQualityShare, layer => layer.RetentionHighQualityShare, defaults.RetentionHighQualityShare),
            RetentionMaxDays = pass.Optional(SettingCatalog.RetentionMaxDays, layer => layer.RetentionMaxDays, defaults.RetentionMaxDays),
            RetentionCapRegularHq = pass.Optional(SettingCatalog.RetentionCapRegularHq, layer => layer.RetentionCapRegularHq, defaults.RetentionCapRegularHq),
            RetentionCapRegularLq = pass.Optional(SettingCatalog.RetentionCapRegularLq, layer => layer.RetentionCapRegularLq, defaults.RetentionCapRegularLq),
            RetentionCapEventHq = pass.Optional(SettingCatalog.RetentionCapEventHq, layer => layer.RetentionCapEventHq, defaults.RetentionCapEventHq),
            RetentionCapEventLq = pass.Optional(SettingCatalog.RetentionCapEventLq, layer => layer.RetentionCapEventLq, defaults.RetentionCapEventLq),
            RetentionEventMode = pass.Value(SettingCatalog.RetentionEventMode, layer => layer.RetentionEventMode, defaults.RetentionEventMode),
            RetentionEventHqDays = pass.Value(SettingCatalog.RetentionEventHqDays, layer => layer.RetentionEventHqDays, defaults.RetentionEventHqDays),
            RetentionEventLqDays = pass.Value(SettingCatalog.RetentionEventLqDays, layer => layer.RetentionEventLqDays, defaults.RetentionEventLqDays),
            RetentionEventSpacePercent = pass.Value(SettingCatalog.RetentionEventSpacePercent, layer => layer.RetentionEventSpacePercent, defaults.RetentionEventSpacePercent),
            RetentionEventQuality = pass.Value(SettingCatalog.RetentionEventQuality, layer => layer.RetentionEventQuality, defaults.RetentionEventQuality),
            RetentionEventQualityOwn = pass.Value(SettingCatalog.RetentionEventQualityOwn, layer => layer.RetentionEventQualityOwn, defaults.RetentionEventQualityOwn),
            RetentionEventHqShare = pass.Value(SettingCatalog.RetentionEventHqShare, layer => layer.RetentionEventHqShare, defaults.RetentionEventHqShare),
            RetentionCameraSharing = pass.Value(SettingCatalog.RetentionCameraSharing, layer => layer.RetentionCameraSharing, defaults.RetentionCameraSharing),
            RetentionQualitySplit = pass.Value(SettingCatalog.RetentionQualitySplit, layer => layer.RetentionQualitySplit, defaults.RetentionQualitySplit),
            NetworkScanRange = pass.Reference(SettingCatalog.NetworkScanRange, layer => layer.NetworkScanRange, defaults.NetworkScanRange) ?? string.Empty,
            SeamlessTiles = pass.Value(SettingCatalog.SeamlessTiles, layer => layer.SeamlessTiles, defaults.SeamlessTiles),
            LiveQuality = pass.Value(SettingCatalog.LiveQuality, layer => layer.LiveQuality, defaults.LiveQuality),
            LiveLabels = pass.Value(SettingCatalog.LiveLabels, layer => layer.LiveLabels, defaults.LiveLabels),
            DimWhenCatchingUp = pass.Value(SettingCatalog.DimWhenCatchingUp, layer => layer.DimWhenCatchingUp, defaults.DimWhenCatchingUp),
            ThumbnailsFollowPlayback = pass.Value(SettingCatalog.ThumbnailsFollowPlayback, layer => layer.ThumbnailsFollowPlayback, defaults.ThumbnailsFollowPlayback),
            LiveFit = pass.Value(SettingCatalog.LiveFit, layer => layer.LiveFit, defaults.LiveFit),
            PtzEnabled = pass.Value(SettingCatalog.PtzEnabled, layer => layer.PtzEnabled, defaults.PtzEnabled),
            PtzReturnHomeAfter = pass.Value(SettingCatalog.PtzReturnHomeAfter, layer => layer.PtzReturnHomeAfter, defaults.PtzReturnHomeAfter),
            PtzSwapAxes = pass.Value(SettingCatalog.PtzSwapAxes, layer => layer.PtzSwapAxes, defaults.PtzSwapAxes),
            PtzInvertPan = pass.Value(SettingCatalog.PtzInvertPan, layer => layer.PtzInvertPan, defaults.PtzInvertPan),
            PtzInvertTilt = pass.Value(SettingCatalog.PtzInvertTilt, layer => layer.PtzInvertTilt, defaults.PtzInvertTilt),
            PtzPad = pass.Value(SettingCatalog.PtzPad, layer => layer.PtzPad, defaults.PtzPad),
            PtzButtonSpeed = pass.Value(SettingCatalog.PtzButtonSpeed, layer => layer.PtzButtonSpeed, defaults.PtzButtonSpeed),
            PtzMoveMode = pass.Value(SettingCatalog.PtzMoveMode, layer => layer.PtzMoveMode, defaults.PtzMoveMode),
            PtzViewPanShare = pass.Given(SettingCatalog.PtzViewPanShare, layer => layer.PtzViewPanShare, defaults.PtzViewPanShare),
            PtzViewTiltShare = pass.Given(SettingCatalog.PtzViewTiltShare, layer => layer.PtzViewTiltShare, defaults.PtzViewTiltShare),
            Timestamps = pass.Value(SettingCatalog.Timestamps, layer => layer.Timestamps, defaults.Timestamps),
            StreamDownAfter = pass.Value(SettingCatalog.HealthStreamDownAfter, layer => layer.StreamDownAfter, defaults.StreamDownAfter),
            FlapCount = pass.Value(SettingCatalog.HealthFlapCount, layer => layer.FlapCount, defaults.FlapCount),
            FlapWindow = pass.Value(SettingCatalog.HealthFlapWindow, layer => layer.FlapWindow, defaults.FlapWindow),
            LostMinutesPerHour = pass.Value(SettingCatalog.HealthLostMinutesPerHour, layer => layer.LostMinutesPerHour, defaults.LostMinutesPerHour),
            GroupCount = pass.Value(SettingCatalog.HealthGroupCount, layer => layer.GroupCount, defaults.GroupCount),
            GroupWindow = pass.Value(SettingCatalog.HealthGroupWindow, layer => layer.GroupWindow, defaults.GroupWindow),
            MergeWithin = pass.Value(SettingCatalog.HealthMergeWithin, layer => layer.MergeWithin, defaults.MergeWithin),
            PublicUrl = PublicUrlOf(pass.Reference(SettingCatalog.PublicUrl, layer => layer.PublicUrl, null)) ?? defaults.PublicUrl,
            LogsAuditDays = pass.Value(SettingCatalog.LogsAuditDays, layer => layer.LogsAuditDays, defaults.LogsAuditDays),
            LogsEventDays = pass.Value(SettingCatalog.LogsEventDays, layer => layer.LogsEventDays, defaults.LogsEventDays),
            SessionIdleLimit = pass.Value(SettingCatalog.SessionIdleLimit, layer => layer.SessionIdleLimit, defaults.SessionIdleLimit),
            SessionLongest = pass.Value(SettingCatalog.SessionLongest, layer => layer.SessionLongest, defaults.SessionLongest),
            ClockSync = pass.Value(SettingCatalog.ClockSync, layer => layer.ClockSync, defaults.ClockSync),
            ClockNtpServer = pass.Reference(SettingCatalog.ClockNtpServer, layer => layer.ClockNtpServer, defaults.ClockNtpServer),
            TimeZone = SettingTimeZones.Find(pass.Reference(SettingCatalog.TimeZone, layer => layer.TimeZone, null)) ?? defaults.TimeZone,
            TimeClockFormat = pass.Value(SettingCatalog.TimeClockFormat, layer => layer.TimeClockFormat, defaults.TimeClockFormat),
            TimeDateFormat = pass.Value(SettingCatalog.TimeDateFormat, layer => layer.TimeDateFormat, defaults.TimeDateFormat),
            DetectionEnabled = pass.Value(SettingCatalog.DetectionEnabled, layer => layer.DetectionEnabled, defaults.DetectionEnabled),
            DetectionWake = pass.Reference(SettingCatalog.DetectionWake, layer => layer.DetectionWake, defaults.DetectionWake) ?? defaults.DetectionWake,
            MotionSensitivity = pass.Value(SettingCatalog.MotionSensitivity, layer => layer.MotionSensitivity, defaults.MotionSensitivity),
            MotionEventSensitivity = pass.Value(SettingCatalog.MotionEventSensitivity, layer => layer.MotionEventSensitivity, defaults.MotionEventSensitivity),
            DetectionRateFps = pass.Value(SettingCatalog.DetectionRateFps, layer => layer.DetectionRateFps, defaults.DetectionRateFps),
            DetectionLabels = pass.Reference(SettingCatalog.DetectionLabels, layer => layer.DetectionLabels, defaults.DetectionLabels) ?? defaults.DetectionLabels,
            DetectionMinScore = pass.Value(SettingCatalog.DetectionMinScore, layer => layer.DetectionMinScore, defaults.DetectionMinScore),
            DetectionMinBoxHeight = pass.Value(SettingCatalog.DetectionMinBoxHeight, layer => layer.DetectionMinBoxHeight, defaults.DetectionMinBoxHeight),
            MotionLookbackSeconds = pass.Value(SettingCatalog.MotionLookbackSeconds, layer => layer.MotionLookbackSeconds, defaults.MotionLookbackSeconds),
            PtzAwayAlerts = pass.Value(SettingCatalog.PtzAwayAlerts, layer => layer.PtzAwayAlerts, defaults.PtzAwayAlerts),
            DetectionRecheckSkipped = pass.Value(SettingCatalog.DetectionRecheckSkipped, layer => layer.DetectionRecheckSkipped, defaults.DetectionRecheckSkipped),
            HardwareDecode = pass.Value(SettingCatalog.HardwareDecode, layer => layer.HardwareDecode, defaults.HardwareDecode),
            DetectionModel = pass.Reference(SettingCatalog.DetectionModel, layer => layer.DetectionModel, defaults.DetectionModel) ?? defaults.DetectionModel,
            NotificationBreakTime = pass.Value(SettingCatalog.NotificationBreakTime, layer => layer.NotificationBreakTime, defaults.NotificationBreakTime),
            Plates = pass.Value(SettingCatalog.Plates, layer => layer.Plates, defaults.Plates),
            PlateMinConfidence = pass.Value(SettingCatalog.PlateMinConfidence, layer => layer.PlateMinConfidence, defaults.PlateMinConfidence),
            PlateMinHeight = pass.Value(SettingCatalog.PlateMinHeight, layer => layer.PlateMinHeight, defaults.PlateMinHeight),
            PlateFormats = pass.Reference(SettingCatalog.PlateFormats, layer => layer.PlateFormats, defaults.PlateFormats) ?? defaults.PlateFormats,
            PlateOwnFormats = pass.Reference(SettingCatalog.PlateOwnFormats, layer => layer.PlateOwnFormats, defaults.PlateOwnFormats) ?? [],
            Tier2HourlySeconds = pass.Value(SettingCatalog.Tier2HourlySeconds, layer => layer.Tier2HourlySeconds, defaults.Tier2HourlySeconds),
            OvernightFrom = pass.Reference(SettingCatalog.OvernightFrom, layer => layer.OvernightFrom, defaults.OvernightFrom) ?? defaults.OvernightFrom,
            OvernightTo = pass.Reference(SettingCatalog.OvernightTo, layer => layer.OvernightTo, defaults.OvernightTo) ?? defaults.OvernightTo,
            OvernightSeconds = pass.Value(SettingCatalog.OvernightSeconds, layer => layer.OvernightSeconds, defaults.OvernightSeconds),
            EventLeadIn = pass.Value(SettingCatalog.EventLeadIn, layer => layer.EventLeadIn, defaults.EventLeadIn),
            ReplayMax = pass.Value(SettingCatalog.ReplayMaxSeconds, layer => layer.ReplayMax, defaults.ReplayMax),
            ReplayPreroll = pass.Value(SettingCatalog.ReplayPrerollSeconds, layer => layer.ReplayPreroll, defaults.ReplayPreroll),
            ReplayLiveImpactPercent = pass.Value(SettingCatalog.ReplayLiveImpactPercent, layer => layer.ReplayLiveImpactPercent, defaults.ReplayLiveImpactPercent),
            FaceMatchThreshold = pass.Value(SettingCatalog.FaceMatchThreshold, layer => layer.FaceMatchThreshold, defaults.FaceMatchThreshold),
            FaceMinSize = pass.Value(SettingCatalog.FaceMinSize, layer => layer.FaceMinSize, defaults.FaceMinSize),
            FaceMiddleTier = pass.Value(SettingCatalog.FaceMiddleTier, layer => layer.FaceMiddleTier, defaults.FaceMiddleTier),
            FaceEmbeddingDays = pass.Value(SettingCatalog.FaceEmbeddingDays, layer => layer.FaceEmbeddingDays, defaults.FaceEmbeddingDays),
            FaceListCooldown = pass.Value(SettingCatalog.FaceListCooldown, layer => layer.FaceListCooldown, defaults.FaceListCooldown),
            FaceHighMargin = pass.Value(SettingCatalog.FaceHighMargin, layer => layer.FaceHighMargin, defaults.FaceHighMargin),
            DetectionKeepWeak = pass.Value(SettingCatalog.DetectionKeepWeak, layer => layer.DetectionKeepWeak, defaults.DetectionKeepWeak),
            DetectionWeakFloor = pass.Value(SettingCatalog.DetectionWeakFloor, layer => layer.DetectionWeakFloor, defaults.DetectionWeakFloor),
            DetectionWeakDays = pass.Value(SettingCatalog.DetectionWeakDays, layer => layer.DetectionWeakDays, defaults.DetectionWeakDays),
            AutotrackEnabled = pass.Value(SettingCatalog.AutotrackEnabled, layer => layer.AutotrackEnabled, defaults.AutotrackEnabled),
            AutotrackMoveMode = pass.Value(SettingCatalog.AutotrackMoveMode, layer => layer.AutotrackMoveMode, defaults.AutotrackMoveMode),
            AutotrackAim = pass.Value(SettingCatalog.AutotrackAim, layer => layer.AutotrackAim, defaults.AutotrackAim),
            AutotrackDeadZone = pass.Value(SettingCatalog.AutotrackDeadZone, layer => layer.AutotrackDeadZone, defaults.AutotrackDeadZone),
            AutotrackLostAfter = pass.Value(SettingCatalog.AutotrackLostAfter, layer => layer.AutotrackLostAfter, defaults.AutotrackLostAfter),
            AutotrackCooldown = pass.Value(SettingCatalog.AutotrackCooldown, layer => layer.AutotrackCooldown, defaults.AutotrackCooldown),
            AutotrackMaxDuration = pass.Value(SettingCatalog.AutotrackMaxDuration, layer => layer.AutotrackMaxDuration, defaults.AutotrackMaxDuration),
            AutotrackReturnPreset = pass.Reference(SettingCatalog.AutotrackReturnPreset, layer => layer.AutotrackReturnPreset, defaults.AutotrackReturnPreset),
            AutotrackZoom = pass.Value(SettingCatalog.AutotrackZoom, layer => layer.AutotrackZoom, defaults.AutotrackZoom),
            AutotrackPreferPeople = pass.Value(SettingCatalog.AutotrackPreferPeople, layer => layer.AutotrackPreferPeople, defaults.AutotrackPreferPeople),
            AutotrackFollowEverything = pass.Value(SettingCatalog.AutotrackFollowEverything, layer => layer.AutotrackFollowEverything, defaults.AutotrackFollowEverything),
            SmartSearch = pass.Value(SettingCatalog.SmartSearch, layer => layer.SmartSearch, defaults.SmartSearch),
            SmartSearchSceneInterval = pass.Value(SettingCatalog.SmartSearchSceneInterval, layer => layer.SmartSearchSceneInterval, defaults.SmartSearchSceneInterval),
            SmartSearchSceneEventGap = pass.Value(SettingCatalog.SmartSearchSceneEventGap, layer => layer.SmartSearchSceneEventGap, defaults.SmartSearchSceneEventGap),
            SmartSearchSceneChange = pass.Value(SettingCatalog.SmartSearchSceneChange, layer => layer.SmartSearchSceneChange, defaults.SmartSearchSceneChange),
            SmartSearchMinConfidence = pass.Value(SettingCatalog.SmartSearchMinConfidence, layer => layer.SmartSearchMinConfidence, defaults.SmartSearchMinConfidence),
            SmartSearchVectorDays = pass.Value(SettingCatalog.SmartSearchVectorDays, layer => layer.SmartSearchVectorDays, defaults.SmartSearchVectorDays),
            SmartSearchModel = pass.Reference(SettingCatalog.SmartSearchModel, layer => layer.SmartSearchModel, defaults.SmartSearchModel) ?? string.Empty,
            UpdatesCheck = pass.Value(SettingCatalog.UpdatesCheck, layer => layer.UpdatesCheck, defaults.UpdatesCheck),
            UpdatesChannel = pass.Value(SettingCatalog.UpdatesChannel, layer => layer.UpdatesChannel, defaults.UpdatesChannel),
            UpdatesCheckInterval = pass.Value(SettingCatalog.UpdatesCheckInterval, layer => layer.UpdatesCheckInterval, defaults.UpdatesCheckInterval),
            UpdatesAuto = pass.Value(SettingCatalog.UpdatesAuto, layer => layer.UpdatesAuto, defaults.UpdatesAuto),
            UpdatesWindow = pass.Reference(SettingCatalog.UpdatesWindow, layer => layer.UpdatesWindow, defaults.UpdatesWindow) ?? defaults.UpdatesWindow,
            UpdatesMinAgeDays = pass.Value(SettingCatalog.UpdatesMinAgeDays, layer => layer.UpdatesMinAgeDays, defaults.UpdatesMinAgeDays),
            EventRecording = pass.Entries(SettingCatalog.EventRecord, layer => layer.EventRecording, defaults.EventRecording),
        };

        return new ResolvedSettings(settings, pass.Sources.AsReadOnly());
    }

    /// <summary>The address as a URI, or null when there is none or it is not one (the validator refuses those before a save).</summary>
    private static Uri? PublicUrlOf(string? text) =>
        text is not null && Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) ? uri : null;

    /// <summary>One resolution: the layers, latest first, and the sources found so far.</summary>
    private sealed class Pass(SettingsLayer global, SettingsLayer? camera, SettingsLayer? mode)
    {
        private readonly (SettingLayer Level, SettingsLayer? Values)[] _layers =
        [
            (SettingLayer.Mode, mode),
            (SettingLayer.Camera, camera),
            (SettingLayer.Global, global),
        ];

        public Dictionary<string, SettingSource> Sources { get; } = new(StringComparer.Ordinal);

        /// <summary>A setting that always has a value.</summary>
        public T Value<T>(SettingInfo info, Func<SettingsLayer, T?> read, T fallback)
            where T : struct
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is T found)
                {
                    Sources[info.Path] = new SettingSource(level, info.Path);
                    return found;
                }
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }

        /// <summary>A setting with no value until a layer gives one (the PTZ view shares): a layer can set it or leave it out, never say "unset here".</summary>
        public T? Given<T>(SettingInfo info, Func<SettingsLayer, T?> read, T? fallback)
            where T : struct
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is T found)
                {
                    Sources[info.Path] = new SettingSource(level, info.Path);
                    return found;
                }
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }

        /// <summary>
        /// A setting that may have no value. The latest layer that says anything wins,
        /// and "unset here" is something to say: it gives no value, and that layer is the source.
        /// </summary>
        public T? Optional<T>(SettingInfo info, Func<SettingsLayer, OptionalValue<T>?> read, T? fallback)
            where T : struct
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is OptionalValue<T> found)
                {
                    Sources[info.Path] = new SettingSource(level, info.Path);
                    return found.Value;
                }
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }

        /// <summary>
        /// A family of settings with a path per entry (<see cref="EventRecordPaths"/>): each entry is resolved on its own, the latest
        /// layer that sets it winning, and has a source of its own. A path that is not one of the family's is left out.
        /// </summary>
        public Dictionary<string, bool> Entries(SettingInfo info, Func<SettingsLayer, IReadOnlyDictionary<string, bool>?> read, IReadOnlyDictionary<string, bool> fallback)
        {
            var resolved = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach ((string path, bool on) in fallback)
            {
                resolved[path] = on;
                Sources[path] = new SettingSource(SettingLayer.Default, path);
            }

            // Earliest first, so that a later layer's entry replaces an earlier one's.
            for (int i = _layers.Length - 1; i >= 0; i--)
            {
                (SettingLayer level, SettingsLayer? values) = _layers[i];
                if (values is null || !info.AllowedAt(level) || read(values) is not { } entries)
                {
                    continue;
                }

                foreach ((string path, bool on) in entries)
                {
                    if (EventRecordPaths.IsValid(path))
                    {
                        resolved[path] = on;
                        Sources[path] = new SettingSource(level, path);
                    }
                }
            }

            return resolved;
        }

        public T? Reference<T>(SettingInfo info, Func<SettingsLayer, T?> read, T? fallback)
            where T : class
        {
            foreach ((SettingLayer level, SettingsLayer? values) in _layers)
            {
                if (values is not null && info.AllowedAt(level) && read(values) is T found)
                {
                    Sources[info.Path] = new SettingSource(level, info.Path);
                    return found;
                }
            }

            Sources[info.Path] = new SettingSource(SettingLayer.Default, info.Path);
            return fallback;
        }
    }
}
