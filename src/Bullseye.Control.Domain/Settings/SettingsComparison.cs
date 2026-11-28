using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

public enum ChangeImpact
{
    Live,
    RestartsSession,
}

/// <summary>
/// One setting that differs between two effective configs of a camera.
/// <paramref name="RestartStreams"/> lists the stream sessions the change restarts; it
/// is empty when the change applies live.
/// </summary>
public sealed record SettingChange(string Path, ChangeImpact Impact, IReadOnlyList<StreamRole> RestartStreams);

/// <summary>
/// Says which settings differ between two effective configs of one camera, and what
/// applying each change costs.
///
/// Retention, storage, alert, privacy and analysis settings never touch a stream
/// session. Choices, since the spec does not yet say which settings restart a session:
/// <list type="bullet">
/// <item>Recorded streams: a stream that starts or stops being recorded has its
/// session restarted; the other stream's session is untouched.</item>
/// <item>Audio (<c>recording.audio</c>): live (D3). Every session receives the camera's audio
/// already, for live listeners; the recorder starts or stops writing it at its next segment.</item>
/// <item>Everything else applies live, including the segment length (from the next
/// segment) and the silence timeouts (the watchdog reads them on each check).</item>
/// </list>
/// </summary>
public static class SettingsComparison
{
    private static readonly StreamRole[] AllStreams = [StreamRole.Main, StreamRole.Sub];

