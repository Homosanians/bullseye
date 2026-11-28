using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

public class WireMappingTests
{
    private const string Password = "sim-password-4b1e";

    private static Wire.DesiredConfiguration Desired(Action<Wire.DesiredConfiguration>? change = null)
    {
        var desired = new Wire.DesiredConfiguration
        {
            Version = 3,
            SegmentSeconds = 60,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
            Cameras =
            {
                new Wire.CameraSettings
                {
                    Id = "gate",
                    UserName = "viewer",
                    Password = Password,
                    Retention = new Wire.RetentionSettings { TotalDays = 14, Tiered = true, HighQualityDays = 7 },
                    Streams =
                    {
                        new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.10/main", SilenceSeconds = 20, Recorded = true },
                        new Wire.StreamSettings { Role = Wire.StreamRole.Sub, Address = "rtsp://192.0.2.10/sub", SilenceSeconds = 40, Recorded = true },
                    },
                },
            },
        };
        change?.Invoke(desired);
        return desired;
    }

    private static CoreConfiguration Map(Wire.DesiredConfiguration desired, out IReadOnlyList<string> problems, out IReadOnlyList<CameraHold> holds) =>
        WireMapping.ToCore(desired, gopCacheBytes: 1_000, out problems, out holds);

    [Fact]
    public void The_hold_window_of_events_only_comes_from_the_message_and_a_sender_that_says_nothing_records_always()
    {
        CoreConfiguration plain = Map(Desired(), out _, out _);
        CoreConfiguration set = Map(Desired(desired =>
        {
            desired.Cameras[0].Retention.HoldSeconds = 600;

            // Never on the global retention, whatever a sender says.
            desired.GlobalRetention.HoldSeconds = 600;
        }), out _, out _);

        Assert.Null(plain.GlobalRetention.EventsOnlyHold);
        Assert.Null(plain.Cameras[0].Retention.EventsOnlyHold);
        Assert.Null(set.GlobalRetention.EventsOnlyHold);
        Assert.Equal(TimeSpan.FromMinutes(10), set.Cameras[0].Retention.EventsOnlyHold);
    }

    [Theory]
    [InlineData(Wire.RetentionStrategy.Unspecified, Bullseye.Media.Retention.RetentionStrategy.Days)]
    [InlineData((Wire.RetentionStrategy)7, Bullseye.Media.Retention.RetentionStrategy.Days)]
    [InlineData(Wire.RetentionStrategy.Days, Bullseye.Media.Retention.RetentionStrategy.Days)]
    [InlineData(Wire.RetentionStrategy.Space, Bullseye.Media.Retention.RetentionStrategy.Space)]
    public void A_strategy_that_is_not_said_or_not_known_is_the_one_that_deletes_by_days(Wire.RetentionStrategy sent, Bullseye.Media.Retention.RetentionStrategy expected)
    {
        // A sender that predates the field, or is newer than this build, must never switch on a strategy that deletes differently.
        CoreConfiguration core = Map(Desired(desired => desired.RetentionStrategy = sent), out _, out _);

        Assert.Equal(expected, core.RetentionStrategy);
    }

    [Theory]
    [InlineData(Wire.CameraSharing.Unspecified, Bullseye.Media.Retention.CameraSharing.EqualTime)]
    [InlineData((Wire.CameraSharing)9, Bullseye.Media.Retention.CameraSharing.EqualTime)]
    [InlineData(Wire.CameraSharing.EqualTime, Bullseye.Media.Retention.CameraSharing.EqualTime)]
    [InlineData(Wire.CameraSharing.EqualSpace, Bullseye.Media.Retention.CameraSharing.EqualSpace)]
    public void A_sharing_that_is_not_said_or_not_known_is_equal_time(Wire.CameraSharing sent, Bullseye.Media.Retention.CameraSharing expected)
    {
        Assert.Equal(expected, Map(Desired(desired => desired.CameraSharing = sent), out _, out _).CameraSharing);
    }

