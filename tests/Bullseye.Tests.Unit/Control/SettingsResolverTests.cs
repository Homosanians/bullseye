using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Settings;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Control;

public class SettingsResolverTests
{
    /// <summary>The "default" of the shipped model registry: the control's own default must name the model the image ships.</summary>
    private static string RegistryDefault() =>
        Regex.Match(File.ReadAllText(SolutionFiles.File("src", "Bullseye.Ai.Inference", "models.json")), @"^\s*""default""\s*:\s*""([^""]+)""", RegexOptions.Multiline).Groups[1].Value;

    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    /// <summary>
    /// One whole-value setting: how to set it at a layer and how to read it back.
    /// <c>Set</c> gets the layer's number (1 global, 2 camera, 3 mode) and must give
    /// each layer a value that differs from the layer before, and layer 1 one that
    /// differs from the default.
    /// </summary>
    private sealed record Probe(
        SettingInfo Info,
        Func<SettingsLayer, int, SettingsLayer> Set,
        Func<EffectiveSettings, object?> Read,
        Func<int, object?> Value);

    private static readonly RecordingMode[] Modes = [RecordingMode.EventsOnly, RecordingMode.Never, RecordingMode.EventsOnly];
    private static readonly RecordedStreams[] StreamChoices = [RecordedStreams.Main, RecordedStreams.Sub, RecordedStreams.Main];
    private static readonly SlowDiskPriority[] Priorities = [SlowDiskPriority.ProtectHighQuality, SlowDiskPriority.Equal, SlowDiskPriority.ProtectHighQuality];
    private static readonly LiveQuality[] Qualities = [LiveQuality.High, LiveQuality.Low, LiveQuality.High];
    private static readonly LiveLabels[] LabelChoices = [LiveLabels.Always, LiveLabels.Off, LiveLabels.Always];
    private static readonly PtzPad[] Pads = [PtzPad.Buttons, PtzPad.Joystick, PtzPad.Buttons];
    private static readonly PtzMoveMode[] MoveModes = [PtzMoveMode.Fov, PtzMoveMode.Absolute, PtzMoveMode.Fov];
    private static readonly AutotrackMoveMode[] AutotrackModes = [AutotrackMoveMode.Steps, AutotrackMoveMode.Continuous, AutotrackMoveMode.Steps];
    private static readonly AutotrackAim[] AutotrackAims = [AutotrackAim.Centre, AutotrackAim.Edges, AutotrackAim.Centre];
    private static readonly PictureFit[] Fits = [PictureFit.Cover, PictureFit.Stretch, PictureFit.Cover];
    private static readonly CameraTimestamps[] Stamps = [CameraTimestamps.Camera, CameraTimestamps.Arrival, CameraTimestamps.Camera];
    private static readonly CameraTlsTrust[] Trusts = [CameraTlsTrust.RequireTrusted, CameraTlsTrust.TrustOnFirstUse, CameraTlsTrust.RequireTrusted];
    private static readonly ClockSyncMode[] Syncs = [ClockSyncMode.Ntp, ClockSyncMode.Off, ClockSyncMode.Ntp];
    private static readonly string[] Zones = ["Pacific/Auckland", "Asia/Tokyo", "America/New_York"];
    private static readonly RetentionCameraSharing[] Sharings = [RetentionCameraSharing.EqualSpace, RetentionCameraSharing.EqualTime, RetentionCameraSharing.EqualSpace];
    private static readonly RetentionQualitySplit[] Splits = [RetentionQualitySplit.Space, RetentionQualitySplit.Time, RetentionQualitySplit.Space];
    private static readonly RetentionStrategy[] Strategies = [RetentionStrategy.Days, RetentionStrategy.Space, RetentionStrategy.Days];
    private static readonly RetentionEventMode[] EventModes = [RetentionEventMode.Days, RetentionEventMode.Share, RetentionEventMode.Days];
    private static readonly RetentionEventQuality[] EventQualities = [RetentionEventQuality.High, RetentionEventQuality.Low, RetentionEventQuality.High];
    private static readonly IReadOnlyList<string>[] WakeLists = [["camera_events"], ["motion", "sound"], ["always"]];
    private static readonly IReadOnlyList<string>[] LabelLists = [["person"], [], ["vehicle", "animal"]];
    private static readonly IReadOnlyList<string>[] VideoCodecLists = [["H265", "H264"], [], ["MJPEG"]];
    private static readonly IReadOnlyList<string>[] AudioCodecLists = [["AAC"], [], ["G726", "G711"]];
    private static readonly IReadOnlyList<string>[] PlateFormatLists = [["zz-car", "zy-car"], [], ["zy-car"]];

