using System.Text.Json;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The event-recording family: <c>events.record.&lt;source&gt;.&lt;kind&gt;</c>, one setting per camera source and kind, global and per camera.</summary>
public class EventRecordSettingsTests
{
    private const string Motion = "events.record.onvif_profile_t.motion";
    private const string Tamper = "events.record.onvif_profile_t.tamper";
    private const string AnalyticsPerson = "events.record.onvif_profile_m.person";
    private const string AlarmPerson = "events.record.onvif_profile_t.person";
    private const string OurMotion = "events.record.server_motion.motion";
    private const string OurPerson = "events.record.server_analytics.person";

    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    private static SettingsLayer Layer(params (string Path, bool On)[] entries) =>
        new() { EventRecording = entries.ToDictionary(entry => entry.Path, entry => entry.On, StringComparer.Ordinal) };

    private static SettingsLayer Apply(SettingsLayer layer, string json, List<SettingProblem> problems)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        Dictionary<string, JsonElement> changes = document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        return SettingsCodec.Apply(layer, changes, problems);
    }

    [Fact]
    public void A_kind_no_layer_names_is_recorded()
    {
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty).Settings;

        Assert.True(settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.True(settings.RecordsEvent("onvif_profile_t", "vendor.Monitoring/ProcessorUsage"));
    }

    [Fact]
    public void A_global_off_stops_the_kind_on_a_camera_without_an_override_and_no_other_kind()
    {
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, Layer((Motion, false)), SettingsLayer.Empty).Settings;

        Assert.False(settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.True(settings.RecordsEvent("onvif_profile_t", "tamper"));
    }

    [Fact]
    public void A_camera_on_overrides_a_global_off_and_a_camera_off_overrides_a_global_on()
    {
        ResolvedSettings on = SettingsResolver.Resolve(Defaults, Layer((Motion, false)), Layer((Motion, true)));
        ResolvedSettings off = SettingsResolver.Resolve(Defaults, Layer((Motion, true)), Layer((Motion, false)));

        Assert.True(on.Settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.False(off.Settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.Equal(new SettingSource(SettingLayer.Camera, Motion), on.Sources[Motion]);
        Assert.Equal(new SettingSource(SettingLayer.Camera, Motion), off.Sources[Motion]);
    }

    [Fact]
    public void A_camera_that_sets_one_kind_still_inherits_every_other_kind_from_the_global_layer()
    {
        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, Layer((Motion, false), (Tamper, false)), Layer((Motion, true)));

        Assert.True(resolved.Settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.False(resolved.Settings.RecordsEvent("onvif_profile_t", "tamper"));
        Assert.Equal(SettingLayer.Global, resolved.Sources[Tamper].Layer);
    }

    [Fact]
    public void The_same_kind_from_the_cameras_two_sources_is_two_settings()
    {
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, Layer((AnalyticsPerson, false))).Settings;

        Assert.False(settings.RecordsEvent("onvif_profile_m", "person"));
        Assert.True(settings.RecordsEvent("onvif_profile_t", "person"));
        Assert.NotEqual(AnalyticsPerson, AlarmPerson);
    }

    [Fact]
    public void A_mode_cannot_switch_a_kind_off_and_the_resolver_ignores_one_stored_there()
    {
        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(Layer((Motion, false)), SettingLayer.Mode);
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, SettingsLayer.Empty, Layer((Motion, false))).Settings;

        Assert.Equal(Motion, Assert.Single(problems).Path);
        Assert.Empty(SettingsValidator.Validate(Layer((Motion, false)), SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(Layer((Motion, false)), SettingLayer.Camera));
        Assert.True(settings.RecordsEvent("onvif_profile_t", "motion"));
    }

    [Theory]
    [InlineData("events.record.system.camera_offline")]
    [InlineData("events.record.server_motion.person")]
    [InlineData("events.record.server_analytics.motion")]
    [InlineData("events.record.server_analytics.vendor.RuleEngine/FieldDetector")]
    [InlineData("events.record.onvif_profile_t")]
    [InlineData("events.record.onvif_profile_t.")]
    [InlineData("events.record.onvif_profile_t.mo tion")]
    [InlineData("events.record.onvif_profile_t.motion\u0007")]
    public void A_path_without_a_source_and_a_kind_it_makes_is_refused(string path)
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = Apply(SettingsLayer.Empty, JsonSerializer.Serialize(new Dictionary<string, bool> { [path] = false }), problems);

        Assert.Equal(path, Assert.Single(problems).Path);
        Assert.Same(SettingsLayer.Empty, layer);
        Assert.False(SettingsCodec.IsSetting(path));
    }

    [Fact]
    public void A_vendor_alarm_kind_with_dots_and_slashes_is_a_setting_of_its_own()
    {
        const string Path = "events.record.onvif_profile_t.vendor.RuleEngine/FieldDetector";
        var problems = new List<SettingProblem>();
        SettingsLayer layer = Apply(SettingsLayer.Empty, $"{{ \"{Path}\": false }}", problems);

        Assert.Empty(problems);
        Assert.True(EventRecordPaths.TryParse(Path, out string source, out string kind));
        Assert.Equal(("onvif_profile_t", "vendor.RuleEngine/FieldDetector"), (source, kind));
        Assert.False(SettingsResolver.Resolve(Defaults, layer).Settings.RecordsEvent(source, kind));
    }

    [Fact]
    public void Kinds_are_written_after_the_catalogs_settings_in_path_order_and_read_back_the_same()
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = Apply(SettingsLayer.Empty, $"{{ \"{Tamper}\": true, \"retention.total_days\": 14, \"{Motion}\": false }}", problems);

        string json = SettingsCodec.ToJson(layer);

        Assert.Empty(problems);
        Assert.Equal($"{{\"retention.total_days\":14,\"{Motion}\":false,\"{Tamper}\":true}}", json);
        Assert.Equal(json, SettingsCodec.ToJson(SettingsCodec.Parse(json, problems)));
        Assert.Empty(problems);
    }

    [Fact]
    public void Inheriting_one_kind_returns_it_to_the_layer_before_and_leaves_the_others()
    {
        SettingsLayer camera = Layer((Motion, true), (Tamper, false));

        SettingsLayer reset = SettingsCodec.Inherit(camera, Motion);
        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, Layer((Motion, false)), reset);

        Assert.False(resolved.Settings.RecordsEvent("onvif_profile_t", "motion"));
        Assert.Equal(SettingLayer.Global, resolved.Sources[Motion].Layer);
        Assert.False(resolved.Settings.RecordsEvent("onvif_profile_t", "tamper"));
        Assert.Null(SettingsCodec.Inherit(SettingsCodec.Inherit(reset, Tamper), Tamper).EventRecording);
    }

    [Fact]
    public void Switching_a_kind_off_is_one_live_change_and_naming_it_on_where_it_was_recorded_is_none()
    {
        EffectiveSettings before = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty).Settings;
        EffectiveSettings off = SettingsResolver.Resolve(Defaults, Layer((Motion, false))).Settings;
        EffectiveSettings namedOn = SettingsResolver.Resolve(Defaults, Layer((Motion, true))).Settings;

        SettingChange change = Assert.Single(SettingsComparison.Compare(before, off));
        Assert.Equal((Motion, ChangeImpact.Live), (change.Path, change.Impact));
        Assert.False(RecorderBoundSettings.IsBound(Motion));
        Assert.Empty(SettingsComparison.Compare(before, namedOn));
    }

    [Theory]
    [InlineData("onvif_profile_t", "vendor.Monitoring/ProcessorUsage")]
    [InlineData("onvif_profile_m", "vendor.Device/HardwareFailure/StorageFailure")]
    public void A_camera_status_report_is_always_recorded_and_no_layer_can_switch_it_off(string source, string kind)
    {
        string path = EventRecordPaths.Of(source, kind);
        var problems = new List<SettingProblem>();
        SettingsLayer layer = Apply(SettingsLayer.Empty, JsonSerializer.Serialize(new Dictionary<string, bool> { [path] = false }), problems);

        SettingProblem problem = Assert.Single(problems);
        Assert.Equal(path, problem.Path);
        Assert.Contains("status report, which is always recorded", problem.Message, StringComparison.Ordinal);
        Assert.Same(SettingsLayer.Empty, layer);
        Assert.False(SettingsCodec.IsSetting(path));
        Assert.False(EventRecordPaths.TryParse(path, out _, out _));

        // A layer that holds one anyway (written before this rule) is refused by the validator, and the entry is not resolved.
        SettingsLayer stale = Layer((path, false));
        Assert.Equal(path, Assert.Single(SettingsValidator.Validate(stale, SettingLayer.Global)).Path);
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, stale, stale).Settings;
        Assert.Empty(settings.EventRecording);
        Assert.True(settings.RecordsEvent(source, kind));
    }

    [Fact]
    public void A_layer_switches_at_most_256_event_types_and_one_more_is_refused()
    {
        SettingsLayer Many(int count) => Layer([.. Enumerable.Range(0, count).Select(i => ($"events.record.onvif_profile_t.vendor.RuleEngine/Rule{i}", false))]);

        Assert.Empty(SettingsValidator.Validate(Many(SettingLimits.MaxEventRecordEntries), SettingLayer.Camera));
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(Many(SettingLimits.MaxEventRecordEntries + 1), SettingLayer.Camera));
        Assert.Equal("events.record.*", problem.Path);
        Assert.Equal(256, SettingLimits.MaxEventRecordEntries);
    }

    [Fact]
    public void The_effective_value_is_on_unless_a_layer_switched_the_kind_off()
    {
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, Layer((Motion, false))).Settings;

        Assert.Equal(false, SettingsCodec.ValueOf(settings, Motion));
        Assert.Equal(true, SettingsCodec.ValueOf(settings, Tamper));
    }

    private static EffectiveSettings Detecting(bool on) => Defaults with { DetectionEnabled = on };

    [Fact]
    public void Our_motion_and_each_label_of_our_detector_are_settings_of_their_own()
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = Apply(SettingsLayer.Empty, $"{{ \"{OurMotion}\": true, \"{OurPerson}\": false }}", problems);

        Assert.Empty(problems);
        Assert.True(EventRecordPaths.TryParse(OurPerson, out string source, out string kind));
        Assert.Equal(("server_analytics", "person"), (source, kind));
        Assert.All(["person", "vehicle", "animal"], label => Assert.True(SettingsCodec.IsSetting($"events.record.server_analytics.{label}")));
        EffectiveSettings settings = SettingsResolver.Resolve(Detecting(true), layer).Settings;
        Assert.True(settings.RecordsEvent("server_motion", "motion"));
        Assert.False(settings.RecordsEvent("server_analytics", "person"));
        Assert.True(settings.RecordsEvent("server_analytics", "vehicle"));
    }

    [Fact]
    public void Our_motion_starts_off_whether_the_detector_is_on_or_off()
    {
        // Motion detections are off until someone switches them on.
        EffectiveSettings detecting = SettingsResolver.Resolve(Detecting(true), SettingsLayer.Empty).Settings;
        EffectiveSettings idle = SettingsResolver.Resolve(Detecting(false), SettingsLayer.Empty).Settings;

        Assert.False(detecting.RecordsEvent("server_motion", "motion"));
        Assert.Equal(false, SettingsCodec.ValueOf(detecting, OurMotion));
        Assert.False(idle.RecordsEvent("server_motion", "motion"));
        Assert.Equal(false, SettingsCodec.ValueOf(idle, OurMotion));

        // Every other kind starts on either way, our labels too.
        Assert.True(detecting.RecordsEvent("server_analytics", "person"));
        Assert.True(detecting.RecordsEvent("onvif_profile_t", "motion"));
    }

    [Fact]
    public void Our_motion_is_off_on_every_camera_until_a_layer_sets_it()
    {
        var detectorOnHere = new SettingsLayer { DetectionEnabled = true };

        EffectiveSettings camera = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, detectorOnHere).Settings;
        EffectiveSettings pinned = SettingsResolver.Resolve(Defaults, Layer((OurMotion, true)), detectorOnHere).Settings;

        Assert.False(camera.RecordsEvent("server_motion", "motion"));
        Assert.False(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, SettingsLayer.Empty).Settings.RecordsEvent("server_motion", "motion"));
        Assert.True(pinned.RecordsEvent("server_motion", "motion"));
    }

    [Fact]
    public void A_camera_value_of_our_kinds_beats_the_global_one_both_ways()
    {
        EffectiveSettings on = SettingsResolver.Resolve(Defaults, Layer((OurPerson, false), (OurMotion, false)), Layer((OurPerson, true), (OurMotion, true))).Settings;
        EffectiveSettings off = SettingsResolver.Resolve(Defaults, Layer((OurPerson, true)), Layer((OurPerson, false))).Settings;

        Assert.True(on.RecordsEvent("server_analytics", "person"));
        Assert.True(on.RecordsEvent("server_motion", "motion"));
        Assert.False(off.RecordsEvent("server_analytics", "person"));
    }

    [Fact]
    public void The_cameras_sources_resolve_and_refuse_as_before()
    {
        EffectiveSettings detecting = SettingsResolver.Resolve(Detecting(true), Layer((Motion, false))).Settings;

        Assert.False(detecting.RecordsEvent("onvif_profile_t", "motion"));
        Assert.True(detecting.RecordsEvent("onvif_profile_t", "tamper"));
        Assert.False(detecting.RecordsEvent("onvif_profile_t", "io_input"));
        Assert.Contains("status report", EventRecordPaths.Refusal("events.record.onvif_profile_t.vendor.Monitoring/ProcessorUsage"), StringComparison.Ordinal);
        Assert.False(EventRecordPaths.TryParse("events.record.onvif_profile_t.vendor.Monitoring/ProcessorUsage", out _, out _));
    }
}