    [Theory]
    [InlineData(Wire.QualitySplit.Unspecified, Bullseye.Media.Retention.QualitySplit.Space)]
    [InlineData((Wire.QualitySplit)9, Bullseye.Media.Retention.QualitySplit.Space)]
    [InlineData(Wire.QualitySplit.Space, Bullseye.Media.Retention.QualitySplit.Space)]
    [InlineData(Wire.QualitySplit.Time, Bullseye.Media.Retention.QualitySplit.Time)]
    public void A_split_that_is_not_said_or_not_known_is_by_space_as_an_older_sender_meant(Wire.QualitySplit sent, Bullseye.Media.Retention.QualitySplit expected)
    {
        CoreConfiguration core = Map(Desired(desired => desired.GlobalRetention.QualitySplit = sent), out _, out _);

        Assert.Equal(expected, core.GlobalRetention.QualitySplit);
    }

    [Fact]
    public void The_share_and_the_cap_come_from_the_message_and_are_the_defaults_when_it_says_nothing()
    {
        CoreConfiguration plain = Map(Desired(), out _, out _);
        CoreConfiguration set = Map(
            Desired(desired =>
            {
                desired.GlobalRetention.HighQualityPercent = 60;
                desired.GlobalRetention.MaxDays = 365;
            }),
            out _,
            out _);

        Assert.Equal((30, (double?)null), (plain.GlobalRetention.HighQualityShare, plain.GlobalRetention.MaxDays));
        Assert.Equal((60, (double?)365), (set.GlobalRetention.HighQualityShare, set.GlobalRetention.MaxDays));
    }

    [Fact]
    public void The_event_footage_mode_comes_from_the_message_and_is_off_with_the_starting_values_when_it_says_nothing()
    {
        CoreConfiguration plain = Map(Desired(), out _, out _);
        CoreConfiguration set = Map(
            Desired(desired =>
            {
                desired.GlobalRetention.EventMode = Wire.EventFootageMode.Share;
                desired.GlobalRetention.EventHqDays = 45;
                desired.GlobalRetention.EventLqDays = 12;
                desired.GlobalRetention.EventSpacePercent = 35;
                desired.GlobalRetention.EventQuality = Wire.EventFootageQuality.High;
                desired.GlobalRetention.EventQualityOwn = true;
                desired.GlobalRetention.EventHqPercent = 70;

                // No longer read: alert footage is event footage like any other.
                desired.GlobalRetention.AlertHqDays = 7;
                desired.GlobalRetention.EventPercent = 30;
            }),
            out _,
            out _);

        CameraRetention none = plain.GlobalRetention;
        Assert.Equal((EventFootageMode.Off, 30d, 30d, 20), (none.EventMode, none.EventHighQualityDays, none.EventLowQualityDays, none.EventSpacePercent));
        Assert.Equal((EventFootageQuality.Split, false, 30), (none.EventQuality, none.EventQualityOwn, none.EventHighQualityShare));
        CameraRetention share = set.GlobalRetention;
        Assert.Equal((EventFootageMode.Share, 45d, 12d, 35), (share.EventMode, share.EventHighQualityDays, share.EventLowQualityDays, share.EventSpacePercent));
        Assert.Equal((EventFootageQuality.High, true, 70), (share.EventQuality, share.EventQualityOwn, share.EventHighQualityShare));
    }

    [Theory]
    [InlineData(Wire.EventFootageMode.Unspecified, 90, EventFootageMode.Days, 90)]
    [InlineData(Wire.EventFootageMode.Unspecified, null, EventFootageMode.Off, 30)]
    [InlineData((Wire.EventFootageMode)99, 90, EventFootageMode.Days, 90)]
    [InlineData(Wire.EventFootageMode.Off, 90, EventFootageMode.Off, 30)]
    public void A_sender_that_predates_the_mode_has_its_event_days_read_as_the_days_mode(Wire.EventFootageMode sent, int? eventDays, EventFootageMode mode, double days)
    {
        CoreConfiguration core = Map(
            Desired(desired =>
            {
                desired.GlobalRetention.EventMode = sent;
                if (eventDays is { } value)
                {
                    desired.GlobalRetention.EventDays = value;
                }
            }),
            out _,
            out _);

        Assert.Equal((mode, days, days), (core.GlobalRetention.EventMode, core.GlobalRetention.EventHighQualityDays, core.GlobalRetention.EventLowQualityDays));
    }

