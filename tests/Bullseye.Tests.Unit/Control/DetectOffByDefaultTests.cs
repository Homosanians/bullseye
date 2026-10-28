using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The camera event types whose Detect starts off: input signal, image too dark, scene change and object count.
/// A value a layer stores wins both ways.
/// </summary>
public class DetectOffByDefaultTests
{
    private const string ProfileT = CameraEventSources.ProfileT;
    private const string ProfileM = CameraEventSources.ProfileM;
    private const string Input = "events.record.onvif_profile_t.io_input";
    private const string TooDark = "events.record.onvif_profile_t.vendor.VideoSource/ImageTooDark/ImagingService";

    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    private static SettingsLayer Layer(params (string Path, bool On)[] entries) =>
        new() { EventRecording = entries.ToDictionary(entry => entry.Path, entry => entry.On, StringComparer.Ordinal) };

    private static EffectiveSettings Resolve(SettingsLayer global, SettingsLayer? camera = null) =>
        SettingsResolver.Resolve(Defaults, global, camera).Settings;

    [Theory]
    [InlineData(ProfileT, "io_input")]
    [InlineData(ProfileM, "io_input")]
    [InlineData(ProfileT, "vendor.videosource/imagetoodark/imagingservice")]
    [InlineData(ProfileT, "vendor.VideoSource/GlobalSceneChange/AnalyticsService")]
    [InlineData(ProfileT, "vendor.RuleEngine/CountAggregation/Counter")]
    [InlineData(ProfileM, "vendor.RuleEngine/CountAggregation/Counter")]
    public void Each_of_the_four_types_is_not_recorded_when_no_layer_sets_it(string source, string kind)
    {
        EffectiveSettings settings = Resolve(SettingsLayer.Empty, SettingsLayer.Empty);

        Assert.True(DetectOffByDefault.Applies(source, kind));
        Assert.False(settings.RecordsEvent(source, kind));
        Assert.Equal(false, SettingsCodec.ValueOf(settings, EventRecordPaths.Of(source, kind)));
    }

    [Theory]
    [InlineData("vendor.VIDEOSOURCE/ImageTooDark")]
    [InlineData("vendor.VideoSource/ImageTooDark/AnalyticsService")]
    [InlineData("vendor.videosource/globalscenechange/ImagingService/Extra")]
    [InlineData("vendor.RULEENGINE/countaggregation/CounterRule")]
    public void A_vendor_variant_with_another_suffix_and_case_is_off_too(string kind)
    {
        Assert.False(Resolve(SettingsLayer.Empty).RecordsEvent(ProfileT, kind));
    }

    [Theory]
    [InlineData(ProfileT, "motion")]
    [InlineData(ProfileT, "tamper")]
    [InlineData(ProfileT, "audio_alarm")]
    [InlineData(ProfileM, "person")]
    [InlineData(ProfileM, "line_cross")]
    [InlineData(ProfileT, "vendor.VideoSource/MotionAlarm")]
    [InlineData(ProfileT, "vendor.VideoSource/ImageTooDarkish")]
    [InlineData(ProfileT, "vendor.VideoSource/ImageTooBright/ImagingService")]
    [InlineData(ProfileT, "vendor.RuleEngine/TamperDetector/Tamper")]
    public void Motion_tamper_and_every_other_type_stay_recorded_by_default(string source, string kind)
    {
        Assert.False(DetectOffByDefault.Applies(source, kind));
        Assert.True(Resolve(SettingsLayer.Empty).RecordsEvent(source, kind));
    }

    [Fact]
    public void A_stored_true_on_the_global_layer_records_the_type()
    {
        EffectiveSettings settings = Resolve(Layer((Input, true)), SettingsLayer.Empty);

        Assert.True(settings.RecordsEvent(ProfileT, "io_input"));
        Assert.Equal(true, SettingsCodec.ValueOf(settings, Input));
    }

    [Fact]
    public void A_camera_override_wins_over_the_default_and_over_the_global_layer()
    {
        ResolvedSettings on = SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, Layer((TooDark, true)));
        ResolvedSettings off = SettingsResolver.Resolve(Defaults, Layer((TooDark, true)), Layer((TooDark, false)));

        Assert.True(on.Settings.RecordsEvent(ProfileT, "vendor.VideoSource/ImageTooDark/ImagingService"));
        Assert.Equal(SettingLayer.Camera, on.Sources[TooDark].Layer);
        Assert.False(off.Settings.RecordsEvent(ProfileT, "vendor.VideoSource/ImageTooDark/ImagingService"));
    }

    [Fact]
    public void Storing_the_default_value_is_no_change_and_switching_it_on_is_one_live_change()
    {
        EffectiveSettings before = Resolve(SettingsLayer.Empty);

        Assert.Empty(SettingsComparison.Compare(before, Resolve(Layer((Input, false)))));
        SettingChange change = Assert.Single(SettingsComparison.Compare(before, Resolve(Layer((Input, true)))));
        Assert.Equal((Input, ChangeImpact.Live), (change.Path, change.Impact));
    }

    [Fact]
    public void The_box_own_events_are_never_off_by_default()
    {
        Assert.False(DetectOffByDefault.Applies(EventSources.System, CameraEventKinds.IoInput));
    }
}
