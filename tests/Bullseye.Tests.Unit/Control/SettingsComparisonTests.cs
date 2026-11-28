using Bullseye.Control.Domain.Settings;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Control;

public class SettingsComparisonTests
{
    private static readonly EffectiveSettings Base = BuiltInDefaults.Settings;

    /// <summary>Every setting that applies without restarting a session, with one change to it.</summary>
    private static readonly Dictionary<string, Func<EffectiveSettings, EffectiveSettings>> LiveEdits = new(StringComparer.Ordinal)
    {
        [SettingPaths.Mode] = s => s with { Mode = RecordingMode.Never },
        [SettingPaths.SegmentLength] = s => s with { SegmentLength = TimeSpan.FromSeconds(30) },
        [SettingPaths.PreRoll] = s => s with { PreRoll = TimeSpan.FromSeconds(42) },
        [SettingPaths.PostRoll] = s => s with { PostRoll = TimeSpan.FromSeconds(42) },
        [SettingPaths.HoldWindow] = s => s with { HoldWindow = TimeSpan.FromSeconds(42) },
        [SettingPaths.MaxEventDuration] = s => s with { MaxEventDuration = TimeSpan.FromSeconds(420) },
        [SettingPaths.RetentionTotalDays] = s => s with { RetentionTotalDays = 45 },
        [SettingPaths.RetentionTiered] = s => s with { RetentionTiered = true },
        [SettingPaths.RetentionHighQualityDays] = s => s with { RetentionHighQualityDays = 3 },
        [SettingPaths.SpaceLimitPercent] = s => s with { SpaceLimitPercent = 75.5 },
        [SettingPaths.SpaceLimitBytes] = s => s with { SpaceLimitBytes = 1_000_000 },
        [SettingPaths.WriteQueueBudgetBytes] = s => s with { WriteQueueBudgetBytes = 128L * 1024 * 1024 },
        [SettingPaths.SlowDiskPriority] = s => s with { SlowDiskPriority = SlowDiskPriority.Equal },
        [SettingPaths.LockedShareWarningPercent] = s => s with { LockedShareWarningPercent = 33 },
        [SettingPaths.MainSilenceTimeout] = s => s with { MainSilenceTimeout = TimeSpan.FromSeconds(42) },
        [SettingPaths.SubSilenceTimeout] = s => s with { SubSilenceTimeout = TimeSpan.FromSeconds(42) },
        [SettingPaths.LogRules] = s => s with { LogRules = [new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye")] },
        [SettingPaths.FaceRecognition] = s => s with { FaceRecognition = true },
        [SettingPaths.Jurisdiction] = s => s with { Jurisdiction = "eu-gdpr" },
        [SettingPaths.UnknownFaceDays] = s => s with { UnknownFaceRetention = UnknownFaceRetention.Indefinite },
        [SettingPaths.TlsTrust] = s => s with { TlsTrust = CameraTlsTrust.RequireTrusted },
        [SettingPaths.Multicast] = s => s with { Multicast = false },
        [SettingPaths.NetworkScan] = s => s with { NetworkScan = true },
        [SettingPaths.NetworkScanRange] = s => s with { NetworkScanRange = "198.51.100.0/24" },
        [SettingPaths.RetentionStrategy] = s => s with { RetentionStrategy = RetentionStrategy.Days },
        [SettingPaths.RetentionHighQualityShare] = s => s with { RetentionHighQualityShare = 60 },
        [SettingPaths.RetentionMaxDays] = s => s with { RetentionMaxDays = 365 },
        [SettingPaths.RetentionCapRegularHq] = s => s with { RetentionCapRegularHq = 12 },
        [SettingPaths.RetentionCapRegularLq] = s => s with { RetentionCapRegularLq = 336 },
        [SettingPaths.RetentionCapEventHq] = s => s with { RetentionCapEventHq = 168 },
        [SettingPaths.RetentionCapEventLq] = s => s with { RetentionCapEventLq = 168 },
        [SettingPaths.RetentionEventMode] = s => s with { RetentionEventMode = RetentionEventMode.Days },
        [SettingPaths.RetentionEventHqDays] = s => s with { RetentionEventHqDays = 60 },
        [SettingPaths.RetentionEventLqDays] = s => s with { RetentionEventLqDays = 14 },
        [SettingPaths.RetentionEventSpacePercent] = s => s with { RetentionEventSpacePercent = 35 },
        [SettingPaths.RetentionEventQuality] = s => s with { RetentionEventQuality = RetentionEventQuality.High },
        [SettingPaths.RetentionEventQualityOwn] = s => s with { RetentionEventQualityOwn = true },
        [SettingPaths.RetentionEventHqShare] = s => s with { RetentionEventHqShare = 70 },
        [SettingPaths.RetentionCameraSharing] = s => s with { RetentionCameraSharing = RetentionCameraSharing.EqualSpace },
        [SettingPaths.RetentionQualitySplit] = s => s with { RetentionQualitySplit = RetentionQualitySplit.Space },
        [SettingPaths.SeamlessTiles] = s => s with { SeamlessTiles = false },
        [SettingPaths.LiveQuality] = s => s with { LiveQuality = LiveQuality.Low },
        [SettingPaths.LiveLabels] = s => s with { LiveLabels = LiveLabels.Off },
        [SettingPaths.DimWhenCatchingUp] = s => s with { DimWhenCatchingUp = true },
        [SettingPaths.ThumbnailsFollowPlayback] = s => s with { ThumbnailsFollowPlayback = false },
        [SettingPaths.LiveFit] = s => s with { LiveFit = PictureFit.Cover },
        [SettingPaths.PtzEnabled] = s => s with { PtzEnabled = false },
        [SettingPaths.PtzReturnHomeAfter] = s => s with { PtzReturnHomeAfter = TimeSpan.FromSeconds(42) },
        [SettingPaths.PreferVideoCodecs] = s => s with { PreferVideoCodecs = ["H265"] },
        [SettingPaths.PreferAudioCodecs] = s => s with { PreferAudioCodecs = ["AAC"] },
        [SettingPaths.TalkVolume] = s => s with { TalkVolume = 80 },
        [SettingPaths.AudioRetentionDays] = s => s with { AudioRetentionDays = 7 },
        [SettingPaths.Audio] = s => s with { Audio = !s.Audio },
        [SettingPaths.PtzSwapAxes] = s => s with { PtzSwapAxes = true },
        [SettingPaths.PtzInvertPan] = s => s with { PtzInvertPan = true },
        [SettingPaths.PtzInvertTilt] = s => s with { PtzInvertTilt = true },
        [SettingPaths.PtzPad] = s => s with { PtzPad = PtzPad.Buttons },
        [SettingPaths.PtzMoveMode] = s => s with { PtzMoveMode = PtzMoveMode.Fov },
        [SettingPaths.PtzViewPanShare] = s => s with { PtzViewPanShare = 0.3 },
        [SettingPaths.PtzViewTiltShare] = s => s with { PtzViewTiltShare = 0.2 },
        [SettingPaths.PtzButtonSpeed] = s => s with { PtzButtonSpeed = 0.8 },
        [SettingPaths.Timestamps] = s => s with { Timestamps = CameraTimestamps.Camera },
        [SettingPaths.HealthStreamDownAfter] = s => s with { StreamDownAfter = TimeSpan.FromSeconds(120) },
        [SettingPaths.HealthFlapCount] = s => s with { FlapCount = 5 },
        [SettingPaths.HealthFlapWindow] = s => s with { FlapWindow = TimeSpan.FromSeconds(900) },
        [SettingPaths.HealthLostMinutesPerHour] = s => s with { LostMinutesPerHour = 4 },
        [SettingPaths.HealthGroupCount] = s => s with { GroupCount = 3 },
        [SettingPaths.HealthGroupWindow] = s => s with { GroupWindow = TimeSpan.FromSeconds(90) },
        [SettingPaths.HealthMergeWithin] = s => s with { MergeWithin = TimeSpan.FromSeconds(120) },
        [SettingPaths.PublicUrl] = s => s with { PublicUrl = new Uri("https://nvr.example") },
        [SettingPaths.LogsAuditDays] = s => s with { LogsAuditDays = 730 },
        [SettingPaths.LogsEventDays] = s => s with { LogsEventDays = 30 },
        [SettingPaths.SessionIdleLimit] = s => s with { SessionIdleLimit = TimeSpan.FromHours(12) },
        [SettingPaths.SessionLongest] = s => s with { SessionLongest = TimeSpan.FromDays(14) },
        [SettingPaths.ClockSync] = s => s with { ClockSync = ClockSyncMode.Off },
        [SettingPaths.ClockNtpServer] = s => s with { ClockNtpServer = "ntp.example" },
        [SettingPaths.TimeZone] = s => s with { TimeZone = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone.Id == "Asia/Tokyo" ? "UTC" : "Asia/Tokyo") },
        [SettingPaths.TimeClockFormat] = s => s with { TimeClockFormat = ClockFormat.H12 },
        [SettingPaths.TimeDateFormat] = s => s with { TimeDateFormat = DateFormat.Ymd },
        [SettingPaths.DetectionEnabled] = s => s with { DetectionEnabled = true },
        [SettingPaths.DetectionWake] = s => s with { DetectionWake = ["always"] },
        [SettingPaths.MotionSensitivity] = s => s with { MotionSensitivity = 80 },
        [SettingPaths.MotionEventSensitivity] = s => s with { MotionEventSensitivity = 20 },
        [SettingPaths.DetectionRateFps] = s => s with { DetectionRateFps = 2 },
        [SettingPaths.DetectionLabels] = s => s with { DetectionLabels = ["person"] },
        [SettingPaths.DetectionMinScore] = s => s with { DetectionMinScore = 0.7 },
        [SettingPaths.DetectionMinBoxHeight] = s => s with { DetectionMinBoxHeight = 8 },
        [SettingPaths.MotionLookbackSeconds] = s => s with { MotionLookbackSeconds = 2 },
        [SettingPaths.PtzAwayAlerts] = s => s with { PtzAwayAlerts = true },
        [SettingPaths.DetectionRecheckSkipped] = s => s with { DetectionRecheckSkipped = true },
        [SettingPaths.HardwareDecode] = s => s with { HardwareDecode = HardwareDecodeMode.Vaapi },
        [SettingPaths.DetectionModel] = s => s with { DetectionModel = "dfine-n" },
        [SettingPaths.NotificationBreakTime] = s => s with { NotificationBreakTime = TimeSpan.FromSeconds(120) },
        [SettingPaths.Plates] = s => s with { Plates = true },
        [SettingPaths.PlateMinConfidence] = s => s with { PlateMinConfidence = 0.8 },
        [SettingPaths.PlateMinHeight] = s => s with { PlateMinHeight = 30 },
        [SettingPaths.PlateFormats] = s => s with { PlateFormats = ["zz-car"] },
        [SettingPaths.PlateOwnFormats] = s => s with { PlateOwnFormats = [new OwnPlateFormat("own-a", "A", null, "latin", "W9", null, [new OwnPlateSet("W", "Q")])] },
        [SettingPaths.Tier2HourlySeconds] = s => s with { Tier2HourlySeconds = 300 },
        [SettingPaths.OvernightFrom] = s => s with { OvernightFrom = "02:30" },
        [SettingPaths.OvernightTo] = s => s with { OvernightTo = "05:00" },
        [SettingPaths.OvernightSeconds] = s => s with { OvernightSeconds = 1800 },
        [SettingPaths.EventLeadIn] = s => s with { EventLeadIn = TimeSpan.FromSeconds(7) },
        [SettingPaths.ReplayMaxSeconds] = s => s with { ReplayMax = TimeSpan.FromSeconds(300) },
        [SettingPaths.ReplayPrerollSeconds] = s => s with { ReplayPreroll = TimeSpan.FromSeconds(10) },
        [SettingPaths.ReplayLiveImpactPercent] = s => s with { ReplayLiveImpactPercent = 25 },
        [SettingPaths.FaceMatchThreshold] = s => s with { FaceMatchThreshold = 0.6 },
        [SettingPaths.FaceMinSize] = s => s with { FaceMinSize = 60 },
        [SettingPaths.FaceMiddleTier] = s => s with { FaceMiddleTier = MiddleTierMode.Off },
        [SettingPaths.FaceEmbeddingDays] = s => s with { FaceEmbeddingDays = 30 },
        [SettingPaths.FaceListCooldown] = s => s with { FaceListCooldown = TimeSpan.FromMinutes(5) },
        [SettingPaths.FaceHighMargin] = s => s with { FaceHighMargin = 0.08 },
        [SettingPaths.DetectionKeepWeak] = s => s with { DetectionKeepWeak = true },
        [SettingPaths.DetectionWeakFloor] = s => s with { DetectionWeakFloor = 0.15 },
        [SettingPaths.DetectionWeakDays] = s => s with { DetectionWeakDays = 3 },
        [SettingPaths.AutotrackEnabled] = s => s with { AutotrackEnabled = true },
        [SettingPaths.AutotrackMoveMode] = s => s with { AutotrackMoveMode = AutotrackMoveMode.Continuous },
        [SettingPaths.AutotrackAim] = s => s with { AutotrackAim = AutotrackAim.Edges },
        [SettingPaths.AutotrackDeadZone] = s => s with { AutotrackDeadZone = 0.2 },
        [SettingPaths.AutotrackLostAfter] = s => s with { AutotrackLostAfter = TimeSpan.FromSeconds(15) },
        [SettingPaths.AutotrackCooldown] = s => s with { AutotrackCooldown = TimeSpan.FromSeconds(60) },
        [SettingPaths.AutotrackMaxDuration] = s => s with { AutotrackMaxDuration = TimeSpan.Zero },
        [SettingPaths.AutotrackReturnPreset] = s => s with { AutotrackReturnPreset = "slot:2" },
        [SettingPaths.AutotrackZoom] = s => s with { AutotrackZoom = true },
        [SettingPaths.AutotrackPreferPeople] = s => s with { AutotrackPreferPeople = false },
        [SettingPaths.AutotrackFollowEverything] = s => s with { AutotrackFollowEverything = true },
        [SettingPaths.SmartSearch] = s => s with { SmartSearch = true },
        [SettingPaths.SmartSearchSceneInterval] = s => s with { SmartSearchSceneInterval = TimeSpan.FromSeconds(600) },
        [SettingPaths.SmartSearchSceneEventGap] = s => s with { SmartSearchSceneEventGap = TimeSpan.FromSeconds(60) },
        [SettingPaths.SmartSearchSceneChange] = s => s with { SmartSearchSceneChange = 20 },
        [SettingPaths.SmartSearchMinConfidence] = s => s with { SmartSearchMinConfidence = 0.6 },
        [SettingPaths.SmartSearchVectorDays] = s => s with { SmartSearchVectorDays = 30 },
        [SettingPaths.SmartSearchModel] = s => s with { SmartSearchModel = "mobileclip2-s0" },
        [SettingPaths.UpdatesCheck] = s => s with { UpdatesCheck = false },
        [SettingPaths.UpdatesChannel] = s => s with { UpdatesChannel = UpdateChannel.Beta },
        [SettingPaths.UpdatesCheckInterval] = s => s with { UpdatesCheckInterval = TimeSpan.FromHours(2) },
        [SettingPaths.UpdatesAuto] = s => s with { UpdatesAuto = UpdateAuto.Install },
        [SettingPaths.UpdatesMinAgeDays] = s => s with { UpdatesMinAgeDays = 5 },
        [SettingPaths.UpdatesWindow] = s => s with { UpdatesWindow = "04:30" },
    };

    public static TheoryData<string> LivePaths => [.. LiveEdits.Keys];

    [Theory]
    [MemberData(nameof(LivePaths))]
    public void These_settings_apply_live(string path)
    {
        EffectiveSettings after = LiveEdits[path](Base);

        SettingChange change = Assert.Single(SettingsComparison.Compare(Base, after));

        Assert.Equal(path, change.Path);
        Assert.Equal(ChangeImpact.Live, change.Impact);
        Assert.Empty(change.RestartStreams);

        // The same change undone is reported the same way.
        Assert.Equal(path, Assert.Single(SettingsComparison.Compare(after, Base)).Path);
    }

    [Fact]
    public void Every_setting_is_classified()
    {
        IEnumerable<string> classified = LiveEdits.Keys.Append(SettingPaths.Streams);
        IEnumerable<string> all = SettingCatalog.All.Select(info => info.Path);

        Assert.Equal(all.Order(StringComparer.Ordinal), classified.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Equal_configs_built_separately_have_no_changes()
    {
        EffectiveSettings Build() => Base with
        {
            LogRules = [new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye")],
            RetentionMaxDays = 90,
        };

        Assert.Empty(SettingsComparison.Compare(Build(), Build()));
    }

    [Fact]
    public void An_optional_setting_going_from_unset_to_a_value_or_back_is_a_change()
    {
        EffectiveSettings unset = Base with { RetentionMaxDays = null, SpaceLimitBytes = null, WriteQueueBudgetBytes = null };
        EffectiveSettings set = Base with { RetentionMaxDays = 90, SpaceLimitBytes = 1_000_000, WriteQueueBudgetBytes = 128L * 1024 * 1024 };
        string[] paths = [SettingPaths.RetentionMaxDays, SettingPaths.SpaceLimitBytes, SettingPaths.WriteQueueBudgetBytes];

        Assert.Equal(paths, SettingsComparison.Compare(unset, set).Select(change => change.Path).Order(StringComparer.Ordinal));
        Assert.Equal(paths, SettingsComparison.Compare(set, unset).Select(change => change.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_cap_set_changed_or_unset_is_a_live_change_of_that_cap()
    {
        EffectiveSettings unset = Base with { RetentionCapRegularHq = null, RetentionCapRegularLq = null, RetentionCapEventHq = null, RetentionCapEventLq = null };
        EffectiveSettings set = Base with { RetentionCapRegularHq = 12, RetentionCapRegularLq = 24, RetentionCapEventHq = 168, RetentionCapEventLq = 336 };
        EffectiveSettings changed = Base with { RetentionCapRegularHq = 13, RetentionCapRegularLq = 25, RetentionCapEventHq = 169, RetentionCapEventLq = 337 };
        string[] paths = [SettingPaths.RetentionCapEventHq, SettingPaths.RetentionCapEventLq, SettingPaths.RetentionCapRegularHq, SettingPaths.RetentionCapRegularLq];

        foreach ((EffectiveSettings before, EffectiveSettings after) in new[] { (unset, set), (set, changed), (changed, unset) })
        {
            IReadOnlyList<SettingChange> changes = SettingsComparison.Compare(before, after);
            Assert.Equal(paths, changes.Select(change => change.Path).Order(StringComparer.Ordinal));
            Assert.All(changes, change => Assert.Equal(ChangeImpact.Live, change.Impact));
        }
    }

    [Fact]
    public void A_camera_that_unsets_the_age_limit_shows_as_a_change_of_that_setting()
    {
        var global = new SettingsLayer { RetentionMaxDays = 90 };
        EffectiveSettings before = SettingsResolver.Resolve(Base, global, SettingsLayer.Empty).Settings;
        EffectiveSettings after = SettingsResolver.Resolve(Base, global, new SettingsLayer { RetentionMaxDays = OptionalValue.Unset<int>() }).Settings;

        SettingChange change = Assert.Single(SettingsComparison.Compare(before, after));

        Assert.Equal(SettingPaths.RetentionMaxDays, change.Path);
        Assert.Equal(ChangeImpact.Live, change.Impact);
    }

    [Theory]
    [InlineData(RecordedStreams.Both, RecordedStreams.Main, new[] { StreamRole.Sub })]
    [InlineData(RecordedStreams.Main, RecordedStreams.Both, new[] { StreamRole.Sub })]
    [InlineData(RecordedStreams.Both, RecordedStreams.Sub, new[] { StreamRole.Main })]
    [InlineData(RecordedStreams.Sub, RecordedStreams.Both, new[] { StreamRole.Main })]
    [InlineData(RecordedStreams.Main, RecordedStreams.Sub, new[] { StreamRole.Main, StreamRole.Sub })]
    public void A_recorded_streams_change_restarts_only_the_stream_that_starts_or_stops_recording(
        RecordedStreams from,
        RecordedStreams to,
        StreamRole[] restarted)
    {
        SettingChange change = Assert.Single(SettingsComparison.Compare(Base with { Streams = from }, Base with { Streams = to }));

        Assert.Equal(SettingPaths.Streams, change.Path);
        Assert.Equal(ChangeImpact.RestartsSession, change.Impact);
        Assert.Equal(restarted, change.RestartStreams);
    }

    [Theory]
    [InlineData(RecordedStreams.Both, new[] { StreamRole.Main, StreamRole.Sub })]
    [InlineData(RecordedStreams.Main, new[] { StreamRole.Main })]
    [InlineData(RecordedStreams.Sub, new[] { StreamRole.Sub })]
    public void An_audio_change_restarts_no_stream_and_takes_effect_at_the_next_segment(RecordedStreams streams, StreamRole[] recorded)
    {
        // D3: the recorder reads recording.audio when its next segment opens; every session already receives the audio.
        EffectiveSettings before = Base with { Streams = streams, Audio = false };

        SettingChange change = Assert.Single(SettingsComparison.Compare(before, before with { Audio = true }));

        Assert.Equal(SettingPaths.Audio, change.Path);
        Assert.Equal(ChangeImpact.Live, change.Impact);
        Assert.Empty(change.RestartStreams);
        Assert.NotEmpty(recorded);
    }

    [Fact]
    public void Several_changes_are_all_reported_and_the_restarts_add_up()
    {
        EffectiveSettings before = Base with { Streams = RecordedStreams.Both, Audio = false };
        EffectiveSettings after = before with { Streams = RecordedStreams.Main, Audio = true, PreRoll = TimeSpan.FromSeconds(42) };

        IReadOnlyList<SettingChange> changes = SettingsComparison.Compare(before, after);

        Assert.Equal(
            [SettingPaths.PreRoll, SettingPaths.Audio, SettingPaths.Streams],
            changes.Select(change => change.Path).Order(StringComparer.Ordinal));
        Assert.Equal([StreamRole.Sub], SettingsComparison.StreamsToRestart(changes));
    }

    [Fact]
    public void Live_changes_restart_nothing()
    {
        IReadOnlyList<SettingChange> changes = SettingsComparison.Compare(Base, Base with { PreRoll = TimeSpan.FromSeconds(42), RetentionTotalDays = 3 });

        Assert.Equal(2, changes.Count);
        Assert.Empty(SettingsComparison.StreamsToRestart(changes));
    }
}
