using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class SettingsCodecTests
{
    /// <summary>
    /// One valid JSON value for every setting of the catalog. A setting added to the catalog without
    /// a line here, or without JSON support in the codec, fails <see cref="Every_setting_of_the_catalog_has_a_sample_and_a_binding"/>.
    /// </summary>
    private static readonly Dictionary<string, string> Samples = new()
    {
        [SettingPaths.Mode] = "\"never\"",
        [SettingPaths.Streams] = "\"main\"",
        [SettingPaths.Audio] = "true",
        [SettingPaths.PreferVideoCodecs] = """["H265","H264"]""",
        [SettingPaths.PreferAudioCodecs] = """["AAC"]""",
        [SettingPaths.TalkVolume] = "35.5",
        [SettingPaths.AudioRetentionDays] = "7",
        [SettingPaths.SegmentLength] = "30",
        [SettingPaths.PreRoll] = "5.5",
        [SettingPaths.PostRoll] = "10",
        [SettingPaths.HoldWindow] = "600",
        [SettingPaths.MaxEventDuration] = "900",
        [SettingPaths.RetentionTotalDays] = "14",
        [SettingPaths.RetentionTiered] = "true",
        [SettingPaths.RetentionHighQualityDays] = "7",
        [SettingPaths.SpaceLimitPercent] = "80.5",
        [SettingPaths.SpaceLimitBytes] = "2000000000000",
        [SettingPaths.WriteQueueBudgetBytes] = "134217728",
        [SettingPaths.SlowDiskPriority] = "\"protect_high_quality\"",
        [SettingPaths.LockedShareWarningPercent] = "25",
        [SettingPaths.MainSilenceTimeout] = "45",
        [SettingPaths.SubSilenceTimeout] = "40.5",
        [SettingPaths.LogRules] = """[{"level":"warning","category_prefix":"Bullseye.Media"},{"level":"debug","attribute_name":"camera","attribute_value":"gate"}]""",
        [SettingPaths.Jurisdiction] = "\"eu-gdpr\"",
        [SettingPaths.FaceRecognition] = "true",
        [SettingPaths.UnknownFaceDays] = "7",
        [SettingPaths.TlsTrust] = "\"require_trusted\"",
        [SettingPaths.Multicast] = "false",
        [SettingPaths.NetworkScan] = "true",
        [SettingPaths.NetworkScanRange] = "\"192.0.2.0/24\"",
        [SettingPaths.RetentionStrategy] = "\"days\"",
        [SettingPaths.RetentionHighQualityShare] = "40",
        [SettingPaths.RetentionMaxDays] = "365",
        [SettingPaths.RetentionCapRegularHq] = "12",
        [SettingPaths.RetentionCapRegularLq] = "336",
        [SettingPaths.RetentionCapEventHq] = "168",
        [SettingPaths.RetentionCapEventLq] = "87600",
        [SettingPaths.RetentionEventMode] = "\"share\"",
        [SettingPaths.RetentionEventHqDays] = "60",
        [SettingPaths.RetentionEventLqDays] = "14",
        [SettingPaths.RetentionEventSpacePercent] = "35",
        [SettingPaths.RetentionEventQuality] = "\"hq\"",
        [SettingPaths.RetentionEventQualityOwn] = "true",
        [SettingPaths.RetentionEventHqShare] = "70",
        [SettingPaths.RetentionCameraSharing] = "\"equal_space\"",
        [SettingPaths.RetentionQualitySplit] = "\"space\"",
        [SettingPaths.SeamlessTiles] = "true",
        [SettingPaths.LiveQuality] = "\"high\"",
        [SettingPaths.LiveLabels] = "\"hover\"",
        [SettingPaths.DimWhenCatchingUp] = "false",
        [SettingPaths.ThumbnailsFollowPlayback] = "false",
        [SettingPaths.LiveFit] = "\"cover\"",
        [SettingPaths.PtzEnabled] = "false",
        [SettingPaths.PtzReturnHomeAfter] = "90",
        [SettingPaths.PtzSwapAxes] = "true",
        [SettingPaths.PtzInvertPan] = "true",
        [SettingPaths.PtzInvertTilt] = "true",
        [SettingPaths.PtzPad] = "\"buttons\"",
        [SettingPaths.PtzMoveMode] = "\"fov\"",
        [SettingPaths.PtzViewPanShare] = "0.31",
        [SettingPaths.PtzViewTiltShare] = "0.18",
        [SettingPaths.PtzButtonSpeed] = "0.8",
        [SettingPaths.Timestamps] = "\"arrival\"",
        [SettingPaths.HealthStreamDownAfter] = "120",
        [SettingPaths.HealthFlapCount] = "5",
        [SettingPaths.HealthFlapWindow] = "900",
        [SettingPaths.HealthLostMinutesPerHour] = "4",
        [SettingPaths.HealthGroupCount] = "3",
        [SettingPaths.HealthGroupWindow] = "90",
        [SettingPaths.HealthMergeWithin] = "120",
        [SettingPaths.PublicUrl] = "\"https://nvr.example/bullseye\"",
        [SettingPaths.LogsAuditDays] = "730",
        [SettingPaths.LogsEventDays] = "30",
        [SettingPaths.SessionIdleLimit] = "43200",
        [SettingPaths.SessionLongest] = "15552000",
        [SettingPaths.ClockSync] = "\"ntp\"",
        [SettingPaths.ClockNtpServer] = "\"ntp.example\"",
        [SettingPaths.TimeZone] = "\"Europe/Berlin\"",
        [SettingPaths.TimeClockFormat] = "\"12h\"",
        [SettingPaths.TimeDateFormat] = "\"mdy\"",
        [SettingPaths.DetectionEnabled] = "true",
        [SettingPaths.DetectionWake] = """["motion","sound"]""",
        [SettingPaths.MotionSensitivity] = "70",
        [SettingPaths.MotionEventSensitivity] = "30",
        [SettingPaths.DetectionRateFps] = "3",
        [SettingPaths.DetectionLabels] = """["person","animal"]""",
        [SettingPaths.DetectionMinScore] = "0.6",
        [SettingPaths.DetectionMinBoxHeight] = "4.5",
        [SettingPaths.MotionLookbackSeconds] = "1.5",
        [SettingPaths.PtzAwayAlerts] = "true",
        [SettingPaths.DetectionRecheckSkipped] = "true",
        [SettingPaths.HardwareDecode] = "\"vaapi\"",
        [SettingPaths.DetectionModel] = "\"dfine-n\"",
        [SettingPaths.NotificationBreakTime] = "120",
        [SettingPaths.Plates] = "true",
        [SettingPaths.PlateMinConfidence] = "0.8",
        [SettingPaths.PlateMinHeight] = "30",
        [SettingPaths.PlateFormats] = """["zz-car","zy-car"]""",
        [SettingPaths.PlateOwnFormats] = """[{"id":"own-a","name":"Depot","country":"ZZ","script":"cyrillic","mask":"W 99","region":"99?","sets":[{"name":"W","characters":"ж"}]}]""",
        [SettingPaths.EventLeadIn] = "7",
        [SettingPaths.ReplayMaxSeconds] = "300",
        [SettingPaths.ReplayPrerollSeconds] = "10",
        [SettingPaths.ReplayLiveImpactPercent] = "25",
        [SettingPaths.FaceMatchThreshold] = "0.6",
        [SettingPaths.FaceMinSize] = "60",
        [SettingPaths.FaceMiddleTier] = "\"off\"",
        [SettingPaths.FaceEmbeddingDays] = "30",
        [SettingPaths.FaceListCooldown] = "300",
        [SettingPaths.FaceHighMargin] = "0.08",
        [SettingPaths.DetectionKeepWeak] = "true",
        [SettingPaths.DetectionWeakFloor] = "0.15",
        [SettingPaths.DetectionWeakDays] = "3",
        [SettingPaths.AutotrackEnabled] = "true",
        [SettingPaths.AutotrackMoveMode] = "\"steps\"",
        [SettingPaths.AutotrackAim] = "\"edges\"",
        [SettingPaths.AutotrackDeadZone] = "0.2",
        [SettingPaths.AutotrackLostAfter] = "15",
        [SettingPaths.AutotrackCooldown] = "60",
        [SettingPaths.AutotrackMaxDuration] = "120",
        [SettingPaths.AutotrackReturnPreset] = "\"slot:2\"",
        [SettingPaths.AutotrackZoom] = "true",
        [SettingPaths.AutotrackPreferPeople] = "false",
        [SettingPaths.AutotrackFollowEverything] = "true",
        [SettingPaths.SmartSearch] = "true",
        [SettingPaths.SmartSearchSceneInterval] = "600",
        [SettingPaths.SmartSearchSceneEventGap] = "60",
        [SettingPaths.SmartSearchSceneChange] = "20",
        [SettingPaths.SmartSearchMinConfidence] = "0.6",
        [SettingPaths.SmartSearchVectorDays] = "30",
        [SettingPaths.SmartSearchModel] = "\"mobileclip2-s0\"",
        [SettingPaths.UpdatesCheck] = "false",
        [SettingPaths.UpdatesChannel] = "\"staging\"",
        [SettingPaths.UpdatesCheckInterval] = "7200",
        [SettingPaths.UpdatesAuto] = "\"install\"",
        [SettingPaths.UpdatesMinAgeDays] = "5",
        [SettingPaths.UpdatesWindow] = "\"04:30\"",
        [SettingPaths.ApiRequestsPerMinute] = "600",
        [SettingPaths.ApiImagesAtOnce] = "3",
        [SettingPaths.ApiStreamsPerToken] = "8",
    };

    private static readonly string[] OptionalPaths = [SettingPaths.AudioRetentionDays, SettingPaths.RetentionMaxDays, SettingPaths.RetentionCapRegularHq, SettingPaths.RetentionCapRegularLq, SettingPaths.RetentionCapEventHq, SettingPaths.RetentionCapEventLq, SettingPaths.SpaceLimitBytes, SettingPaths.WriteQueueBudgetBytes];

    public static TheoryData<string, SettingLayer> EverySettingAtEveryLevelItIsAllowedAt()
    {
        var data = new TheoryData<string, SettingLayer>();
        foreach (SettingInfo info in SettingCatalog.All)
        {
            foreach (SettingLayer level in new[] { SettingLayer.Global, SettingLayer.Camera, SettingLayer.Mode })
            {
                if (info.AllowedAt(level))
                {
                    data.Add(info.Path, level);
                }
            }
        }

        return data;
    }

    private static Dictionary<string, JsonElement> Changes(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static (SettingsLayer Layer, List<SettingProblem> Problems) Apply(string json, SettingsLayer? onto = null)
    {
        var problems = new List<SettingProblem>();
        return (SettingsCodec.Apply(onto ?? SettingsLayer.Empty, Changes(json), problems), problems);
    }

    private static (SettingsLayer Layer, List<SettingProblem> Problems) Parse(string json)
    {
        var problems = new List<SettingProblem>();
        return (SettingsCodec.Parse(json, problems), problems);
    }

    private static string[] SetProperties(SettingsLayer layer) =>
    [
        .. typeof(SettingsLayer).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetValue(layer) is not null)
            .Select(property => property.Name),
    ];

    [Fact]
    public void Every_setting_of_the_catalog_has_a_sample_and_a_binding()
    {
        Assert.Equal([.. SettingCatalog.All.Select(info => info.Path)], SettingsCodec.Paths);
        Assert.Equal(SettingCatalog.All.Count, Samples.Count);
        Assert.All(SettingCatalog.All, info => Assert.True(Samples.ContainsKey(info.Path), info.Path));
    }

    [Fact]
    public void Every_property_of_the_layer_is_carried_by_exactly_one_setting()
    {
        string[] properties = [.. typeof(SettingsLayer).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.Name)];
        var carried = new List<string>();

        // The catalog's settings, and the event-recording family, which has a path per source and kind and so no catalog entry.
        foreach ((string path, string sample) in Samples.Append(new("events.record.onvif_profile_t.motion", "false")))
        {
            (SettingsLayer layer, List<SettingProblem> problems) = Apply($"{{ \"{path}\": {sample} }}");
            Assert.Empty(problems);
            carried.Add(Assert.Single(SetProperties(layer)));
        }

        Assert.Equal(properties.Order(), carried.Order());
    }

    [Theory]
    [MemberData(nameof(EverySettingAtEveryLevelItIsAllowedAt))]
    public void A_setting_survives_the_trip_through_json_at_every_level_it_is_allowed_at(string path, SettingLayer level)
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse($"{{ \"{path}\": {Samples[path]} }}");

        Assert.Empty(problems);
        Assert.Empty(SettingsValidator.Validate(layer, level));
        string json = SettingsCodec.ToJson(layer);
        using JsonDocument written = JsonDocument.Parse(json);
        Assert.Equal(path, Assert.Single(written.RootElement.EnumerateObject()).Name);
        (SettingsLayer again, List<SettingProblem> againProblems) = Parse(json);
        Assert.Empty(againProblems);
        Assert.Equal(json, SettingsCodec.ToJson(again));
        Assert.Equal(SetProperties(layer), SetProperties(again));
        AssertSameSetting(layer, again);
    }

    private static void AssertSameSetting(SettingsLayer expected, SettingsLayer actual)
    {
        foreach (PropertyInfo property in typeof(SettingsLayer).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            object? left = property.GetValue(expected);
            object? right = property.GetValue(actual);
            if (left is System.Collections.IEnumerable lefts and not string)
            {
                Assert.Equal(lefts.Cast<object>().ToArray(), ((System.Collections.IEnumerable)right!).Cast<object>().ToArray());
            }
            else
            {
                Assert.Equal(left, right);
            }
        }
    }

    [Fact]
    public void A_layer_with_every_setting_survives_and_writes_the_same_bytes_whatever_the_order_it_came_in()
    {
        string forward = "{" + string.Join(",", Samples.Select(pair => $"\"{pair.Key}\":{pair.Value}")) + "}";
        string backward = "{" + string.Join(",", Samples.Reverse().Select(pair => $"\"{pair.Key}\":{pair.Value}")) + "}";

        (SettingsLayer first, List<SettingProblem> firstProblems) = Parse(forward);
        (SettingsLayer second, List<SettingProblem> secondProblems) = Parse(backward);

        Assert.Empty(firstProblems);
        Assert.Empty(secondProblems);
        string json = SettingsCodec.ToJson(first);
        Assert.Equal(json, SettingsCodec.ToJson(second));
        Assert.Equal(json, SettingsCodec.ToJson(SettingsCodec.FromJson(json)));
        AssertSameSetting(first, SettingsCodec.FromJson(json));

        // The keys come in the catalog's order.
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(SettingsCodec.Paths, document.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
    }

    [Theory]
    [InlineData(SettingPaths.RetentionMaxDays, "90")]
    [InlineData(SettingPaths.RetentionCapRegularHq, "12")]
    [InlineData(SettingPaths.RetentionCapRegularLq, "36")]
    [InlineData(SettingPaths.RetentionCapEventHq, "168")]
    [InlineData(SettingPaths.RetentionCapEventLq, "1")]
    [InlineData(SettingPaths.SpaceLimitBytes, "2000000000000")]
    [InlineData(SettingPaths.WriteQueueBudgetBytes, "134217728")]
    public void An_optional_value_has_three_states_which_stay_apart_in_json_and_in_the_layer(string path, string sample)
    {
        (SettingsLayer inherit, _) = Parse("{}");
        (SettingsLayer unset, List<SettingProblem> unsetProblems) = Parse($"{{ \"{path}\": null }}");
        (SettingsLayer value, _) = Parse($"{{ \"{path}\": {sample} }}");

        Assert.Empty(unsetProblems);
        Assert.Equal("{}", SettingsCodec.ToJson(inherit));
        Assert.Equal($"{{\"{path}\":null}}", SettingsCodec.ToJson(unset));
        Assert.Equal($"{{\"{path}\":{sample}}}", SettingsCodec.ToJson(value));
        Assert.Empty(SetProperties(inherit));
        Assert.Single(SetProperties(unset));
        Assert.NotEqual(inherit, unset);
        Assert.NotEqual(unset, value);

        // Each state reads back as itself.
        Assert.Equal("{}", SettingsCodec.ToJson(SettingsCodec.FromJson(SettingsCodec.ToJson(inherit))));
        Assert.Equal(unset, SettingsCodec.FromJson(SettingsCodec.ToJson(unset)));
        Assert.Equal(value, SettingsCodec.FromJson(SettingsCodec.ToJson(value)));
    }

    [Fact]
    public void The_three_states_resolve_to_inherit_no_value_and_a_value()
    {
        var global = new SettingsLayer { RetentionMaxDays = 90 };

        int? inherited = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, SettingsCodec.FromJson("{}")).Settings.RetentionMaxDays;
        int? unset = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, SettingsCodec.FromJson("""{"retention.max_days":null}""")).Settings.RetentionMaxDays;
        int? own = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, SettingsCodec.FromJson("""{"retention.max_days":3}""")).Settings.RetentionMaxDays;

        Assert.Equal((90, null, 3), (inherited, unset, own));
    }

    [Fact]
    public void Values_are_set_on_the_layer_and_others_are_left_alone()
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Apply(
            """{ "retention.total_days": 14, "storage.slow_disk_priority": "protect_high_quality", "recording.segment_length": 30 }""",
            new SettingsLayer { SubSilenceTimeout = TimeSpan.FromSeconds(9) });

        Assert.Empty(problems);
        Assert.Equal(14, layer.RetentionTotalDays);
        Assert.Equal(SlowDiskPriority.ProtectHighQuality, layer.SlowDiskPriority);
        Assert.Equal(TimeSpan.FromSeconds(30), layer.SegmentLength);
        Assert.Equal(TimeSpan.FromSeconds(9), layer.SubSilenceTimeout);
    }

    [Fact]
    public void A_null_sends_an_ordinary_setting_back_to_inherit_and_an_optional_one_to_unset_here()
    {
        SettingsLayer before = new() { RetentionTotalDays = 14, SpaceLimitPercent = 80, SpaceLimitBytes = 5 };

        (SettingsLayer layer, List<SettingProblem> problems) = Apply("""{ "retention.total_days": null, "storage.space_limit_bytes": null }""", before);

        Assert.Empty(problems);
        Assert.Null(layer.RetentionTotalDays);
        Assert.Equal(OptionalValue.Unset<long>(), layer.SpaceLimitBytes);
        Assert.Equal(80, layer.SpaceLimitPercent);
    }

    [Fact]
    public void Inherit_takes_a_setting_out_of_the_layer_in_every_state()
    {
        SettingsLayer before = new() { RetentionTotalDays = 14, RetentionMaxDays = OptionalValue.Unset<int>(), SpaceLimitBytes = 5 };

        SettingsLayer after = SettingsCodec.Inherit(SettingsCodec.Inherit(SettingsCodec.Inherit(before, SettingPaths.RetentionTotalDays), SettingPaths.RetentionMaxDays), SettingPaths.SpaceLimitBytes);

        Assert.Equal(SettingsLayer.Empty, after);
        Assert.Throws<ArgumentException>(() => SettingsCodec.Inherit(before, "no.such.setting"));
    }

    [Theory]
    [InlineData("""{ "retention.total_days": "14" }""", "retention.total_days")]
    [InlineData("""{ "retention.total_days": 14.5 }""", "retention.total_days")]
    [InlineData("""{ "retention.total_days": 3000000000 }""", "retention.total_days")]
    [InlineData("""{ "retention.event_days": true }""", "retention.event_days")]
    [InlineData("""{ "retention.tiered": 1 }""", "retention.tiered")]
    [InlineData("""{ "recording.audio": "true" }""", "recording.audio")]
    [InlineData("""{ "storage.slow_disk_priority": "fastest" }""", "storage.slow_disk_priority")]
    [InlineData("""{ "storage.slow_disk_priority": 1 }""", "storage.slow_disk_priority")]
    [InlineData("""{ "recording.mode": "sometimes" }""", "recording.mode")]
    [InlineData("""{ "recording.streams": ["main"] }""", "recording.streams")]
    [InlineData("""{ "recording.segment_length": [60] }""", "recording.segment_length")]
    [InlineData("""{ "recording.segment_length": "60" }""", "recording.segment_length")]
    [InlineData("""{ "recording.segment_length": 1e300 }""", "recording.segment_length")]
    [InlineData("""{ "events.hold_window": {} }""", "events.hold_window")]
    [InlineData("""{ "storage.space_limit_bytes": 1e40 }""", "storage.space_limit_bytes")]
    [InlineData("""{ "storage.space_limit_bytes": 1.5 }""", "storage.space_limit_bytes")]
    [InlineData("""{ "storage.space_limit_percent": "80" }""", "storage.space_limit_percent")]
    [InlineData("""{ "storage.space_limit_percent": 1e999 }""", "storage.space_limit_percent")]
    [InlineData("""{ "privacy.jurisdiction": 3 }""", "privacy.jurisdiction")]
    [InlineData("""{ "analysis.unknown_face_days": "forever" }""", "analysis.unknown_face_days")]
    [InlineData("""{ "analysis.unknown_face_days": 7.5 }""", "analysis.unknown_face_days")]
    [InlineData("""{ "system.log_rules": [{"level": "loud"}] }""", "system.log_rules[0].level")]
    [InlineData("""{ "system.log_rules": [{"category_prefix": "x"}] }""", "system.log_rules[0].level")]
    [InlineData("""{ "system.log_rules": [{"level": "debug", "attribute_name": 1}] }""", "system.log_rules[0].attribute_name")]
    [InlineData("""{ "system.log_rules": [{"level": "debug", "colour": "red"}] }""", "system.log_rules[0].colour")]
    [InlineData("""{ "no.such.setting": 1 }""", "no.such.setting")]
    [InlineData("""{ "retention.totl_days": 7 }""", "retention.totl_days")]
    [InlineData("""{ "Retention.Total_Days": 7 }""", "Retention.Total_Days")]
    [InlineData("""{ "modes.schedule": [] }""", "modes.schedule")]
    public void A_value_of_the_wrong_kind_and_an_unknown_path_are_problems_with_their_path_and_change_nothing(string json, string path)
    {
        SettingsLayer before = new() { RetentionTotalDays = 30 };

        (SettingsLayer layer, List<SettingProblem> problems) = Apply(json, before);

        Assert.Equal(path, Assert.Single(problems).Path);
        Assert.Same(before, layer);
    }

    [Fact]
    public void Every_problem_of_a_change_is_reported_at_once()
    {
        (_, List<SettingProblem> problems) = Apply("""{ "retention.total_days": "x", "retention.totl_days": 1, "recording.audio": true }""");

        Assert.Equal(["retention.total_days", "retention.totl_days"], problems.Select(problem => problem.Path).Order());
    }

    [Fact]
    public void Nothing_a_client_can_send_makes_the_codec_throw()
    {
        string[] values = ["null", "true", "false", "0", "-1", "1.5", "1e999", "1e-999", "\"\"", "\"x\"", "[]", "[null]", "[[]]", "[{}]", "{}", "{\"a\":{}}", "9223372036854775808", "-9223372036854775809"];
        foreach (string path in SettingsCodec.Paths)
        {
            foreach (string value in values)
            {
                var problems = new List<SettingProblem>();
                SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, Changes($"{{ \"{path}\": {value} }}"), problems);

                // Whatever was accepted can be written and read again.
                Assert.Equal(SettingsCodec.ToJson(layer), SettingsCodec.ToJson(SettingsCodec.FromJson(SettingsCodec.ToJson(layer))));
            }
        }
    }

    [Fact]
    public void A_whole_document_reads_what_it_can_and_reports_the_rest()
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse("""{ "retention.total_days": 14, "retention.totl_days": 7, "recording.audio": "yes" }""");

        Assert.Equal(["recording.audio", "retention.totl_days"], problems.Select(problem => problem.Path).Order());
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, layer);
    }

    [Fact]
    public void A_stored_generic_move_mode_is_read_as_no_value_and_a_change_to_it_is_a_problem()
    {
        (SettingsLayer stored, List<SettingProblem> storedProblems) = Parse("""{ "ptz.move_mode": "generic", "retention.total_days": 14 }""");
        (SettingsLayer changed, List<SettingProblem> changeProblems) = Apply("""{ "ptz.move_mode": "generic" }""");

        Assert.Empty(storedProblems);
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, stored);
        Assert.Equal("ptz.move_mode", Assert.Single(changeProblems).Path);
        Assert.Null(changed.PtzMoveMode);
    }

    [Fact]
    public void DropsDisabledAlertRules()
    {
        // Home and Away: the mode's disabled alert rules are retired (the filters took over the rules they named).
        (SettingsLayer stored, List<SettingProblem> storedProblems) = Parse("""{ "alerts.disabled_rules": ["camera_offline"], "retention.total_days": 14 }""");
        (_, List<SettingProblem> changeProblems) = Apply("""{ "alerts.disabled_rules": ["camera_offline"] }""");

        Assert.Empty(storedProblems);
        Assert.Equal(new SettingsLayer { RetentionTotalDays = 14 }, stored);
        Assert.Equal("alerts.disabled_rules", Assert.Single(changeProblems).Path);
        Assert.False(SettingsCodec.IsSetting("alerts.disabled_rules"));
    }

    [Fact]
    public void A_key_that_appears_twice_is_a_problem()
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse("""{ "retention.total_days": 14, "retention.total_days": 7 }""");

        Assert.Equal("retention.total_days", Assert.Single(problems).Path);
        Assert.Equal(14, layer.RetentionTotalDays);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    public void Json_that_is_not_an_object_is_a_problem_and_an_empty_layer(string json)
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse(json);

        Assert.Equal(SettingsLayer.Empty, layer);
        Assert.Equal(string.Empty, Assert.Single(problems).Path);
        Assert.Equal(SettingsLayer.Empty, SettingsCodec.FromJson(json));
    }

    [Fact]
    public void An_empty_layer_is_an_empty_object()
    {
        Assert.Equal("{}", SettingsCodec.ToJson(SettingsLayer.Empty));
    }

    [Fact]
    public void A_layer_that_holds_a_value_no_setting_can_have_is_refused_when_written()
    {
        Assert.ThrowsAny<ArgumentException>(() => SettingsCodec.ToJson(new SettingsLayer { Mode = (RecordingMode)99 }));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("ru-RU")]
    [InlineData("fr-FR")]
    public void Numbers_are_read_and_written_the_same_in_every_culture(string culture)
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            (SettingsLayer layer, List<SettingProblem> problems) = Parse("""{ "storage.space_limit_percent": 80.5, "events.pre_roll": 0.25, "storage.space_limit_bytes": 1234567 }""");

            Assert.Empty(problems);
            Assert.Equal(80.5, layer.SpaceLimitPercent);
            Assert.Equal(TimeSpan.FromSeconds(0.25), layer.PreRoll);
            Assert.Equal("""{"events.pre_roll":0.25,"storage.space_limit_percent":80.5,"storage.space_limit_bytes":1234567}""", SettingsCodec.ToJson(layer));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Unknown_faces_are_a_number_of_days_or_indefinite()
    {
        Assert.Equal(UnknownFaceRetention.OfDays(7), SettingsCodec.FromJson("""{"analysis.unknown_face_days":7}""").UnknownFaceRetention);
        Assert.Equal(UnknownFaceRetention.Indefinite, SettingsCodec.FromJson("""{"analysis.unknown_face_days":"indefinite"}""").UnknownFaceRetention);
        Assert.Equal("""{"analysis.unknown_face_days":"indefinite"}""", SettingsCodec.ToJson(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.Indefinite }));
        Assert.Equal("""{"analysis.unknown_face_days":0}""", SettingsCodec.ToJson(new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) }));
    }

    [Fact]
    public void The_effective_value_of_every_setting_is_plain_and_the_defaults_show_as_they_are()
    {
        EffectiveSettings defaults = BuiltInDefaults.Settings;

        Assert.Equal(30L, SettingsCodec.ValueOf(defaults, SettingPaths.RetentionTotalDays));
        Assert.Equal(false, SettingsCodec.ValueOf(defaults, SettingPaths.RetentionTiered));
        Assert.Equal(90d, SettingsCodec.ValueOf(defaults, SettingPaths.SpaceLimitPercent));
        Assert.Null(SettingsCodec.ValueOf(defaults, SettingPaths.SpaceLimitBytes));
        Assert.Equal("share", SettingsCodec.ValueOf(defaults, SettingPaths.RetentionEventMode));
        Assert.Equal("protect_low_quality", SettingsCodec.ValueOf(defaults, SettingPaths.SlowDiskPriority));
        Assert.Equal(60d, SettingsCodec.ValueOf(defaults, SettingPaths.SegmentLength));
        Assert.Equal("always", SettingsCodec.ValueOf(defaults, SettingPaths.Mode));
        Assert.Equal("both", SettingsCodec.ValueOf(defaults, SettingPaths.Streams));
        Assert.Equal(14L, SettingsCodec.ValueOf(defaults, SettingPaths.UnknownFaceDays));
        Assert.Equal("none", SettingsCodec.ValueOf(defaults, SettingPaths.Jurisdiction));
        Assert.Empty(Assert.IsAssignableFrom<System.Collections.IEnumerable>(SettingsCodec.ValueOf(defaults, SettingPaths.LogRules)));
        Assert.Throws<ArgumentException>(() => SettingsCodec.ValueOf(defaults, "no.such.setting"));
    }

    [Fact]
    public void The_effective_value_of_a_list_is_written_the_way_the_layer_writes_it()
    {
        EffectiveSettings settings = BuiltInDefaults.Settings with
        {
            UnknownFaceRetention = UnknownFaceRetention.Indefinite,
            LogRules = [new LogRuleSetting(LogSeverity.Warning, "Bullseye.Media")],
        };

        Assert.Equal("indefinite", SettingsCodec.ValueOf(settings, SettingPaths.UnknownFaceDays));
        string json = JsonSerializer.Serialize(SettingsCodec.ValueOf(settings, SettingPaths.LogRules));
        Assert.Equal("""[{"level":"warning","category_prefix":"Bullseye.Media"}]""", json);
    }

    [Fact]
    public void The_optional_settings_are_the_ones_the_layer_gives_three_states()
    {
        Assert.Equal(
            OptionalPaths.Order(),
            SettingsCodec.Paths.Where(path => SetProperties(SettingsCodec.FromJson($"{{\"{path}\":null}}")).Length == 1).Order());
    }

    [Fact]
    public void Exactly_the_optional_settings_have_a_no_value_state()
    {
        Assert.Equal(OptionalPaths.Order(), SettingsCodec.Paths.Where(SettingsCodec.HasNoValueState).Order());
        Assert.False(SettingsCodec.HasNoValueState("no.such.setting"));
        Assert.False(SettingsCodec.HasNoValueState(null!));
    }

    // The channel beside stable was called beta in 0.1.0: a server that chose it stays off stable, and the next save writes the new name.
    [Fact]
    public void An_earlier_beta_channel_is_read_as_staging()
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse("""{"updates.channel":"beta"}""");

        Assert.Empty(problems);
        Assert.Equal(UpdateChannel.Staging, layer.UpdatesChannel);
    }

    // The setting updates.auto is off, notify or install. A value saved while it was on/off is read as install (true) or off
    // (false), without a problem, so an admin's earlier choice holds.
    [Theory]
    [InlineData("true", UpdateAuto.Install)]
    [InlineData("false", UpdateAuto.Off)]
    [InlineData("\"notify\"", UpdateAuto.Notify)]
    [InlineData("\"install\"", UpdateAuto.Install)]
    [InlineData("\"off\"", UpdateAuto.Off)]
    public void An_earlier_on_off_updates_auto_is_read_as_install_or_off(string stored, UpdateAuto read)
    {
        (SettingsLayer layer, List<SettingProblem> problems) = Parse($$"""{"updates.auto":{{stored}}}""");

        Assert.Empty(problems);
        Assert.Equal(read, layer.UpdatesAuto);
    }
}