    private static readonly Dictionary<string, Probe> Probes = new Probe[]
    {
        new(SettingCatalog.Mode, (l, n) => l with { Mode = Modes[n - 1] }, s => s.Mode, n => Modes[n - 1]),
        new(SettingCatalog.Streams, (l, n) => l with { Streams = StreamChoices[n - 1] }, s => s.Streams, n => StreamChoices[n - 1]),
        new(SettingCatalog.Audio, (l, n) => l with { Audio = n != 2 }, s => s.Audio, n => n != 2),
        new(SettingCatalog.PreferVideoCodecs, (l, n) => l with { PreferVideoCodecs = VideoCodecLists[n - 1] }, s => s.PreferVideoCodecs, n => VideoCodecLists[n - 1]),
        new(SettingCatalog.PreferAudioCodecs, (l, n) => l with { PreferAudioCodecs = AudioCodecLists[n - 1] }, s => s.PreferAudioCodecs, n => AudioCodecLists[n - 1]),
        new(SettingCatalog.TalkVolume, (l, n) => l with { TalkVolume = 20.5 + n }, s => s.TalkVolume, n => 20.5 + n),
        new(SettingCatalog.AudioRetentionDays, (l, n) => l with { AudioRetentionDays = 3 + n }, s => s.AudioRetentionDays, n => 3 + n),
        new(SettingCatalog.SegmentLength, (l, n) => l with { SegmentLength = Seconds(20 + n) }, s => s.SegmentLength, n => Seconds(20 + n)),
        new(SettingCatalog.PreRoll, (l, n) => l with { PreRoll = Seconds(20 + n) }, s => s.PreRoll, n => Seconds(20 + n)),
        new(SettingCatalog.PostRoll, (l, n) => l with { PostRoll = Seconds(30 + n) }, s => s.PostRoll, n => Seconds(30 + n)),
        new(SettingCatalog.HoldWindow, (l, n) => l with { HoldWindow = Seconds(100 + n) }, s => s.HoldWindow, n => Seconds(100 + n)),
        new(SettingCatalog.MaxEventDuration, (l, n) => l with { MaxEventDuration = Seconds(300 + n) }, s => s.MaxEventDuration, n => Seconds(300 + n)),
        new(SettingCatalog.RetentionTotalDays, (l, n) => l with { RetentionTotalDays = 40 + n }, s => s.RetentionTotalDays, n => 40 + n),
        new(SettingCatalog.RetentionTiered, (l, n) => l with { RetentionTiered = n != 2 }, s => s.RetentionTiered, n => n != 2),
        new(SettingCatalog.RetentionHighQualityDays, (l, n) => l with { RetentionHighQualityDays = 5 + n }, s => s.RetentionHighQualityDays, n => 5 + n),
        new(SettingCatalog.SpaceLimitPercent, (l, n) => l with { SpaceLimitPercent = 50.5 + n }, s => s.SpaceLimitPercent, n => 50.5 + n),
        new(SettingCatalog.SpaceLimitBytes, (l, n) => l with { SpaceLimitBytes = 1_000_000_000_000L + n }, s => s.SpaceLimitBytes, n => 1_000_000_000_000L + n),
        new(SettingCatalog.WriteQueueBudgetBytes, (l, n) => l with { WriteQueueBudgetBytes = 100_000_000L + n }, s => s.WriteQueueBudgetBytes, n => 100_000_000L + n),
        new(SettingCatalog.SlowDiskPriority, (l, n) => l with { SlowDiskPriority = Priorities[n - 1] }, s => s.SlowDiskPriority, n => Priorities[n - 1]),
        new(SettingCatalog.LockedShareWarningPercent, (l, n) => l with { LockedShareWarningPercent = 30.0 + n }, s => s.LockedShareWarningPercent, n => 30.0 + n),
        new(SettingCatalog.MainSilenceTimeout, (l, n) => l with { MainSilenceTimeout = Seconds(40 + n) }, s => s.MainSilenceTimeout, n => Seconds(40 + n)),
        new(SettingCatalog.SubSilenceTimeout, (l, n) => l with { SubSilenceTimeout = Seconds(50 + n) }, s => s.SubSilenceTimeout, n => Seconds(50 + n)),
        new(SettingCatalog.LogRules, (l, n) => l with { LogRules = Rules(n) }, s => string.Join(',', s.LogRules), n => string.Join<LogRuleSetting>(',', Rules(n))),
        new(SettingCatalog.FaceRecognition, (l, n) => l with { FaceRecognition = n != 2 }, s => s.FaceRecognition, n => n != 2),
        new(SettingCatalog.Jurisdiction, (l, n) => l with { Jurisdiction = $"preset-{n}" }, s => s.Jurisdiction, n => $"preset-{n}"),
        new(SettingCatalog.UnknownFaceDays, (l, n) => l with { UnknownFaceRetention = Faces(n) }, s => s.UnknownFaceRetention, n => Faces(n)),
        new(SettingCatalog.TlsTrust, (l, n) => l with { TlsTrust = Trusts[n - 1] }, s => s.TlsTrust, n => Trusts[n - 1]),
        new(SettingCatalog.Multicast, (l, n) => l with { Multicast = n == 2 }, s => s.Multicast, n => n == 2),
        new(SettingCatalog.NetworkScan, (l, n) => l with { NetworkScan = n != 2 }, s => s.NetworkScan, n => n != 2),
        new(SettingCatalog.NetworkScanRange, (l, n) => l with { NetworkScanRange = $"192.168.{n}.0/24" }, s => s.NetworkScanRange, n => $"192.168.{n}.0/24"),
        new(SettingCatalog.RetentionStrategy, (l, n) => l with { RetentionStrategy = Strategies[n - 1] }, s => s.RetentionStrategy, n => Strategies[n - 1]),
        new(SettingCatalog.RetentionHighQualityShare, (l, n) => l with { RetentionHighQualityShare = 20 + n }, s => s.RetentionHighQualityShare, n => 20 + n),
        new(SettingCatalog.RetentionMaxDays, (l, n) => l with { RetentionMaxDays = 400 + n }, s => s.RetentionMaxDays, n => 400 + n),
        new(SettingCatalog.RetentionCapRegularHq, (l, n) => l with { RetentionCapRegularHq = 10 + n }, s => s.RetentionCapRegularHq, n => 10 + n),
        new(SettingCatalog.RetentionCapRegularLq, (l, n) => l with { RetentionCapRegularLq = 20 + n }, s => s.RetentionCapRegularLq, n => 20 + n),
        new(SettingCatalog.RetentionCapEventHq, (l, n) => l with { RetentionCapEventHq = 160 + n }, s => s.RetentionCapEventHq, n => 160 + n),
        new(SettingCatalog.RetentionCapEventLq, (l, n) => l with { RetentionCapEventLq = 170 + n }, s => s.RetentionCapEventLq, n => 170 + n),
        new(SettingCatalog.RetentionEventMode, (l, n) => l with { RetentionEventMode = EventModes[n - 1] }, s => s.RetentionEventMode, n => EventModes[n - 1]),
        new(SettingCatalog.RetentionEventHqDays, (l, n) => l with { RetentionEventHqDays = 60 + n }, s => s.RetentionEventHqDays, n => 60 + n),
        new(SettingCatalog.RetentionEventLqDays, (l, n) => l with { RetentionEventLqDays = 10 + n }, s => s.RetentionEventLqDays, n => 10 + n),
        new(SettingCatalog.RetentionEventSpacePercent, (l, n) => l with { RetentionEventSpacePercent = 20 + n }, s => s.RetentionEventSpacePercent, n => 20 + n),
        new(SettingCatalog.RetentionEventQuality, (l, n) => l with { RetentionEventQuality = EventQualities[n - 1] }, s => s.RetentionEventQuality, n => EventQualities[n - 1]),
        new(SettingCatalog.RetentionEventQualityOwn, (l, n) => l with { RetentionEventQualityOwn = n != 2 }, s => s.RetentionEventQualityOwn, n => n != 2),
        new(SettingCatalog.RetentionEventHqShare, (l, n) => l with { RetentionEventHqShare = 40 + n }, s => s.RetentionEventHqShare, n => 40 + n),
        new(SettingCatalog.RetentionCameraSharing, (l, n) => l with { RetentionCameraSharing = Sharings[n - 1] }, s => s.RetentionCameraSharing, n => Sharings[n - 1]),
        new(SettingCatalog.RetentionQualitySplit, (l, n) => l with { RetentionQualitySplit = Splits[n - 1] }, s => s.RetentionQualitySplit, n => Splits[n - 1]),
        new(SettingCatalog.SeamlessTiles, (l, n) => l with { SeamlessTiles = n == 2 }, s => s.SeamlessTiles, n => n == 2),
        new(SettingCatalog.LiveQuality, (l, n) => l with { LiveQuality = Qualities[n - 1] }, s => s.LiveQuality, n => Qualities[n - 1]),
        new(SettingCatalog.LiveLabels, (l, n) => l with { LiveLabels = LabelChoices[n - 1] }, s => s.LiveLabels, n => LabelChoices[n - 1]),
        new(SettingCatalog.DimWhenCatchingUp, (l, n) => l with { DimWhenCatchingUp = n != 2 }, s => s.DimWhenCatchingUp, n => n != 2),
        new(SettingCatalog.ThumbnailsFollowPlayback, (l, n) => l with { ThumbnailsFollowPlayback = n == 2 }, s => s.ThumbnailsFollowPlayback, n => n == 2),
        new(SettingCatalog.LiveFit, (l, n) => l with { LiveFit = Fits[n - 1] }, s => s.LiveFit, n => Fits[n - 1]),
        new(SettingCatalog.PtzEnabled, (l, n) => l with { PtzEnabled = n == 2 }, s => s.PtzEnabled, n => n == 2),
        new(SettingCatalog.PtzReturnHomeAfter, (l, n) => l with { PtzReturnHomeAfter = Seconds(40 + n) }, s => s.PtzReturnHomeAfter, n => Seconds(40 + n)),
        new(SettingCatalog.PtzSwapAxes, (l, n) => l with { PtzSwapAxes = n != 2 }, s => s.PtzSwapAxes, n => n != 2),
        new(SettingCatalog.PtzInvertPan, (l, n) => l with { PtzInvertPan = n != 2 }, s => s.PtzInvertPan, n => n != 2),
        new(SettingCatalog.PtzInvertTilt, (l, n) => l with { PtzInvertTilt = n != 2 }, s => s.PtzInvertTilt, n => n != 2),
        new(SettingCatalog.PtzPad, (l, n) => l with { PtzPad = Pads[n - 1] }, s => s.PtzPad, n => Pads[n - 1]),
        new(SettingCatalog.PtzMoveMode, (l, n) => l with { PtzMoveMode = MoveModes[n - 1] }, s => s.PtzMoveMode, n => MoveModes[n - 1]),
        new(SettingCatalog.PtzViewPanShare, (l, n) => l with { PtzViewPanShare = 0.1 * n }, s => s.PtzViewPanShare, n => 0.1 * n),
        new(SettingCatalog.PtzViewTiltShare, (l, n) => l with { PtzViewTiltShare = 0.05 * n }, s => s.PtzViewTiltShare, n => 0.05 * n),
        new(SettingCatalog.PtzButtonSpeed, (l, n) => l with { PtzButtonSpeed = 0.2 + (n / 10.0) }, s => s.PtzButtonSpeed, n => 0.2 + (n / 10.0)),
        new(SettingCatalog.Timestamps, (l, n) => l with { Timestamps = Stamps[n - 1] }, s => s.Timestamps, n => Stamps[n - 1]),
        new(SettingCatalog.HealthStreamDownAfter, (l, n) => l with { StreamDownAfter = TimeSpan.FromSeconds(10 * n + 5) }, s => s.StreamDownAfter, n => TimeSpan.FromSeconds(10 * n + 5)),
        new(SettingCatalog.HealthFlapCount, (l, n) => l with { FlapCount = 3 + n }, s => s.FlapCount, n => 3 + n),
        new(SettingCatalog.HealthFlapWindow, (l, n) => l with { FlapWindow = TimeSpan.FromSeconds(600 + n) }, s => s.FlapWindow, n => TimeSpan.FromSeconds(600 + n)),
        new(SettingCatalog.HealthLostMinutesPerHour, (l, n) => l with { LostMinutesPerHour = 2 + n }, s => s.LostMinutesPerHour, n => 2 + n),
        new(SettingCatalog.HealthGroupCount, (l, n) => l with { GroupCount = 2 + n }, s => s.GroupCount, n => 2 + n),
        new(SettingCatalog.HealthGroupWindow, (l, n) => l with { GroupWindow = TimeSpan.FromSeconds(60 + n) }, s => s.GroupWindow, n => TimeSpan.FromSeconds(60 + n)),
        new(SettingCatalog.HealthMergeWithin, (l, n) => l with { MergeWithin = TimeSpan.FromSeconds(300 + n) }, s => s.MergeWithin, n => TimeSpan.FromSeconds(300 + n)),
        new(SettingCatalog.PublicUrl, (l, n) => l with { PublicUrl = $"https://nvr{n}.example" }, s => s.PublicUrl, n => new Uri($"https://nvr{n}.example")),
        new(SettingCatalog.LogsAuditDays, (l, n) => l with { LogsAuditDays = 400 + n }, s => s.LogsAuditDays, n => 400 + n),
        new(SettingCatalog.LogsEventDays, (l, n) => l with { LogsEventDays = 20 + n }, s => s.LogsEventDays, n => 20 + n),
        new(SettingCatalog.SessionIdleLimit, (l, n) => l with { SessionIdleLimit = TimeSpan.FromHours(n + 1) }, s => s.SessionIdleLimit, n => TimeSpan.FromHours(n + 1)),
        new(SettingCatalog.SessionLongest, (l, n) => l with { SessionLongest = TimeSpan.FromDays(n + 1) }, s => s.SessionLongest, n => TimeSpan.FromDays(n + 1)),
        new(SettingCatalog.ClockSync, (l, n) => l with { ClockSync = Syncs[n - 1] }, s => s.ClockSync, n => Syncs[n - 1]),
        new(SettingCatalog.ClockNtpServer, (l, n) => l with { ClockNtpServer = $"ntp{n}.example" }, s => s.ClockNtpServer, n => $"ntp{n}.example"),
        new(SettingCatalog.TimeZone, (l, n) => l with { TimeZone = Zones[n - 1] }, s => SettingTimeZones.NameOf(s.TimeZone), n => Zones[n - 1]),
        new(SettingCatalog.TimeClockFormat, (l, n) => l with { TimeClockFormat = n == 2 ? ClockFormat.H24 : ClockFormat.H12 }, s => s.TimeClockFormat, n => n == 2 ? ClockFormat.H24 : ClockFormat.H12),
        new(SettingCatalog.TimeDateFormat, (l, n) => l with { TimeDateFormat = n == 2 ? DateFormat.Dmy : DateFormat.Mdy }, s => s.TimeDateFormat, n => n == 2 ? DateFormat.Dmy : DateFormat.Mdy),
        new(SettingCatalog.DetectionEnabled, (l, n) => l with { DetectionEnabled = n != 2 }, s => s.DetectionEnabled, n => n != 2),
        new(SettingCatalog.DetectionWake, (l, n) => l with { DetectionWake = WakeLists[n - 1] }, s => s.DetectionWake, n => WakeLists[n - 1]),
        new(SettingCatalog.MotionSensitivity, (l, n) => l with { MotionSensitivity = 60 + n }, s => s.MotionSensitivity, n => 60 + n),
        new(SettingCatalog.MotionEventSensitivity, (l, n) => l with { MotionEventSensitivity = 30 + n }, s => s.MotionEventSensitivity, n => 30 + n),
        new(SettingCatalog.DetectionRateFps, (l, n) => l with { DetectionRateFps = n + 5 }, s => s.DetectionRateFps, n => n + 5),
        new(SettingCatalog.DetectionLabels, (l, n) => l with { DetectionLabels = LabelLists[n - 1] }, s => s.DetectionLabels, n => LabelLists[n - 1]),
        new(SettingCatalog.DetectionMinScore, (l, n) => l with { DetectionMinScore = 0.5 + (n / 10.0) }, s => s.DetectionMinScore, n => 0.5 + (n / 10.0)),
        new(SettingCatalog.DetectionMinBoxHeight, (l, n) => l with { DetectionMinBoxHeight = 3 + n }, s => s.DetectionMinBoxHeight, n => 3.0 + n),
        new(SettingCatalog.MotionLookbackSeconds, (l, n) => l with { MotionLookbackSeconds = n / 2.0 }, s => s.MotionLookbackSeconds, n => n / 2.0),
        new(SettingCatalog.PtzAwayAlerts, (l, n) => l with { PtzAwayAlerts = n != 2 }, s => s.PtzAwayAlerts, n => n != 2),
        new(SettingCatalog.DetectionRecheckSkipped, (l, n) => l with { DetectionRecheckSkipped = n != 2 }, s => s.DetectionRecheckSkipped, n => n != 2),
        new(SettingCatalog.HardwareDecode, (l, n) => l with { HardwareDecode = n == 2 ? HardwareDecodeMode.Software : HardwareDecodeMode.Vaapi }, s => s.HardwareDecode, n => n == 2 ? HardwareDecodeMode.Software : HardwareDecodeMode.Vaapi),
        new(SettingCatalog.DetectionModel, (l, n) => l with { DetectionModel = $"model-{n}" }, s => s.DetectionModel, n => $"model-{n}"),
        new(SettingCatalog.NotificationBreakTime, (l, n) => l with { NotificationBreakTime = Seconds(60 + n) }, s => s.NotificationBreakTime, n => Seconds(60 + n)),
        new(SettingCatalog.Plates, (l, n) => l with { Plates = n != 2 }, s => s.Plates, n => n != 2),
        new(SettingCatalog.PlateMinConfidence, (l, n) => l with { PlateMinConfidence = 0.8 + (n * 0.01) }, s => s.PlateMinConfidence, n => 0.8 + (n * 0.01)),
        new(SettingCatalog.PlateMinHeight, (l, n) => l with { PlateMinHeight = 20 + n }, s => s.PlateMinHeight, n => 20 + n),
        new(SettingCatalog.PlateFormats, (l, n) => l with { PlateFormats = PlateFormatLists[n - 1] }, s => s.PlateFormats, n => PlateFormatLists[n - 1]),
        new(SettingCatalog.PlateOwnFormats, (l, n) => l with { PlateOwnFormats = OwnFormats(n) }, s => string.Join(",", s.PlateOwnFormats.Select(f => f.Id + f.Mask)), n => string.Join(",", OwnFormats(n).Select(f => f.Id + f.Mask))),
        new(SettingCatalog.Tier2HourlySeconds, (l, n) => l with { Tier2HourlySeconds = 100 + n }, s => s.Tier2HourlySeconds, n => 100 + n),
        new(SettingCatalog.OvernightFrom, (l, n) => l with { OvernightFrom = $"0{n % 10}:15" }, s => s.OvernightFrom, n => $"0{n % 10}:15"),
        new(SettingCatalog.OvernightTo, (l, n) => l with { OvernightTo = $"1{n % 10}:45" }, s => s.OvernightTo, n => $"1{n % 10}:45"),
        new(SettingCatalog.OvernightSeconds, (l, n) => l with { OvernightSeconds = 1000 + n }, s => s.OvernightSeconds, n => 1000 + n),
        new(SettingCatalog.EventLeadIn, (l, n) => l with { EventLeadIn = Seconds(2 + n) }, s => s.EventLeadIn, n => Seconds(2 + n)),
        new(SettingCatalog.ReplayMaxSeconds, (l, n) => l with { ReplayMax = Seconds(100 + n) }, s => s.ReplayMax, n => Seconds(100 + n)),
        new(SettingCatalog.ReplayPrerollSeconds, (l, n) => l with { ReplayPreroll = Seconds(10 + n) }, s => s.ReplayPreroll, n => Seconds(10 + n)),
        new(SettingCatalog.ReplayLiveImpactPercent, (l, n) => l with { ReplayLiveImpactPercent = 20 + n }, s => s.ReplayLiveImpactPercent, n => 20 + n),
        new(SettingCatalog.FaceMatchThreshold, (l, n) => l with { FaceMatchThreshold = 0.6 + (n * 0.01) }, s => s.FaceMatchThreshold, n => 0.6 + (n * 0.01)),
        new(SettingCatalog.FaceMinSize, (l, n) => l with { FaceMinSize = 60 + n }, s => s.FaceMinSize, n => 60 + n),
        new(SettingCatalog.FaceMiddleTier, (l, n) => l with { FaceMiddleTier = n == 2 ? MiddleTierMode.On : MiddleTierMode.Off }, s => s.FaceMiddleTier, n => n == 2 ? MiddleTierMode.On : MiddleTierMode.Off),
        new(SettingCatalog.FaceEmbeddingDays, (l, n) => l with { FaceEmbeddingDays = 20 + n }, s => s.FaceEmbeddingDays, n => 20 + n),
        new(SettingCatalog.FaceListCooldown, (l, n) => l with { FaceListCooldown = Seconds(120 + n) }, s => s.FaceListCooldown, n => Seconds(120 + n)),
        new(SettingCatalog.FaceHighMargin, (l, n) => l with { FaceHighMargin = 0.06 + (n * 0.01) }, s => s.FaceHighMargin, n => 0.06 + (n * 0.01)),
        new(SettingCatalog.DetectionKeepWeak, (l, n) => l with { DetectionKeepWeak = n != 2 }, s => s.DetectionKeepWeak, n => n != 2),
        new(SettingCatalog.DetectionWeakFloor, (l, n) => l with { DetectionWeakFloor = 0.1 + (n * 0.05) }, s => s.DetectionWeakFloor, n => 0.1 + (n * 0.05)),
        new(SettingCatalog.DetectionWeakDays, (l, n) => l with { DetectionWeakDays = 3 + n }, s => s.DetectionWeakDays, n => 3 + n),
        new(SettingCatalog.AutotrackEnabled, (l, n) => l with { AutotrackEnabled = n != 2 }, s => s.AutotrackEnabled, n => n != 2),
        new(SettingCatalog.AutotrackMoveMode, (l, n) => l with { AutotrackMoveMode = AutotrackModes[n - 1] }, s => s.AutotrackMoveMode, n => AutotrackModes[n - 1]),
        new(SettingCatalog.AutotrackAim, (l, n) => l with { AutotrackAim = AutotrackAims[n - 1] }, s => s.AutotrackAim, n => AutotrackAims[n - 1]),
        new(SettingCatalog.AutotrackDeadZone, (l, n) => l with { AutotrackDeadZone = 0.1 + (n * 0.05) }, s => s.AutotrackDeadZone, n => 0.1 + (n * 0.05)),
        new(SettingCatalog.AutotrackLostAfter, (l, n) => l with { AutotrackLostAfter = Seconds(5 + n) }, s => s.AutotrackLostAfter, n => Seconds(5 + n)),
        new(SettingCatalog.AutotrackCooldown, (l, n) => l with { AutotrackCooldown = Seconds(20 + n) }, s => s.AutotrackCooldown, n => Seconds(20 + n)),
        new(SettingCatalog.AutotrackMaxDuration, (l, n) => l with { AutotrackMaxDuration = Seconds(100 + n) }, s => s.AutotrackMaxDuration, n => Seconds(100 + n)),
        new(SettingCatalog.AutotrackReturnPreset, (l, n) => l with { AutotrackReturnPreset = $"slot:{n}" }, s => s.AutotrackReturnPreset, n => $"slot:{n}"),
        new(SettingCatalog.AutotrackZoom, (l, n) => l with { AutotrackZoom = n != 2 }, s => s.AutotrackZoom, n => n != 2),
        new(SettingCatalog.AutotrackPreferPeople, (l, n) => l with { AutotrackPreferPeople = n == 2 }, s => s.AutotrackPreferPeople, n => n == 2),
        new(SettingCatalog.AutotrackFollowEverything, (l, n) => l with { AutotrackFollowEverything = n != 2 }, s => s.AutotrackFollowEverything, n => n != 2),
        new(SettingCatalog.SmartSearch, (l, n) => l with { SmartSearch = n != 2 }, s => s.SmartSearch, n => n != 2),
        new(SettingCatalog.SmartSearchSceneInterval, (l, n) => l with { SmartSearchSceneInterval = Seconds(100 + n) }, s => s.SmartSearchSceneInterval, n => Seconds(100 + n)),
        new(SettingCatalog.SmartSearchSceneEventGap, (l, n) => l with { SmartSearchSceneEventGap = Seconds(20 + n) }, s => s.SmartSearchSceneEventGap, n => Seconds(20 + n)),
        new(SettingCatalog.SmartSearchSceneChange, (l, n) => l with { SmartSearchSceneChange = 10 + n }, s => s.SmartSearchSceneChange, n => 10 + n),
        new(SettingCatalog.SmartSearchMinConfidence, (l, n) => l with { SmartSearchMinConfidence = 0.55 + (n * 0.1) }, s => s.SmartSearchMinConfidence, n => 0.55 + (n * 0.1)),
        new(SettingCatalog.SmartSearchVectorDays, (l, n) => l with { SmartSearchVectorDays = 10 + n }, s => s.SmartSearchVectorDays, n => 10 + n),
        new(SettingCatalog.SmartSearchModel, (l, n) => l with { SmartSearchModel = $"embed-{n}" }, s => s.SmartSearchModel, n => $"embed-{n}"),
        new(SettingCatalog.UpdatesCheck, (l, n) => l with { UpdatesCheck = n == 2 }, s => s.UpdatesCheck, n => n == 2),
        new(SettingCatalog.UpdatesChannel, (l, n) => l with { UpdatesChannel = n == 2 ? UpdateChannel.Stable : UpdateChannel.Beta }, s => s.UpdatesChannel, n => n == 2 ? UpdateChannel.Stable : UpdateChannel.Beta),
        new(SettingCatalog.UpdatesCheckInterval, (l, n) => l with { UpdatesCheckInterval = TimeSpan.FromHours(1 + n) }, s => s.UpdatesCheckInterval, n => TimeSpan.FromHours(1 + n)),
        new(SettingCatalog.UpdatesAuto, (l, n) => l with { UpdatesAuto = n == 2 ? UpdateAuto.Off : UpdateAuto.Install }, s => s.UpdatesAuto, n => n == 2 ? UpdateAuto.Off : UpdateAuto.Install),
        new(SettingCatalog.UpdatesMinAgeDays, (l, n) => l with { UpdatesMinAgeDays = 5 + n }, s => s.UpdatesMinAgeDays, n => 5 + n),
        new(SettingCatalog.UpdatesWindow, (l, n) => l with { UpdatesWindow = $"0{n}:15" }, s => s.UpdatesWindow, n => $"0{n}:15"),
    }.ToDictionary(probe => probe.Info.Path, StringComparer.Ordinal);

