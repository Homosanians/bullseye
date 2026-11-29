using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Talk;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class DesiredConfigurationBuilderTests
{
    private static readonly DateTimeOffset Created = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    private static CameraRecord Camera(string id) => new(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Created);

    private static CameraSecret Two(string id) => new("viewer", "sim-password", new Uri($"rtsp://192.0.2.10/{id}/main"), new Uri($"rtsp://192.0.2.10/{id}/sub"));

    private static Wire.DesiredConfiguration Build(SettingsLayer? global = null, Dictionary<string, SettingsLayer>? layers = null, Func<string, CameraSecret>? secret = null, params string[] cameras) =>
        DesiredConfigurationBuilder.Build(5, [.. cameras.Select(Camera)], secret ?? Two, global ?? SettingsLayer.Empty, layers ?? []);

    [Fact]
    public void With_no_settings_the_built_in_defaults_are_sent()
    {
        Wire.DesiredConfiguration desired = Build(cameras: "gate");

        Assert.Equal((5L, 60, 90d, Wire.SlowDiskPriority.ProtectLowQuality), (desired.Version, desired.SegmentSeconds, desired.SpaceLimitPercent, desired.SlowDiskPriority));
        Assert.Equal(Wire.ContractRevision.Current, desired.ContractRevision);
        Assert.False(desired.HasSpaceLimitBytes);
        Assert.False(desired.HasWriteQueueBudgetBytes);
        Assert.Equal((30, false), (desired.GlobalRetention.TotalDays, desired.GlobalRetention.Tiered));
        Wire.CameraSettings gate = Assert.Single(desired.Cameras);
        Assert.Equal(("gate", "viewer", "sim-password"), (gate.Id, gate.UserName, gate.Password));
        Assert.Equal(
            [(Wire.StreamRole.Main, "rtsp://192.0.2.10/gate/main", 20, true), (Wire.StreamRole.Sub, "rtsp://192.0.2.10/gate/sub", 20, true)],
            gate.Streams.Select(stream => (stream.Role, stream.Address, stream.SilenceSeconds, stream.Recorded)));
        Assert.All(gate.Streams, stream => Assert.True(stream.HasSilenceSeconds));
        Assert.False(gate.Retention.HasEventDays);
        Assert.False(gate.Retention.HasHighQualityDays);
    }

    [Fact]
    public void The_strategy_is_sent_as_set_and_the_automatic_one_is_the_default()
    {
        Assert.Equal(Wire.RetentionStrategy.Space, Build(cameras: "gate").RetentionStrategy);
        Assert.Equal(Wire.RetentionStrategy.Days, Build(new SettingsLayer { RetentionStrategy = RetentionStrategy.Days }, cameras: "gate").RetentionStrategy);
        Assert.Equal(Wire.RetentionStrategy.Space, Build(new SettingsLayer { RetentionStrategy = RetentionStrategy.Space }, cameras: "gate").RetentionStrategy);
    }

    [Fact]
    public void The_sharing_and_the_split_are_always_sent_explicitly_with_a_cameras_own_split_beating_the_global_one()
    {
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { RetentionQualitySplit = RetentionQualitySplit.Space } };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(new SettingsLayer { RetentionCameraSharing = RetentionCameraSharing.EqualSpace }, layers, cameras: ["gate", "yard"]);

        Assert.Equal(Wire.CameraSharing.EqualTime, plain.CameraSharing);
        Assert.Equal(Wire.QualitySplit.Time, plain.GlobalRetention.QualitySplit);
        Assert.Equal(Wire.CameraSharing.EqualSpace, set.CameraSharing);
        Assert.Equal(Wire.QualitySplit.Space, set.Cameras[0].Retention.QualitySplit);
        Assert.Equal(Wire.QualitySplit.Time, set.Cameras[1].Retention.QualitySplit);
    }

    [Fact]
    public void The_share_is_always_sent_and_the_cap_only_when_it_is_set_with_a_cameras_own_beating_the_global_one()
    {
        var global = new SettingsLayer { RetentionHighQualityShare = 50, RetentionMaxDays = 90 };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { RetentionHighQualityShare = 80, RetentionMaxDays = OptionalValue.Unset<int>() },
        };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "yard"]);

        Assert.Equal(30, plain.GlobalRetention.HighQualityPercent);
        Assert.False(plain.GlobalRetention.HasMaxDays);
        Assert.Equal((50, 90), (set.GlobalRetention.HighQualityPercent, set.GlobalRetention.MaxDays));

        // The gate sets its own share, and says it has no cap; the yard follows the global ones.
        Assert.Equal(80, set.Cameras[0].Retention.HighQualityPercent);
        Assert.False(set.Cameras[0].Retention.HasMaxDays);
        Assert.Equal((50, 90), (set.Cameras[1].Retention.HighQualityPercent, set.Cameras[1].Retention.MaxDays));
    }

    [Fact]
    public void The_caps_are_sent_in_hours_and_an_unset_cap_is_absent()
    {
        var global = new SettingsLayer { RetentionCapRegularHq = 12, RetentionCapEventLq = 168 };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { RetentionCapRegularHq = OptionalValue.Unset<int>(), RetentionCapRegularLq = 36, RetentionCapEventHq = 336 },
        };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "yard"]);

        // Nothing set: no field, so a media core reads no cap, as before the caps existed.
        Wire.RetentionSettings none = plain.GlobalRetention;
        Assert.Equal((false, false, false, false), (none.HasCapRegularHqHours, none.HasCapRegularLqHours, none.HasCapEventHqHours, none.HasCapEventLqHours));
        Wire.RetentionSettings plainGate = plain.Cameras[0].Retention;
        Assert.Equal((false, false, false, false), (plainGate.HasCapRegularHqHours, plainGate.HasCapRegularLqHours, plainGate.HasCapEventHqHours, plainGate.HasCapEventLqHours));

        Assert.Equal((12, 168), (set.GlobalRetention.CapRegularHqHours, set.GlobalRetention.CapEventLqHours));
        Assert.Equal((false, false), (set.GlobalRetention.HasCapRegularLqHours, set.GlobalRetention.HasCapEventHqHours));

        // The gate unsets the global HQ cap and sets its own others; the yard follows the global ones.
        Wire.RetentionSettings gate = set.Cameras[0].Retention;
        Assert.False(gate.HasCapRegularHqHours);
        Assert.Equal((36, 336, 168), (gate.CapRegularLqHours, gate.CapEventHqHours, gate.CapEventLqHours));
        Wire.RetentionSettings yard = set.Cameras[1].Retention;
        Assert.Equal((12, 168), (yard.CapRegularHqHours, yard.CapEventLqHours));
        Assert.Equal((false, false), (yard.HasCapRegularLqHours, yard.HasCapEventHqHours));
    }

    [Fact]
    public void The_event_footage_values_are_always_sent_with_a_cameras_own_beating_the_global_ones_and_no_old_field()
    {
        var global = new SettingsLayer
        {
            RetentionEventMode = RetentionEventMode.Share,
            RetentionEventHqDays = 60,
            RetentionEventLqDays = 14,
            RetentionEventSpacePercent = 40,
            RetentionEventQuality = RetentionEventQuality.Split,
            RetentionEventQualityOwn = true,
            RetentionEventHqShare = 70,
        };
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { RetentionEventMode = RetentionEventMode.Days, RetentionEventQuality = RetentionEventQuality.Low } };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "yard"]);

        Wire.RetentionSettings defaults = plain.GlobalRetention;
        Assert.Equal((Wire.EventFootageMode.Share, 30, 30, 20), (defaults.EventMode, defaults.EventHqDays, defaults.EventLqDays, defaults.EventSpacePercent));
        Assert.Equal((Wire.EventFootageQuality.Split, false, 30), (defaults.EventQuality, defaults.EventQualityOwn, defaults.EventHqPercent));
        Assert.False(defaults.HasEventDays || defaults.HasAlertHqDays || defaults.HasEventPercent);
        Assert.Equal((Wire.EventFootageMode.Days, Wire.EventFootageQuality.Low, 60), (set.Cameras[0].Retention.EventMode, set.Cameras[0].Retention.EventQuality, set.Cameras[0].Retention.EventHqDays));
        Wire.RetentionSettings yard = set.Cameras[1].Retention;
        Assert.Equal((Wire.EventFootageMode.Share, 40, true, 70, 14), (yard.EventMode, yard.EventSpacePercent, yard.EventQualityOwn, yard.EventHqPercent, yard.EventLqDays));
    }

    [Fact]
    public void The_audio_retention_is_sent_only_when_it_is_set_with_a_cameras_own_beating_the_global_one()
    {
        var global = new SettingsLayer { AudioRetentionDays = 7 };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { AudioRetentionDays = 2 },
            ["door"] = new() { AudioRetentionDays = OptionalValue.Unset<int>() },
        };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "door", "yard"]);

        Assert.False(plain.GlobalRetention.HasAudioRetentionDays);
        Assert.Equal(7, set.GlobalRetention.AudioRetentionDays);
        Assert.Equal(2, set.Cameras[0].Retention.AudioRetentionDays);
        Assert.False(set.Cameras[1].Retention.HasAudioRetentionDays);
        Assert.Equal(7, set.Cameras[2].Retention.AudioRetentionDays);
    }

    [Fact]
    public void The_hold_window_is_sent_for_events_only_alone_with_a_cameras_own_mode_beating_the_global_one()
    {
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, HoldWindow = TimeSpan.FromMinutes(20) };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { Mode = RecordingMode.Always },
            ["door"] = new() { Mode = RecordingMode.Never },
            ["yard"] = new() { HoldWindow = TimeSpan.FromMinutes(5) },
        };
        var porch = new Dictionary<string, SettingsLayer> { ["porch"] = new() { Mode = RecordingMode.EventsOnly } };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "door", "yard", "porch"]);
        Wire.DesiredConfiguration one = Build(layers: porch, cameras: ["gate", "porch"]);

        Assert.False(plain.GlobalRetention.HasHoldSeconds || plain.Cameras[0].Retention.HasHoldSeconds);
        // The global retention is what a removed or refused camera's footage ages by: it never holds.
        Assert.False(set.GlobalRetention.HasHoldSeconds);
        Assert.False(set.Cameras[0].Retention.HasHoldSeconds);
        Assert.False(set.Cameras[1].Retention.HasHoldSeconds);
        Assert.Equal((300, 1200), (set.Cameras[2].Retention.HoldSeconds, set.Cameras[3].Retention.HoldSeconds));
        Assert.False(one.GlobalRetention.HasHoldSeconds || one.Cameras[0].Retention.HasHoldSeconds);
        Assert.Equal(600, one.Cameras[1].Retention.HoldSeconds);
    }

    [Fact]
    public void A_hold_window_saved_under_two_minutes_before_that_rule_is_sent_as_two_minutes()
    {
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, HoldWindow = TimeSpan.FromSeconds(30) };

        Wire.DesiredConfiguration set = Build(global, cameras: "gate");

        Assert.Equal(120, set.Cameras[0].Retention.HoldSeconds);
    }

    [Fact]
    public void A_hold_window_shorter_than_the_pre_roll_is_sent_as_the_pre_roll_so_the_pre_roll_is_always_there()
    {
        var global = new SettingsLayer { Mode = RecordingMode.EventsOnly, HoldWindow = TimeSpan.FromMinutes(2), PreRoll = TimeSpan.FromMinutes(5) };

        Wire.DesiredConfiguration set = Build(global, cameras: "gate");

        Assert.Equal(300, set.Cameras[0].Retention.HoldSeconds);
    }

    [Fact]
    public void A_cameras_layer_beats_the_global_one_for_that_camera_only()
    {
        var global = new SettingsLayer { RetentionTotalDays = 14, SpaceLimitBytes = 500, SlowDiskPriority = SlowDiskPriority.Equal, SegmentLength = TimeSpan.FromSeconds(30) };
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { RetentionTotalDays = 90, RetentionTiered = true, RetentionHighQualityDays = 7, MainSilenceTimeout = TimeSpan.FromSeconds(45) } };

        Wire.DesiredConfiguration desired = Build(global, layers, cameras: ["gate", "yard"]);

        Assert.Equal((30, 500L, Wire.SlowDiskPriority.Equal, 14), (desired.SegmentSeconds, desired.SpaceLimitBytes, desired.SlowDiskPriority, desired.GlobalRetention.TotalDays));
        Assert.Equal((90, true, 7), (desired.Cameras[0].Retention.TotalDays, desired.Cameras[0].Retention.Tiered, desired.Cameras[0].Retention.HighQualityDays));
        Assert.Equal(45, desired.Cameras[0].Streams[0].SilenceSeconds);
        Assert.Equal(20, desired.Cameras[0].Streams[1].SilenceSeconds);
        Assert.Equal((14, false), (desired.Cameras[1].Retention.TotalDays, desired.Cameras[1].Retention.Tiered));
        Assert.Equal(20, desired.Cameras[1].Streams[0].SilenceSeconds);
    }

    [Fact]
    public void The_timestamps_setting_is_global_with_a_camera_override_and_the_default_is_not_sent()
    {
        var global = new SettingsLayer { Timestamps = CameraTimestamps.Camera };
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { Timestamps = CameraTimestamps.Arrival }, ["door"] = new() { Timestamps = CameraTimestamps.Auto } };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "yard", "door"]);

        Assert.All(plain.Cameras[0].Streams, stream => Assert.Equal(Wire.TimestampPolicy.Unspecified, stream.Timestamps));
        Assert.All(set.Cameras[0].Streams, stream => Assert.Equal(Wire.TimestampPolicy.Arrival, stream.Timestamps));
        Assert.All(set.Cameras[1].Streams, stream => Assert.Equal(Wire.TimestampPolicy.Camera, stream.Timestamps));
        Assert.All(set.Cameras[2].Streams, stream => Assert.Equal(Wire.TimestampPolicy.Unspecified, stream.Timestamps));
    }

    [Fact]
    public void Recording_audio_on_reaches_the_recorder_of_each_recorded_stream_and_no_other()
    {
        // With the video-only view (Task 7), the recorded streams of a camera with recording.audio on are sent
        // record_audio = true (gate's sub here), and the others false.
        var global = new SettingsLayer { Audio = true };
        var layers = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { Streams = RecordedStreams.Sub },
            ["door"] = new() { Audio = false },
            ["yard"] = new() { Mode = RecordingMode.Never },
        };

        Wire.DesiredConfiguration plain = Build(cameras: "gate");
        Wire.DesiredConfiguration set = Build(global, layers, cameras: ["gate", "door", "yard"]);

        Assert.All(plain.Cameras[0].Streams, stream => Assert.False(stream.RecordAudio));
        Assert.Equal(
            [("gate", false), ("gate", true), ("door", false), ("door", false), ("yard", false), ("yard", false)],
            set.Cameras.SelectMany(camera => camera.Streams.Select(stream => (camera.Id, stream.RecordAudio))));
        Assert.True(set.Cameras[0].Streams[1].Recorded);
        Assert.False(set.Cameras[0].Streams[0].Recorded);
    }

    [Fact]
    public void A_camera_that_is_set_never_to_record_is_still_received_for_live_view()
    {
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { Mode = RecordingMode.Never } };

        Wire.DesiredConfiguration desired = Build(layers: layers, cameras: "gate");

        Assert.Equal(2, desired.Cameras[0].Streams.Count);
        Assert.All(desired.Cameras[0].Streams, stream => Assert.False(stream.Recorded));
    }

    [Fact]
    public void Only_the_streams_that_are_set_to_be_recorded_are_recorded()
    {
        var layers = new Dictionary<string, SettingsLayer> { ["gate"] = new() { Streams = RecordedStreams.Sub } };

        Wire.DesiredConfiguration desired = Build(layers: layers, cameras: "gate");

        Assert.Equal([false, true], desired.Cameras[0].Streams.Select(stream => stream.Recorded));
    }

    [Fact]
    public void Write_queue_budget_and_priority_are_sent_when_they_are_set()
    {
        var global = new SettingsLayer { WriteQueueBudgetBytes = 128L << 20, SlowDiskPriority = SlowDiskPriority.ProtectHighQuality };

        Wire.DesiredConfiguration desired = Build(global, cameras: "gate");

        Assert.Equal((128L << 20, Wire.SlowDiskPriority.ProtectHighQuality), (desired.WriteQueueBudgetBytes, desired.SlowDiskPriority));
    }

    [Fact]
    public void A_camera_with_one_stream_sends_one_and_a_camera_whose_secret_does_not_open_is_kept_as_it_runs()
    {
        CameraSecret One(string id) => id == "broken"
            ? throw new Bullseye.Security.SecretBoxException()
            : new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/only"), null);

        Wire.DesiredConfiguration desired = Build(secret: One, cameras: ["broken", "gate"]);

        Wire.CameraSettings gate = Assert.Single(desired.Cameras);
        Assert.Equal((Wire.StreamRole.Main, string.Empty), (Assert.Single(gate.Streams).Role, gate.UserName));
        Assert.Equal(["broken"], desired.KeptCameras);
    }

    [Fact]
    public void From_the_stores_one_snapshot_the_cameras_that_need_their_login_are_kept_as_they_run()
    {
        IReadOnlyList<StoredCamera> cameras =
        [
            new StoredCamera(Camera("gate"), Two("gate")),
            new StoredCamera(Camera("yard"), null),
        ];
        var settings = new StoredSettings(
            new SettingsLayer { RetentionTotalDays = 10 },
            new Dictionary<string, SettingsLayer> { ["gate"] = new() { RetentionTotalDays = 20 } },
            [],
            new Dictionary<string, long>());

        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(9, cameras, settings);

        Assert.Equal(9, desired.Version);
        Assert.Equal(10, desired.GlobalRetention.TotalDays);
        Assert.Equal(("gate", 20), (Assert.Single(desired.Cameras).Id, desired.Cameras[0].Retention.TotalDays));
        Assert.Equal(["yard"], desired.KeptCameras);
    }

    [Fact]
    public void Locked_ranges_are_built_from_the_clips_of_every_camera_a_deleted_one_included()
    {
        DateTimeOffset noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
        IReadOnlyList<StoredCamera> cameras =
        [
            new StoredCamera(Camera("gate"), Two("gate")),
            new StoredCamera(Camera("yard"), null),
        ];
        var settings = new StoredSettings(SettingsLayer.Empty, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>());

        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(
            9,
            cameras,
            settings,
            locked:
            [
                ("gate", noon, noon.AddMinutes(10)),
                ("gate", noon.AddMinutes(10), noon.AddMinutes(20)),
                ("yard", noon, noon.AddMinutes(1)),
                ("gone", noon, noon.AddMinutes(5)),
            ]);

        // Merged where they touch; the end is exclusive. A case is evidence: a deleted camera's clips lock its footage as a stored camera's do.
        Assert.Equal(
            [
                ("gate", noon.ToUnixTimeMilliseconds(), noon.AddMinutes(20).ToUnixTimeMilliseconds()),
                ("gone", noon.ToUnixTimeMilliseconds(), noon.AddMinutes(5).ToUnixTimeMilliseconds()),
                ("yard", noon.ToUnixTimeMilliseconds(), noon.AddMinutes(1).ToUnixTimeMilliseconds()),
            ],
            desired.LockedRanges.Select(range => (range.CameraId, range.StartUnixMs, range.EndUnixMs)).OrderBy(range => range.CameraId, StringComparer.Ordinal));
        Assert.Empty(DesiredConfigurationBuilder.Build(9, cameras, settings).LockedRanges);
    }

    [Fact]
    public void Version_zero_is_never_built_since_the_media_core_refuses_it()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DesiredConfigurationBuilder.Build(0, [], Two, SettingsLayer.Empty, new Dictionary<string, SettingsLayer>()));
    }

    /// <summary>A camera whose device service is on the host its stream addresses name.</summary>
    private static CameraRecord Own(string id) => Camera(id) with { DeviceService = new Uri("http://192.0.2.10/onvif/device_service") };

    [Fact]
    public void A_backchannel_on_another_host_than_the_cameras_own_gets_no_login_and_no_target()
    {
        TalkProfiles profiles = TalkProfiles.Builtin();
        var elsewhere = new CameraSecret("onvif-user", "onvif-password", new Uri("rtsp://192.0.2.99/gate/main"), new Uri("rtsp://192.0.2.10/gate/sub"));

        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Own("gate"), elsewhere, TalkFacts.Backchannel("PCMA", 8000), profiles));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Camera("gate"), Onvif("gate"), TalkFacts.Backchannel("PCMA", 8000), profiles));
        Assert.Equal("rtsp://192.0.2.10/gate/sub", DesiredConfigurationBuilder.TalkTarget(Own("gate"), elsewhere, TalkFacts.Backchannel("PCMA", 8000, "sub"), profiles)?.Address);
    }

    [Fact]
    public void A_vendor_path_that_would_leave_the_cameras_own_address_gets_no_target()
    {
        CameraRecord dahua = Camera("door") with { DeviceService = new Uri("http://192.0.2.20/onvif/device_service") };
        TalkProfile shipped = TalkProfiles.Builtin().Named("dahua")!;
        var away = new TalkProfiles([shipped with { Talk = new TalkEndpoint("//192.0.2.99/cgi-bin/audio.cgi", "Audio/G.711A") }]);
        var schemed = new TalkProfiles([shipped with { Talk = new TalkEndpoint("http://192.0.2.99/cgi-bin/audio.cgi", "Audio/G.711A") }]);

        Assert.Null(DesiredConfigurationBuilder.TalkTarget(dahua, Onvif("door"), TalkFacts.Vendor(shipped), away));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(dahua, Onvif("door"), TalkFacts.Vendor(shipped), schemed));
    }

    private static CameraSecret Onvif(string id) =>
        new("onvif-user", "onvif-password", new Uri($"rtsp://192.0.2.10/{id}/main"), new Uri($"rtsp://192.0.2.10/{id}/sub")) { StreamLogin = new StreamCredential("stream-user", "stream-password") };

    [Fact]
    public void The_backchannel_is_dialled_at_the_stream_that_offered_it_with_the_onvif_login()
    {
        TalkProfiles profiles = TalkProfiles.Builtin();

        Wire.TalkTarget main = DesiredConfigurationBuilder.TalkTarget(Own("gate"), Onvif("gate"), TalkFacts.Backchannel("PCMU", 8000), profiles)!;
        Wire.TalkTarget sub = DesiredConfigurationBuilder.TalkTarget(Own("gate"), Onvif("gate"), TalkFacts.Backchannel("PCMA", 16000, "sub"), profiles)!;

        Assert.Equal((Wire.TalkMethod.OnvifBackchannel, "rtsp://192.0.2.10/gate/main", "PCMU", 8000), (main.Method, main.Address, main.Codec, main.AudioSampleRate));
        Assert.Equal(("rtsp://192.0.2.10/gate/sub", "PCMA", 16000), (sub.Address, sub.Codec, sub.AudioSampleRate));
        Assert.Equal(("onvif-user", "onvif-password"), (main.UserName, main.Password));
    }

    [Fact]
    public void A_makers_api_is_posted_to_on_the_cameras_own_web_address_as_its_profile_says()
    {
        TalkProfiles profiles = TalkProfiles.Builtin();
        CameraRecord dahua = Camera("door") with { DeviceService = new Uri("http://192.0.2.20:8080/onvif/device_service") };

        Wire.TalkTarget vendor = DesiredConfigurationBuilder.TalkTarget(dahua, Onvif("door"), TalkFacts.Vendor(profiles.Named("dahua")!), profiles)!;

        Assert.Equal(
            (Wire.TalkMethod.HttpPost, "http://192.0.2.20:8080/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1", "Audio/G.711A", "PCMA", 8000),
            (vendor.Method, vendor.Address, vendor.ContentType, vendor.Codec, vendor.AudioSampleRate));
    }

    [Fact]
    public void A_camera_this_box_cannot_talk_to_has_no_talk_target()
    {
        TalkProfiles profiles = TalkProfiles.Builtin();
        CameraRecord https = Camera("door") with { DeviceService = new Uri("https://192.0.2.20/onvif/device_service") };
        var rtsps = new CameraSecret("onvif-user", "onvif-password", new Uri("rtsps://192.0.2.10/gate/main"), null);

        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Own("gate"), Onvif("gate"), TalkFacts.NotSupported, profiles));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Own("gate"), Onvif("gate"), TalkFacts.Backchannel("AAC", 16000), profiles));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Own("gate"), rtsps, TalkFacts.Backchannel("PCMA", 8000), profiles));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(https, Onvif("door"), TalkFacts.Vendor(profiles.Named("dahua")!), profiles));
        Assert.Null(DesiredConfigurationBuilder.TalkTarget(Own("gate"), Onvif("gate"), new TalkFacts(true, TalkHows.Vendor, "nobody", "PCMA", 8000), profiles));
    }

    [Fact]
    public void Each_cameras_talk_target_comes_from_its_facts_and_a_camera_without_facts_has_none()
    {
        var stored = new List<StoredCamera> { new(Own("gate"), Onvif("gate")), new(Own("yard"), Onvif("yard")) };
        var talk = new Dictionary<string, TalkFacts> { ["gate"] = TalkFacts.Backchannel("PCMA", 8000) };

        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(5, stored, new StoredSettings(SettingsLayer.Empty, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()), talk: talk, profiles: TalkProfiles.Builtin());

        Assert.Equal(Wire.TalkMethod.OnvifBackchannel, desired.Cameras[0].Talk.Method);
        Assert.Null(desired.Cameras[1].Talk);
        Assert.Equal(("stream-user", "stream-password"), (desired.Cameras[0].UserName, desired.Cameras[0].Password));
    }

    /// <summary>Every switch a job that reads recordings hangs on, off: what each case below turns on is all that is on.</summary>
    private static readonly SettingsLayer NothingReads = new()
    {
        Plates = false,
        SmartSearch = false,
        FaceRecognition = false,
        DetectionEnabled = false,
        DetectionRecheckSkipped = false,
    };

    [Theory]
    [InlineData("plates")]
    [InlineData("smart_search")]
    [InlineData("recheck")]
    public void A_camera_with_any_job_that_reads_recordings_on_may_have_its_recordings_read(string on)
    {
        SettingsLayer global = on switch
        {
            "plates" => NothingReads with { Plates = true },
            "smart_search" => NothingReads with { SmartSearch = true },
            _ => NothingReads with { DetectionEnabled = true, DetectionRecheckSkipped = true },
        };

        Assert.True(Assert.Single(Build(global, cameras: "gate").Cameras).Tier2Reads);
    }

    [Fact]
    public void A_camera_with_no_job_that_reads_recordings_on_keeps_its_recordings_closed_and_face_recognition_opens_them()
    {
        // An analysis replay reads under its own grant, which the media core takes without this list (ReplayReadScopeTests).
        Assert.False(Assert.Single(Build(NothingReads, cameras: "gate").Cameras).Tier2Reads);

        // Face recognition is no longer coming later: it queues jobs, so its switch on opens the recordings.
        Assert.True(Assert.Single(Build(NothingReads with { FaceRecognition = true }, cameras: "gate").Cameras).Tier2Reads);

        // A module marked coming later (a fixture: faces with the flag set) queues nothing, so its switch stored on opens nothing.
        ModuleManifest later = ModuleRegistry.Builtin().Find("faces")! with { ComingLater = true };
        var stored = new StoredSettings(NothingReads with { FaceRecognition = true }, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>());
        Wire.DesiredConfiguration fixture = DesiredConfigurationBuilder.Build(
            5, [new StoredCamera(Camera("gate"), Two("gate"))], stored, modules: [.. ModuleRegistry.Builtin().All.Where(module => module.Id != "faces"), later]);
        Assert.False(Assert.Single(fixture.Cameras).Tier2Reads);

        // Live detection alone reads no recording, and the second look needs the detector on to queue anything.
        Assert.False(Assert.Single(Build(NothingReads with { DetectionEnabled = true }, cameras: "gate").Cameras).Tier2Reads);
        Assert.False(Assert.Single(Build(NothingReads with { DetectionRecheckSkipped = true }, cameras: "gate").Cameras).Tier2Reads);
    }

    [Fact]
    public void Smart_search_on_for_one_camera_opens_that_cameras_recordings_alone()
    {
        var layers = new Dictionary<string, SettingsLayer> { ["yard"] = new() { SmartSearch = true } };

        Wire.DesiredConfiguration desired = Build(NothingReads, layers, cameras: ["gate", "yard"]);

        Assert.Equal([("gate", false), ("yard", true)], desired.Cameras.Select(camera => (camera.Id, camera.Tier2Reads)));
    }
}