    public static IReadOnlyList<SettingChange> Compare(EffectiveSettings before, EffectiveSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changes = new List<SettingChange>();

        Live(SettingPaths.Mode, before.Mode == after.Mode);
        if (before.Streams != after.Streams)
        {
            Restart(SettingPaths.Streams, role => before.Streams.Includes(role) != after.Streams.Includes(role));
        }

        // D3: the recorder reads it when its next segment opens; the session already receives the audio for live listeners.
        Live(SettingPaths.Audio, before.Audio == after.Audio);
        Live(SettingPaths.PreferVideoCodecs, before.PreferVideoCodecs.SequenceEqual(after.PreferVideoCodecs, StringComparer.Ordinal));
        Live(SettingPaths.PreferAudioCodecs, before.PreferAudioCodecs.SequenceEqual(after.PreferAudioCodecs, StringComparer.Ordinal));
        Live(SettingPaths.TalkVolume, before.TalkVolume.Equals(after.TalkVolume));

        // D18: the retention executor reads it at its next pass.
        Live(SettingPaths.AudioRetentionDays, before.AudioRetentionDays == after.AudioRetentionDays);

        Live(SettingPaths.SegmentLength, before.SegmentLength == after.SegmentLength);
        Live(SettingPaths.PreRoll, before.PreRoll == after.PreRoll);
        Live(SettingPaths.PostRoll, before.PostRoll == after.PostRoll);
        Live(SettingPaths.HoldWindow, before.HoldWindow == after.HoldWindow);
        Live(SettingPaths.MaxEventDuration, before.MaxEventDuration == after.MaxEventDuration);
        Live(SettingPaths.RetentionTotalDays, before.RetentionTotalDays == after.RetentionTotalDays);
        Live(SettingPaths.RetentionTiered, before.RetentionTiered == after.RetentionTiered);
        Live(SettingPaths.RetentionHighQualityDays, before.RetentionHighQualityDays == after.RetentionHighQualityDays);
        Live(SettingPaths.SpaceLimitPercent, before.SpaceLimitPercent.Equals(after.SpaceLimitPercent));
        Live(SettingPaths.SpaceLimitBytes, before.SpaceLimitBytes == after.SpaceLimitBytes);
        Live(SettingPaths.WriteQueueBudgetBytes, before.WriteQueueBudgetBytes == after.WriteQueueBudgetBytes);
        Live(SettingPaths.SlowDiskPriority, before.SlowDiskPriority == after.SlowDiskPriority);
        Live(SettingPaths.LockedShareWarningPercent, before.LockedShareWarningPercent.Equals(after.LockedShareWarningPercent));
        Live(SettingPaths.FaceRecognition, before.FaceRecognition == after.FaceRecognition);
        Live(SettingPaths.Jurisdiction, string.Equals(before.Jurisdiction, after.Jurisdiction, StringComparison.Ordinal));
        Live(SettingPaths.UnknownFaceDays, before.UnknownFaceRetention == after.UnknownFaceRetention);
        Live(SettingPaths.MainSilenceTimeout, before.MainSilenceTimeout == after.MainSilenceTimeout);
        Live(SettingPaths.SubSilenceTimeout, before.SubSilenceTimeout == after.SubSilenceTimeout);
        Live(SettingPaths.LogRules, (before.LogRules ?? []).SequenceEqual(after.LogRules ?? []));
        Live(SettingPaths.RetentionStrategy, before.RetentionStrategy == after.RetentionStrategy);
        Live(SettingPaths.RetentionHighQualityShare, before.RetentionHighQualityShare == after.RetentionHighQualityShare);
        Live(SettingPaths.RetentionMaxDays, before.RetentionMaxDays == after.RetentionMaxDays);
        Live(SettingPaths.RetentionCapRegularHq, before.RetentionCapRegularHq == after.RetentionCapRegularHq);
        Live(SettingPaths.RetentionCapRegularLq, before.RetentionCapRegularLq == after.RetentionCapRegularLq);
        Live(SettingPaths.RetentionCapEventHq, before.RetentionCapEventHq == after.RetentionCapEventHq);
        Live(SettingPaths.RetentionCapEventLq, before.RetentionCapEventLq == after.RetentionCapEventLq);
        Live(SettingPaths.RetentionEventMode, before.RetentionEventMode == after.RetentionEventMode);
        Live(SettingPaths.RetentionEventHqDays, before.RetentionEventHqDays == after.RetentionEventHqDays);
        Live(SettingPaths.RetentionEventLqDays, before.RetentionEventLqDays == after.RetentionEventLqDays);
        Live(SettingPaths.RetentionEventSpacePercent, before.RetentionEventSpacePercent == after.RetentionEventSpacePercent);
        Live(SettingPaths.RetentionEventQuality, before.RetentionEventQuality == after.RetentionEventQuality);
        Live(SettingPaths.RetentionEventQualityOwn, before.RetentionEventQualityOwn == after.RetentionEventQualityOwn);
        Live(SettingPaths.RetentionEventHqShare, before.RetentionEventHqShare == after.RetentionEventHqShare);
        Live(SettingPaths.RetentionCameraSharing, before.RetentionCameraSharing == after.RetentionCameraSharing);
        Live(SettingPaths.RetentionQualitySplit, before.RetentionQualitySplit == after.RetentionQualitySplit);
        Live(SettingPaths.TlsTrust, before.TlsTrust == after.TlsTrust);
        Live(SettingPaths.Multicast, before.Multicast == after.Multicast);
        Live(SettingPaths.NetworkScan, before.NetworkScan == after.NetworkScan);
        Live(SettingPaths.NetworkScanRange, string.Equals(before.NetworkScanRange, after.NetworkScanRange, StringComparison.Ordinal));
        Live(SettingPaths.SeamlessTiles, before.SeamlessTiles == after.SeamlessTiles);
        Live(SettingPaths.LiveQuality, before.LiveQuality == after.LiveQuality);
        Live(SettingPaths.LiveLabels, before.LiveLabels == after.LiveLabels);
        Live(SettingPaths.DimWhenCatchingUp, before.DimWhenCatchingUp == after.DimWhenCatchingUp);
        Live(SettingPaths.ThumbnailsFollowPlayback, before.ThumbnailsFollowPlayback == after.ThumbnailsFollowPlayback);
        Live(SettingPaths.LiveFit, before.LiveFit == after.LiveFit);
        Live(SettingPaths.PtzEnabled, before.PtzEnabled == after.PtzEnabled);
        Live(SettingPaths.PtzReturnHomeAfter, before.PtzReturnHomeAfter == after.PtzReturnHomeAfter);
        Live(SettingPaths.PtzSwapAxes, before.PtzSwapAxes == after.PtzSwapAxes);
        Live(SettingPaths.PtzInvertPan, before.PtzInvertPan == after.PtzInvertPan);
        Live(SettingPaths.PtzInvertTilt, before.PtzInvertTilt == after.PtzInvertTilt);
        Live(SettingPaths.PtzPad, before.PtzPad == after.PtzPad);
        Live(SettingPaths.PtzButtonSpeed, before.PtzButtonSpeed == after.PtzButtonSpeed);
        Live(SettingPaths.PtzMoveMode, before.PtzMoveMode == after.PtzMoveMode);
        Live(SettingPaths.PtzViewPanShare, before.PtzViewPanShare == after.PtzViewPanShare);
        Live(SettingPaths.PtzViewTiltShare, before.PtzViewTiltShare == after.PtzViewTiltShare);
        Live(SettingPaths.Timestamps, before.Timestamps == after.Timestamps);
        Live(SettingPaths.HealthStreamDownAfter, before.StreamDownAfter == after.StreamDownAfter);
        Live(SettingPaths.HealthFlapCount, before.FlapCount == after.FlapCount);
        Live(SettingPaths.HealthFlapWindow, before.FlapWindow == after.FlapWindow);
        Live(SettingPaths.HealthLostMinutesPerHour, before.LostMinutesPerHour == after.LostMinutesPerHour);
        Live(SettingPaths.HealthGroupCount, before.GroupCount == after.GroupCount);
        Live(SettingPaths.HealthGroupWindow, before.GroupWindow == after.GroupWindow);
        Live(SettingPaths.HealthMergeWithin, before.MergeWithin == after.MergeWithin);
        Live(SettingPaths.PublicUrl, before.PublicUrl == after.PublicUrl);
        Live(SettingPaths.LogsAuditDays, before.LogsAuditDays == after.LogsAuditDays);
        Live(SettingPaths.LogsEventDays, before.LogsEventDays == after.LogsEventDays);
        Live(SettingPaths.SessionIdleLimit, before.SessionIdleLimit == after.SessionIdleLimit);
        Live(SettingPaths.SessionLongest, before.SessionLongest == after.SessionLongest);
        Live(SettingPaths.ClockSync, before.ClockSync == after.ClockSync);
        Live(SettingPaths.ClockNtpServer, string.Equals(before.ClockNtpServer, after.ClockNtpServer, StringComparison.Ordinal));
        Live(SettingPaths.TimeZone, string.Equals(before.TimeZone.Id, after.TimeZone.Id, StringComparison.Ordinal));
        Live(SettingPaths.TimeClockFormat, before.TimeClockFormat == after.TimeClockFormat);
        Live(SettingPaths.TimeDateFormat, before.TimeDateFormat == after.TimeDateFormat);

        // Detection is the AI host's: no media session reads it.
        Live(SettingPaths.DetectionEnabled, before.DetectionEnabled == after.DetectionEnabled);
        Live(SettingPaths.DetectionWake, SameSet(before.DetectionWake, after.DetectionWake));
        Live(SettingPaths.MotionSensitivity, before.MotionSensitivity == after.MotionSensitivity);
        Live(SettingPaths.MotionEventSensitivity, before.MotionEventSensitivity == after.MotionEventSensitivity);
        Live(SettingPaths.DetectionRateFps, before.DetectionRateFps == after.DetectionRateFps);
        Live(SettingPaths.DetectionLabels, SameSet(before.DetectionLabels, after.DetectionLabels));
        Live(SettingPaths.DetectionMinScore, before.DetectionMinScore == after.DetectionMinScore);
        Live(SettingPaths.DetectionMinBoxHeight, before.DetectionMinBoxHeight == after.DetectionMinBoxHeight);
        Live(SettingPaths.MotionLookbackSeconds, before.MotionLookbackSeconds == after.MotionLookbackSeconds);
        Live(SettingPaths.PtzAwayAlerts, before.PtzAwayAlerts == after.PtzAwayAlerts);
        Live(SettingPaths.DetectionRecheckSkipped, before.DetectionRecheckSkipped == after.DetectionRecheckSkipped);
        Live(SettingPaths.HardwareDecode, before.HardwareDecode == after.HardwareDecode);
        Live(SettingPaths.DetectionModel, string.Equals(before.DetectionModel, after.DetectionModel, StringComparison.Ordinal));

        // The dispatcher reads it with each event.
        Live(SettingPaths.NotificationBreakTime, before.NotificationBreakTime == after.NotificationBreakTime);

        // Plates are read by the tier-2 queue, which reads them with each job.
        Live(SettingPaths.Plates, before.Plates == after.Plates);
        Live(SettingPaths.PlateMinConfidence, before.PlateMinConfidence == after.PlateMinConfidence);
        Live(SettingPaths.PlateMinHeight, before.PlateMinHeight == after.PlateMinHeight);
        Live(SettingPaths.PlateFormats, before.PlateFormats.SequenceEqual(after.PlateFormats, StringComparer.Ordinal));
        Live(SettingPaths.PlateOwnFormats, before.PlateOwnFormats.SequenceEqual(after.PlateOwnFormats));
        Live(SettingPaths.Tier2HourlySeconds, before.Tier2HourlySeconds == after.Tier2HourlySeconds);
        Live(SettingPaths.OvernightFrom, before.OvernightFrom == after.OvernightFrom);
        Live(SettingPaths.OvernightTo, before.OvernightTo == after.OvernightTo);
        Live(SettingPaths.OvernightSeconds, before.OvernightSeconds == after.OvernightSeconds);


        // The lead-in is read with each session answer.
        Live(SettingPaths.EventLeadIn, before.EventLeadIn == after.EventLeadIn);
        Live(SettingPaths.ReplayMaxSeconds, before.ReplayMax == after.ReplayMax);
        Live(SettingPaths.ReplayPrerollSeconds, before.ReplayPreroll == after.ReplayPreroll);
        Live(SettingPaths.ReplayLiveImpactPercent, before.ReplayLiveImpactPercent == after.ReplayLiveImpactPercent);

        // Face recognition's thresholds are read by the tier-2 queue with each job, the embedding retention by its sweep.
        Live(SettingPaths.FaceMatchThreshold, before.FaceMatchThreshold == after.FaceMatchThreshold);
        Live(SettingPaths.FaceMinSize, before.FaceMinSize == after.FaceMinSize);
        Live(SettingPaths.FaceMiddleTier, before.FaceMiddleTier == after.FaceMiddleTier);
        Live(SettingPaths.FaceEmbeddingDays, before.FaceEmbeddingDays == after.FaceEmbeddingDays);
        Live(SettingPaths.FaceListCooldown, before.FaceListCooldown == after.FaceListCooldown);
        Live(SettingPaths.FaceHighMargin, before.FaceHighMargin == after.FaceHighMargin);
        // Weaker detections go to the AI host with the analysis configuration, like the camera's threshold.
        Live(SettingPaths.DetectionKeepWeak, before.DetectionKeepWeak == after.DetectionKeepWeak);
        Live(SettingPaths.DetectionWeakFloor, before.DetectionWeakFloor == after.DetectionWeakFloor);

        // The purge reads it at each run.
        Live(SettingPaths.DetectionWeakDays, before.DetectionWeakDays == after.DetectionWeakDays);

        // Autotrack reads its settings when a follow starts and with each step of it.
        Live(SettingPaths.AutotrackEnabled, before.AutotrackEnabled == after.AutotrackEnabled);
        Live(SettingPaths.AutotrackMoveMode, before.AutotrackMoveMode == after.AutotrackMoveMode);
        Live(SettingPaths.AutotrackAim, before.AutotrackAim == after.AutotrackAim);
        Live(SettingPaths.AutotrackDeadZone, before.AutotrackDeadZone == after.AutotrackDeadZone);
        Live(SettingPaths.AutotrackLostAfter, before.AutotrackLostAfter == after.AutotrackLostAfter);
        Live(SettingPaths.AutotrackCooldown, before.AutotrackCooldown == after.AutotrackCooldown);
        Live(SettingPaths.AutotrackMaxDuration, before.AutotrackMaxDuration == after.AutotrackMaxDuration);
        Live(SettingPaths.AutotrackReturnPreset, string.Equals(before.AutotrackReturnPreset, after.AutotrackReturnPreset, StringComparison.Ordinal));
        Live(SettingPaths.AutotrackZoom, before.AutotrackZoom == after.AutotrackZoom);
        Live(SettingPaths.AutotrackPreferPeople, before.AutotrackPreferPeople == after.AutotrackPreferPeople);
        Live(SettingPaths.AutotrackFollowEverything, before.AutotrackFollowEverything == after.AutotrackFollowEverything);

        // Smart search reads its settings where it queues and checks work, as plates do.
        Live(SettingPaths.SmartSearch, before.SmartSearch == after.SmartSearch);
        Live(SettingPaths.SmartSearchSceneInterval, before.SmartSearchSceneInterval == after.SmartSearchSceneInterval);
        Live(SettingPaths.SmartSearchSceneEventGap, before.SmartSearchSceneEventGap == after.SmartSearchSceneEventGap);
        Live(SettingPaths.SmartSearchSceneChange, before.SmartSearchSceneChange == after.SmartSearchSceneChange);
        Live(SettingPaths.SmartSearchMinConfidence, before.SmartSearchMinConfidence == after.SmartSearchMinConfidence);
        Live(SettingPaths.SmartSearchVectorDays, before.SmartSearchVectorDays == after.SmartSearchVectorDays);
        Live(SettingPaths.SmartSearchModel, string.Equals(before.SmartSearchModel, after.SmartSearchModel, StringComparison.Ordinal));
        Live(SettingPaths.UpdatesCheck, before.UpdatesCheck == after.UpdatesCheck);
        Live(SettingPaths.UpdatesChannel, before.UpdatesChannel == after.UpdatesChannel);
        Live(SettingPaths.UpdatesCheckInterval, before.UpdatesCheckInterval == after.UpdatesCheckInterval);
        Live(SettingPaths.UpdatesAuto, before.UpdatesAuto == after.UpdatesAuto);
        Live(SettingPaths.UpdatesWindow, before.UpdatesWindow == after.UpdatesWindow);
        Live(SettingPaths.UpdatesMinAgeDays, before.UpdatesMinAgeDays == after.UpdatesMinAgeDays);

        // One change per kind switched on or off; a kind no layer names has its default (EventRecordPaths.DefaultOf), so naming it with that value changes nothing.
        foreach (string path in before.EventRecording.Keys.Union(after.EventRecording.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            Live(path, Records(before, path) == Records(after, path));
        }

        return changes;

        static bool Records(EffectiveSettings settings, string path) => settings.RecordsEvent(path);

        void Live(string path, bool same)
        {
            if (!same)
            {
                changes.Add(new SettingChange(path, ChangeImpact.Live, []));
            }
        }

        void Restart(string path, Func<StreamRole, bool> affects) =>
            changes.Add(new SettingChange(path, ChangeImpact.RestartsSession, [.. AllStreams.Where(affects)]));
    }

    /// <summary>The stream sessions a set of changes restarts, each once.</summary>
    public static IReadOnlyList<StreamRole> StreamsToRestart(IEnumerable<SettingChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return [.. changes.SelectMany(change => change.RestartStreams).Distinct().Order()];
    }

    private static bool SameSet<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        new HashSet<T>(left ?? []).SetEquals(right ?? []);
}