    public static TheoryData<string, bool, bool, bool> EveryLayerCombination
    {
        get
        {
            var data = new TheoryData<string, bool, bool, bool>();
            foreach (string path in Probes.Keys)
            {
                for (int mask = 0; mask < 8; mask++)
                {
                    data.Add(path, (mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(EveryLayerCombination))]
    public void The_latest_layer_that_may_set_a_setting_wins(string path, bool inGlobal, bool inCamera, bool inMode)
    {
        Probe probe = Probes[path];
        SettingsLayer global = inGlobal ? probe.Set(SettingsLayer.Empty, 1) : SettingsLayer.Empty;
        SettingsLayer? camera = inCamera ? probe.Set(SettingsLayer.Empty, 2) : null;
        SettingsLayer? mode = inMode ? probe.Set(SettingsLayer.Empty, 3) : null;

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera, mode);

        // A value at a layer the setting does not belong to is ignored, not applied.
        SettingLayer winner =
            inMode && probe.Info.AllowedAt(SettingLayer.Mode) ? SettingLayer.Mode
            : inCamera && probe.Info.AllowedAt(SettingLayer.Camera) ? SettingLayer.Camera
            : inGlobal && probe.Info.AllowedAt(SettingLayer.Global) ? SettingLayer.Global
            : SettingLayer.Default;
        object? expected = winner == SettingLayer.Default ? probe.Read(Defaults) : probe.Value((int)winner);

        Assert.Equal(expected, probe.Read(resolved.Settings));
        Assert.Equal(new SettingSource(winner, path), resolved.Sources[path]);
    }

    [Fact]
    public void The_probes_cover_every_setting()
    {
        IEnumerable<string> expected = SettingCatalog.All
            .Select(info => info.Path);

        Assert.Equal(expected.Order(StringComparer.Ordinal), Probes.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_probe_sets_a_first_value_that_differs_from_the_default()
    {
        Assert.All(Probes.Values, probe => Assert.NotEqual(probe.Read(Defaults), probe.Value(1)));
    }

    [Fact]
    public void An_event_mode_no_layer_sets_is_the_share_under_both_strategies_and_a_stored_one_wins()
    {
        // The Standard preset (everything as space allows) is the default under Automatic and Fixed days alike.
        EffectiveSettings automatic = SettingsResolver.Resolve(BuiltInDefaults.Settings, SettingsLayer.Empty).Settings;
        EffectiveSettings fixedDays = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { RetentionStrategy = RetentionStrategy.Days }).Settings;
        EffectiveSettings fixedOff = SettingsResolver.Resolve(
            BuiltInDefaults.Settings, new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionEventMode = RetentionEventMode.Off }).Settings;

        Assert.Equal(RetentionEventMode.Share, automatic.RetentionEventMode);
        Assert.Equal(RetentionEventMode.Share, fixedDays.RetentionEventMode);
        Assert.Equal(RetentionEventMode.Off, fixedOff.RetentionEventMode);
    }

    [Fact]
    public void The_built_in_defaults_are_the_table_the_owner_accepted()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        Assert.Equal(RecordingMode.Always, d.Mode);
        Assert.Equal(RecordedStreams.Both, d.Streams);
        Assert.Equal(90, d.SpaceLimitPercent);
        Assert.Null(d.SpaceLimitBytes);
        Assert.Equal(30, d.RetentionTotalDays);
        Assert.False(d.RetentionTiered);
        Assert.Equal(14, d.RetentionHighQualityDays);
        Assert.Equal(RetentionEventMode.Share, d.RetentionEventMode);
        Assert.Equal((30, 30, 20), (d.RetentionEventHqDays, d.RetentionEventLqDays, d.RetentionEventSpacePercent));
        Assert.Equal((RetentionEventQuality.Split, false, 30), (d.RetentionEventQuality, d.RetentionEventQualityOwn, d.RetentionEventHqShare));
        Assert.Null(d.EventProtectionDays);

        // The retention grid's four caps: none, so every camera keeps what it kept before them.
        Assert.Equal<int?[]>([null, null, null, null], [d.RetentionCapRegularHq, d.RetentionCapRegularLq, d.RetentionCapEventHq, d.RetentionCapEventLq]);
        Assert.Equal(Seconds(5), d.PreRoll);
        Assert.Equal(Seconds(10), d.PostRoll);
        Assert.False(d.Audio);
        Assert.Empty(d.PreferVideoCodecs);
        Assert.Empty(d.PreferAudioCodecs);
        Assert.Equal(100, d.TalkVolume);
        Assert.Null(d.AudioRetentionDays);
        Assert.Equal(Seconds(60), d.SegmentLength);
        Assert.Equal(SlowDiskPriority.ProtectLowQuality, d.SlowDiskPriority);
        Assert.Null(d.WriteQueueBudgetBytes);
        Assert.Equal(20, d.LockedShareWarningPercent);
    }

    [Fact]
    public void The_defaults_the_accepted_table_does_not_cover_are_the_declared_ones()
    {
        EffectiveSettings d = BuiltInDefaults.Settings;

        // The media host's own silence timeout.
        Assert.Equal(Seconds(20), d.MainSilenceTimeout);
        Assert.Equal(Seconds(20), d.SubSilenceTimeout);

        // Coordinator rulings.
        Assert.Equal(TimeSpan.FromMinutes(10), d.HoldWindow);
        Assert.Equal(TimeSpan.FromMinutes(10), d.MaxEventDuration);
        Assert.Equal(UnknownFaceRetention.OfDays(14), d.UnknownFaceRetention);
        Assert.Equal("none", d.Jurisdiction);

        // Face recognition is off until switched on.
        Assert.False(d.FaceRecognition);

        // A camera's HTTPS certificate is trusted on first use. Multicast
        // discovery is on, the network scan off, and its range is the box's own network.
        Assert.Equal(CameraTlsTrust.TrustOnFirstUse, d.TlsTrust);
        Assert.True(d.Multicast);
        Assert.False(d.NetworkScan);
        Assert.Equal(string.Empty, d.NetworkScanRange);

        // Release plumbing: the version check is on by default, stable releases only, once a day.
        Assert.True(d.UpdatesCheck);
        Assert.Equal(UpdateChannel.Stable, d.UpdatesChannel);
        Assert.Equal(TimeSpan.FromHours(24), d.UpdatesCheckInterval);

        // Release plumbing, Task 10: automatic updates notify (no install) until an admin chooses install; their window opens at 03:00, and a release waits 3 days.
        Assert.Equal(UpdateAuto.Notify, d.UpdatesAuto);
        Assert.Equal(3, d.UpdatesMinAgeDays);
        Assert.Equal("03:00", d.UpdatesWindow);

        // Task 52 and Task 79: tiles seamless, sub in the grid and main in the large view.
        Assert.True(d.SeamlessTiles);
        Assert.Equal(LiveQuality.Auto, d.LiveQuality);
        Assert.True(d.PtzEnabled);
        Assert.Equal(TimeSpan.Zero, d.PtzReturnHomeAfter);

        // Task 89: a camera goes the way it is told, with the joystick, and a held button moves at half speed.
        Assert.False(d.PtzSwapAxes);
        Assert.False(d.PtzInvertPan);
        Assert.False(d.PtzInvertTilt);
        Assert.Equal(PtzPad.Joystick, d.PtzPad);
        Assert.Equal(PtzMoveMode.Auto, d.PtzMoveMode);
        Assert.Equal(0.5, d.PtzButtonSpeed);

        // The PTZ view shares are unset until a camera is calibrated: the absolute move then takes the rough ones.
        Assert.Null(d.PtzViewPanShare);
        Assert.Null(d.PtzViewTiltShare);
        Assert.Equal(CameraTimestamps.Auto, d.Timestamps);

        // Task 63 and Task 79: labels on hover, no dimming; the whole picture, Fit.
        Assert.Equal(LiveLabels.Hover, d.LiveLabels);
        Assert.False(d.DimWhenCatchingUp);
        Assert.True(d.ThumbnailsFollowPlayback);
        Assert.Equal(PictureFit.Contain, d.LiveFit);

        // Phase 1b: a stream is down after 30 s (recording health), the logs keep a year and three months, cameras follow the box's clock.
        Assert.Equal(TimeSpan.FromSeconds(30), d.StreamDownAfter);
        Assert.Null(d.PublicUrl);
        Assert.Equal((365, 90), (d.LogsAuditDays, d.LogsEventDays));
        Assert.Equal(ClockSyncMode.Box, d.ClockSync);
        Assert.Null(d.ClockNtpServer);
        Assert.Equal((ClockFormat.H24, DateFormat.Dmy), (d.TimeClockFormat, d.TimeDateFormat));

        // 1d D20: detection off, the box's own motion, 50, 5 fps, every label, 0.5, 3 %, no whole-frame alerts away from home;
        // the decoder picks itself and the model is the registry's default (Task 9).
        Assert.False(d.DetectionEnabled);
        Assert.Equal(["motion"], d.DetectionWake);
        Assert.Equal((50, 50, 5), (d.MotionSensitivity, d.MotionEventSensitivity, d.DetectionRateFps));
        Assert.Equal(["person", "vehicle", "animal"], d.DetectionLabels);
        Assert.Equal((0.5, 3.0), (d.DetectionMinScore, d.DetectionMinBoxHeight));
        Assert.False(d.PtzAwayAlerts);
        Assert.False(d.DetectionRecheckSkipped);
        Assert.Equal(HardwareDecodeMode.Auto, d.HardwareDecode);
        Assert.Equal(RegistryDefault(), d.DetectionModel);
        Assert.Equal(TimeSpan.FromSeconds(60), d.NotificationBreakTime);
        Assert.Equal(TimeSpan.FromSeconds(2), d.EventLeadIn);
        Assert.Equal((0.28, 80, MiddleTierMode.Auto, 14), (d.FaceMatchThreshold, d.FaceMinSize, d.FaceMiddleTier, d.FaceEmbeddingDays));
        // A face list without a break of its own starts at the break (1h Task 11).
        Assert.Equal(d.NotificationBreakTime, d.FaceListCooldown);
        Assert.Equal(0.05, d.FaceHighMargin);

        // Nothing is switched off or added until someone does so.
        Assert.Empty(d.LogRules);
    }

    [Fact]
    public void A_mode_may_change_exactly_automatic_autotrack_and_the_recording_mode()
    {
        IEnumerable<string> modeLevel = SettingCatalog.All.Where(info => info.AllowedAt(SettingLayer.Mode)).Select(info => info.Path);

        // Home and Away, Task 3: the mode's disabled alert rules are retired. Task 4: autotrack.enabled, which automatic follows alone read.
        Assert.Equal(["autotrack.enabled", "recording.mode"], modeLevel.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_layer_property_is_one_catalog_setting_and_the_other_way_round()
    {
        // The event-recording family has a path per source and kind, not one catalog entry; its own tests are in EventRecordSettingsTests.
        string[] properties =
        [
            .. typeof(SettingsLayer).GetProperties()
                .Where(property => property.GetMethod?.IsStatic == false && property.Name != nameof(SettingsLayer.EventRecording))
                .Select(property => property.Name),
        ];
        var setBy = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (Probe probe in Probes.Values)
        {
            SettingsLayer layer = probe.Set(SettingsLayer.Empty, 1);
            string property = Assert.Single(properties, name => typeof(SettingsLayer).GetProperty(name)!.GetValue(layer) is not null);
            setBy.Add(property, probe.Info.Path);
        }

        // One property per probe, the probes cover the catalog (see the test above), so the three sets match.
        Assert.Equal(properties.Order(StringComparer.Ordinal), setBy.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(SettingCatalog.All.Count, properties.Length);
        Assert.Equal(
            properties.Length,
            typeof(EffectiveSettings).GetProperties().Count(property => property.SetMethod is not null && property.GetMethod?.IsStatic == false && property.Name != nameof(EffectiveSettings.EventRecording)));
    }

    [Fact]
    public void A_camera_turns_the_boxs_event_footage_mode_off_by_its_own_value_and_the_source_says_so()
    {
        var global = new SettingsLayer { RetentionEventMode = RetentionEventMode.Days, RetentionEventHqDays = 90 };
        var camera = new SettingsLayer { RetentionEventMode = RetentionEventMode.Off };

        ResolvedSettings inherited = SettingsResolver.Resolve(Defaults, global, SettingsLayer.Empty);
        ResolvedSettings own = SettingsResolver.Resolve(Defaults, global, camera);

        Assert.Equal(90, inherited.Settings.EventProtectionDays);
        Assert.Equal(0, own.Settings.EventProtectionDays);
        Assert.Equal(new SettingSource(SettingLayer.Camera, SettingPaths.RetentionEventMode), own.Sources[SettingPaths.RetentionEventMode]);
        Assert.Equal(new SettingSource(SettingLayer.Global, SettingPaths.RetentionEventHqDays), own.Sources[SettingPaths.RetentionEventHqDays]);
    }

    [Fact]
    public void The_byte_limits_can_be_unset_at_the_global_layer_and_the_source_says_so()
    {
        EffectiveSettings defaults = Defaults with { SpaceLimitBytes = 5_000_000, WriteQueueBudgetBytes = 128L * 1024 * 1024 };
        var global = new SettingsLayer { SpaceLimitBytes = OptionalValue.Unset<long>(), WriteQueueBudgetBytes = OptionalValue.Unset<long>() };

        ResolvedSettings resolved = SettingsResolver.Resolve(defaults, global);

        Assert.Null(resolved.Settings.SpaceLimitBytes);
        Assert.Null(resolved.Settings.WriteQueueBudgetBytes);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.SpaceLimitBytes].Layer);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.WriteQueueBudgetBytes].Layer);
        Assert.Equal(5_000_000, SettingsResolver.Resolve(defaults, SettingsLayer.Empty).Settings.SpaceLimitBytes);
    }

    [Fact]
    public void An_optional_value_is_a_value_or_unset_and_unset_is_its_default()
    {
        OptionalValue<int> ninety = 90;

        Assert.True(ninety.HasValue);
        Assert.Equal(90, ninety.Value);
        Assert.False(OptionalValue.Unset<int>().HasValue);
        Assert.Null(OptionalValue.Unset<int>().Value);
        Assert.Equal(default, OptionalValue.Unset<int>());
        Assert.Equal(ninety, OptionalValue.From<int>(90));
        Assert.Equal(OptionalValue.Unset<int>(), OptionalValue.From<int>(null));
        Assert.NotEqual(new OptionalValue<int>(0), OptionalValue.Unset<int>());
    }

    [Theory]
    [InlineData(RetentionEventMode.Off, RetentionEventQuality.Split, 0)]
    [InlineData(RetentionEventMode.Days, RetentionEventQuality.Split, 90)]
    [InlineData(RetentionEventMode.Days, RetentionEventQuality.High, 90)]
    [InlineData(RetentionEventMode.Days, RetentionEventQuality.Low, 7)]
    [InlineData(RetentionEventMode.Share, RetentionEventQuality.Split, null)]
    public void Event_footage_is_protected_for_the_days_of_the_streams_its_mode_keeps(RetentionEventMode mode, RetentionEventQuality quality, int? days)
    {
        var camera = new SettingsLayer { RetentionEventMode = mode, RetentionEventQuality = quality, RetentionEventHqDays = 90, RetentionEventLqDays = 7 };

        Assert.Equal(days, SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera).Settings.EventProtectionDays);
    }