    [Fact]
    public void A_desired_configuration_becomes_the_one_the_core_runs_on()
    {
        CoreConfiguration core = Map(Desired(), out IReadOnlyList<string> problems, out IReadOnlyList<CameraHold> holds);

        Assert.Empty(problems);
        Assert.Empty(holds);
        Assert.Equal((3L, TimeSpan.FromSeconds(60), 1_000L, 90d), (core.Version, core.SegmentLength, core.GopCacheBytes, core.SpaceLimitPercent));
        Assert.Null(core.WriteQueueBudgetBytes);
        Assert.Null(core.SpaceLimitBytes);
        Assert.Equal(WriteQueuePriority.ProtectLowQuality, core.SlowDiskPriority);
        Assert.Equal(30d, core.GlobalRetention.TotalDays);
        CoreCamera gate = Assert.Single(core.Cameras);
        Assert.Equal(("viewer", Password), (gate.UserName, gate.Password));
        Assert.Equal((14d, true, 7d), (gate.Retention.TotalDays, gate.Retention.Tiered, gate.Retention.HighQualityDays));
        Assert.Equal(EventFootageMode.Off, gate.Retention.EventMode);
        Assert.Equal(new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.10/sub"), TimeSpan.FromSeconds(40), true), gate.Streams[1]);
        Assert.Null(CoreRules.ProblemOf(core));
        Assert.Null(CoreRules.ProblemOf(gate));
    }

    [Fact]
    public void The_settings_that_may_be_left_out_are_read_as_the_contract_says()
    {
        CoreConfiguration core = Map(
            Desired(desired =>
            {
                desired.Cameras[0].Retention = null;
                desired.Cameras[0].Streams[0].ClearSilenceSeconds();
                desired.SlowDiskPriority = Wire.SlowDiskPriority.Equal;
                desired.SpaceLimitBytes = 5_000_000_000;
                desired.WriteQueueBudgetBytes = 200_000_000;
            }),
            out IReadOnlyList<string> problems,
            out _);

        Assert.Empty(problems);
        Assert.Equal((WriteQueuePriority.Equal, 5_000_000_000L, 200_000_000L), (core.SlowDiskPriority, core.SpaceLimitBytes, core.WriteQueueBudgetBytes));
        Assert.Same(core.GlobalRetention, core.Cameras[0].Retention);
        Assert.Equal(TimeSpan.FromSeconds(20), core.Cameras[0].Streams[0].SilenceTimeout);
    }

    [Fact]
    public void An_empty_login_is_no_login_and_the_password_is_not_read()
    {
        CoreConfiguration core = Map(Desired(desired => desired.Cameras[0].UserName = string.Empty), out _, out _);

        Assert.Null(core.Cameras[0].UserName);
        Assert.Null(core.Cameras[0].Password);
        Assert.Null(CoreRules.ProblemOf(core.Cameras[0]));
    }

    public static TheoryData<string, Action<Wire.DesiredConfiguration>> RefusedWhole => new()
    {
        { "version", desired => desired.Version = 0 },
        { "segment", desired => desired.SegmentSeconds = 0 },
        { "segment", desired => desired.SegmentSeconds = 1 },
        { "segment", desired => desired.SegmentSeconds = 601 },
        { "space limit", desired => desired.SpaceLimitPercent = 0 },
        { "space limit", desired => desired.SpaceLimitPercent = 100.5 },
        { "space limit", desired => desired.SpaceLimitPercent = double.NaN },
        { "space limit", desired => desired.SpaceLimitBytes = 0 },
        { "write-queue", desired => desired.WriteQueueBudgetBytes = -1 },
        { "retention", desired => desired.GlobalRetention = null },
    };

    [Theory]
    [MemberData(nameof(RefusedWhole))]
    public void A_configuration_whose_shared_part_cannot_be_run_is_refused_whole_with_a_reason(string about, Action<Wire.DesiredConfiguration> change)
    {
        Map(Desired(change), out IReadOnlyList<string> problems, out _);

        string problem = Assert.Single(problems);
        Assert.Contains(about, problem, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Segments_of_two_seconds_and_of_ten_minutes_are_accepted()
    {
        Map(Desired(desired => desired.SegmentSeconds = 2), out IReadOnlyList<string> shortest, out _);
        Map(Desired(desired => desired.SegmentSeconds = 600), out IReadOnlyList<string> longest, out _);

        Assert.Empty(shortest);
        Assert.Empty(longest);
    }

    public static TheoryData<string, Action<Wire.DesiredConfiguration>> Unreadable => new()
    {
        { "role", desired => desired.Cameras[0].Streams[1].Role = Wire.StreamRole.Unspecified },
        { "role", desired => desired.Cameras[0].Streams[1].Role = (Wire.StreamRole)7 },
        { "address", desired => desired.Cameras[0].Streams[0].Address = "not an address at all, " + Password },
        { "address", desired => desired.Cameras[0].Streams[0].Address = string.Empty },
    };

    [Theory]
    [MemberData(nameof(Unreadable))]
    public void A_camera_that_cannot_be_read_is_refused_alone_and_the_reason_names_no_secret(string about, Action<Wire.DesiredConfiguration> change)
    {
        CoreConfiguration core = Map(
            Desired(desired =>
            {
                change(desired);
                desired.Cameras.Add(new Wire.CameraSettings { Id = "yard", Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.11/main" } } });
            }),
            out IReadOnlyList<string> problems,
            out IReadOnlyList<CameraHold> holds);

        Assert.Empty(problems);
        Assert.Equal("yard", Assert.Single(core.Cameras).Id);
        CameraHold hold = Assert.Single(holds);
        Assert.Equal(("gate", true), (hold.CameraId, hold.Refused));
        Assert.Contains(about, hold.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, hold.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2", hold.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_core_judges_for_itself_is_passed_on_for_it_to_refuse()
    {
        // A login in the address, another scheme, a bad id, a silence out of range, the same role twice: the core's
        // own rules refuse each, for the camera alone, with the reasons a JSON file gets.
        CoreConfiguration core = Map(
            Desired(desired =>
            {
                desired.Cameras[0].Streams[0].Address = $"rtsp://admin:{Password}@192.0.2.10/main";
                desired.Cameras.Add(desired.Cameras[0].Clone());
                desired.Cameras[1].Id = "../escape";
                desired.Cameras[1].Streams[0].Address = "http://192.0.2.10/video";
            }),
            out IReadOnlyList<string> problems,
            out IReadOnlyList<CameraHold> holds);

        Assert.Empty(problems);
        Assert.Empty(holds);
        Assert.Contains("login", CoreRules.ProblemOf(core.Cameras[0]), StringComparison.Ordinal);
        Assert.NotNull(CoreRules.ProblemOf(core.Cameras[1]));
    }

    [Fact]
    public void A_kept_camera_is_held_as_it_runs_and_not_refused()
    {
        Map(Desired(desired => desired.KeptCameras.Add("yard")), out _, out IReadOnlyList<CameraHold> holds);

        Assert.Equal([new CameraHold("yard", WireMapping.KeptReason, Refused: false)], holds);
    }

    [Fact]
    public void Each_state_and_role_maps_to_its_own_value_on_the_wire()
    {
        Assert.Equal(
            [Wire.StreamStatusState.Connecting, Wire.StreamStatusState.Receiving, Wire.StreamStatusState.Reconnecting, Wire.StreamStatusState.Stopped],
            Enum.GetValues<StreamState>().Select(WireMapping.ToWire));
        Assert.Equal(Wire.StreamStatusState.Unspecified, WireMapping.ToWire((StreamState)42));
        Assert.Equal([Wire.StreamRole.Main, Wire.StreamRole.Sub], Enum.GetValues<StreamRole>().Select(WireMapping.ToWire));
        Assert.Equal((StreamRole?)StreamRole.Sub, WireMapping.ToDomain(Wire.StreamRole.Sub));
        Assert.Null(WireMapping.ToDomain(Wire.StreamRole.Unspecified));
    }

    private static Wire.TalkTarget Talk(Action<Wire.TalkTarget>? change = null)
    {
        var talk = new Wire.TalkTarget { Method = Wire.TalkMethod.OnvifBackchannel, Address = "rtsp://192.0.2.10/main", Codec = "pcma", UserName = "viewer", Password = Password };
        change?.Invoke(talk);
        return talk;
    }

    [Fact]
    public void A_talk_target_is_read_with_its_rate_defaulting_to_8000_and_its_codec_named_as_the_core_names_it()
    {
        CoreTalk talk = WireMapping.TalkOf(Talk())!;
        CoreTalk vendor = WireMapping.TalkOf(Talk(each =>
        {
            each.Method = Wire.TalkMethod.HttpPost;
            each.Address = "http://192.0.2.10/cgi-bin/audio.cgi?action=postAudio";
            each.ContentType = "Audio/G.711A";
            each.AudioSampleRate = 16000;
            each.UserName = string.Empty;
        }))!;

        Assert.Equal((CoreTalkMethod.Backchannel, "PCMA", 8000, null, "viewer", Password), (talk.Method, talk.Codec, talk.SampleRate, talk.ContentType, talk.UserName, talk.Password));
        Assert.Equal((CoreTalkMethod.HttpPost, 16000, "Audio/G.711A", null, null), (vendor.Method, vendor.SampleRate, vendor.ContentType, vendor.UserName, vendor.Password));
        Assert.DoesNotContain(Password, talk.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", talk.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_talk_target_that_cannot_be_used_is_dropped_and_the_camera_still_records()
    {
        Wire.TalkTarget[] unusable =
        [
            Talk(each => each.Method = Wire.TalkMethod.Unspecified),
            Talk(each => each.Codec = "AAC"),
            Talk(each => each.Address = "http://192.0.2.10/main"),
            Talk(each => each.Address = "rtsp://viewer:secret@192.0.2.10/main"),
            Talk(each => each.Address = "not an address"),
            Talk(each => each.AudioSampleRate = 96000),
            Talk(each => each.Method = Wire.TalkMethod.HttpPost),
        ];
        Wire.DesiredConfiguration desired = Desired(each => each.Cameras[0].Talk = unusable[0]);

        CoreConfiguration core = WireMapping.ToCore(desired, gopCacheBytes: 1_000, out IReadOnlyList<string> problems, out IReadOnlyList<CameraHold> holds);

        Assert.All(unusable, talk => Assert.Null(WireMapping.TalkOf(talk)));
        Assert.Empty(problems);
        Assert.Empty(holds);
        Assert.Null(Assert.Single(core.Cameras).Talk);
    }

    [Fact]
    public void The_caps_map_from_hours_and_an_absent_cap_is_null()
    {
        CoreConfiguration plain = Map(Desired(), out _, out _);
        CoreConfiguration set = Map(Desired(desired =>
        {
            desired.GlobalRetention.CapRegularHqHours = 12;
            desired.GlobalRetention.CapRegularLqHours = 48;
            desired.Cameras[0].Retention.CapEventHqHours = 168;
            desired.Cameras[0].Retention.CapEventLqHours = 87_600;
        }), out _, out _);

        CameraRetention none = plain.Cameras[0].Retention;
        Assert.Equal<TimeSpan?[]>([null, null, null, null], [none.RegularHighQualityCap, none.RegularLowQualityCap, none.EventHighQualityCap, none.EventLowQualityCap]);
        Assert.Equal((TimeSpan.FromHours(12), TimeSpan.FromHours(48)), (set.GlobalRetention.RegularHighQualityCap, set.GlobalRetention.RegularLowQualityCap));
        Assert.Equal((null, null), (set.GlobalRetention.EventHighQualityCap, set.GlobalRetention.EventLowQualityCap));
        CameraRetention camera = set.Cameras[0].Retention;
        Assert.Equal((TimeSpan.FromHours(168), TimeSpan.FromHours(87_600)), (camera.EventHighQualityCap, camera.EventLowQualityCap));
        Assert.Equal((null, null), (camera.RegularHighQualityCap, camera.RegularLowQualityCap));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(87_601)]
    public void A_cap_that_makes_no_sense_is_sent_on_as_it_is_for_the_planner_to_refuse(int hours)
    {
        // Never clamped and never dropped: a cap read as no cap would delete by the old rules while the setting says something else.
        CoreConfiguration core = Map(Desired(desired => desired.Cameras[0].Retention.CapRegularHqHours = hours), out _, out _);

        Assert.Equal(TimeSpan.FromHours(hours), core.Cameras[0].Retention.RegularHighQualityCap);
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void A_cap_beyond_what_a_time_span_holds_maps_and_is_still_outside_the_caps(int hours)
    {
        CoreConfiguration core = Map(Desired(desired => desired.Cameras[0].Retention.CapEventLqHours = hours), out _, out _);

        TimeSpan cap = core.Cameras[0].Retention.EventLowQualityCap!.Value;
        Assert.True(cap > TimeSpan.FromHours(RetentionLimits.MaxCapHours) || cap < TimeSpan.FromHours(RetentionLimits.MinCapHours), cap.ToString());
    }
}