    [Fact]
    public void The_main_stream_is_kept_for_the_high_quality_days_only_when_the_feature_is_on()
    {
        var global = new SettingsLayer { RetentionTotalDays = 30, RetentionHighQualityDays = 7 };
        var camera = new SettingsLayer { RetentionTiered = true };

        Assert.Equal(30, SettingsResolver.Resolve(Defaults, global).Settings.MainRetentionDays);
        Assert.Equal(7, SettingsResolver.Resolve(Defaults, global, camera).Settings.MainRetentionDays);
    }

    [Fact]
    public void A_mode_changes_the_recording_mode_and_nothing_else()
    {
        var camera = new SettingsLayer { RetentionTotalDays = 20, PreRoll = Seconds(7) };
        var away = new SettingsLayer
        {
            Mode = RecordingMode.EventsOnly,
            RetentionTotalDays = 1,
            RetentionEventMode = RetentionEventMode.Days,
            PreRoll = Seconds(1),
            Audio = true,
        };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera, away);

        Assert.Equal(RecordingMode.EventsOnly, resolved.Settings.Mode);
        Assert.Equal(20, resolved.Settings.RetentionTotalDays);
        Assert.Equal(RetentionEventMode.Share, resolved.Settings.RetentionEventMode);
        Assert.Equal(Seconds(7), resolved.Settings.PreRoll);
        Assert.False(resolved.Settings.Audio);
    }

    [Fact]
    public void With_empty_layers_every_setting_is_the_default_and_says_so()
    {
        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty);

        Assert.All(Probes.Values, probe => Assert.Equal(probe.Read(Defaults), probe.Read(resolved.Settings)));
        Assert.Equal(Probes.Count, resolved.Sources.Count);
        Assert.All(resolved.Sources, source => Assert.Equal(new SettingSource(SettingLayer.Default, source.Key), source.Value));
    }

    [Fact]
    public void The_sources_cannot_be_changed_by_whoever_receives_them()
    {
        var camera = new SettingsLayer { PostRoll = Seconds(60) };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera);

        Assert.IsNotType<Dictionary<string, SettingSource>>(resolved.Sources);
        var asCollection = Assert.IsAssignableFrom<ICollection<KeyValuePair<string, SettingSource>>>(resolved.Sources);
        Assert.True(asCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => asCollection.Clear());
    }

    [Fact]
    public void Settings_in_different_layers_resolve_independently()
    {
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, PreRoll = Seconds(5), RetentionTotalDays = 7 };
        var camera = new SettingsLayer { PreRoll = Seconds(15), Audio = true };
        var mode = new SettingsLayer { Mode = RecordingMode.Never };

        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, global, camera, mode);

        Assert.Equal(RecordingMode.Never, resolved.Settings.Mode);
        Assert.Equal(Seconds(15), resolved.Settings.PreRoll);
        Assert.True(resolved.Settings.Audio);
        Assert.Equal(7, resolved.Settings.RetentionTotalDays);
        Assert.Equal(Defaults.PostRoll, resolved.Settings.PostRoll);
        Assert.Equal(SettingLayer.Mode, resolved.Sources[SettingPaths.Mode].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.PreRoll].Layer);
        Assert.Equal(SettingLayer.Camera, resolved.Sources[SettingPaths.Audio].Layer);
        Assert.Equal(SettingLayer.Global, resolved.Sources[SettingPaths.RetentionTotalDays].Layer);
        Assert.Equal(SettingLayer.Default, resolved.Sources[SettingPaths.PostRoll].Layer);
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    private static LogRuleSetting[] Rules(int n) => [new LogRuleSetting((LogSeverity)n, CategoryPrefix: "Bullseye.Media")];

    private static OwnPlateFormat[] OwnFormats(int n) => [new OwnPlateFormat($"own-f{n}", $"F{n}", null, "latin", new string('9', n), null, [new OwnPlateSet("W", "Q")])];


    private static UnknownFaceRetention Faces(int n) => n == 2 ? UnknownFaceRetention.Indefinite : UnknownFaceRetention.OfDays(n);
}
