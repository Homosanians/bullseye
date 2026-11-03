using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The wanted camera settings, ordered codec preferences, empty (unused) unless set.</summary>
public class WantedCodecSettingsTests
{
    [Fact]
    public void Both_lists_start_empty_so_the_box_leaves_every_camera_as_it_is()
    {
        Assert.Empty(BuiltInDefaults.Settings.PreferVideoCodecs);
        Assert.Empty(BuiltInDefaults.Settings.PreferAudioCodecs);
    }

    [Fact]
    public void Known_names_in_any_order_and_empty_lists_are_valid_at_both_layers()
    {
        var layer = new SettingsLayer { PreferVideoCodecs = ["MJPEG", "H264", "H265"], PreferAudioCodecs = ["G726", "G711", "AAC"] };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PreferVideoCodecs = [], PreferAudioCodecs = [] }, SettingLayer.Camera));
    }

    [Fact]
    public void A_name_the_box_does_not_know_is_refused_at_its_place_in_the_list()
    {
        var layer = new SettingsLayer { PreferVideoCodecs = ["H265", "VP9"], PreferAudioCodecs = ["H264"] };

        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(layer, SettingLayer.Global);

        Assert.Equal(["camera.prefer.audio_codecs[0]", "camera.prefer.video_codecs[1]"], problems.Select(problem => problem.Path).Order(StringComparer.Ordinal));
        Assert.All(problems, problem => Assert.False(string.IsNullOrWhiteSpace(problem.Message)));
    }

    [Fact]
    public void A_codec_may_be_listed_once()
    {
        var layer = new SettingsLayer { PreferVideoCodecs = ["H264", "H265", "H264"], PreferAudioCodecs = ["AAC", "AAC"] };

        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(layer, SettingLayer.Camera);

        Assert.Equal(["camera.prefer.audio_codecs[1]", "camera.prefer.video_codecs[2]"], problems.Select(problem => problem.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Only_reordering_a_list_is_a_change_because_the_order_is_the_value()
    {
        EffectiveSettings before = BuiltInDefaults.Settings with { PreferVideoCodecs = ["H265", "H264"], PreferAudioCodecs = ["AAC", "G711"] };
        EffectiveSettings after = BuiltInDefaults.Settings with { PreferVideoCodecs = ["H264", "H265"], PreferAudioCodecs = ["G711", "AAC"] };

        Assert.Equal(
            [SettingPaths.PreferAudioCodecs, SettingPaths.PreferVideoCodecs],
            SettingsComparison.Compare(before, after).Select(change => change.Path).Order(StringComparer.Ordinal));
        Assert.Empty(SettingsComparison.Compare(before, before with { PreferVideoCodecs = ["H265", "H264"] }));
    }

    [Fact]
    public void A_camera_that_lists_nothing_of_its_own_beats_a_global_list()
    {
        var global = new SettingsLayer { PreferAudioCodecs = ["AAC"] };

        ResolvedSettings own = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, new SettingsLayer { PreferAudioCodecs = [] });
        ResolvedSettings inherits = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, SettingsLayer.Empty);

        Assert.Empty(own.Settings.PreferAudioCodecs);
        Assert.Equal(["AAC"], inherits.Settings.PreferAudioCodecs);
    }

    [Fact]
    public void The_lists_read_and_write_as_json_in_their_order()
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Parse("""{"camera.prefer.video_codecs":["H264","H265"],"camera.prefer.audio_codecs":[]}""", problems);

        Assert.Empty(problems);
        Assert.Equal(["H264", "H265"], layer.PreferVideoCodecs);
        Assert.Equal([], layer.PreferAudioCodecs!);
    }

    [Fact]
    public void An_empty_list_leaves_the_camera_as_it_is()
    {
        Assert.Equal(new WantedCodec(WantedCodecOutcome.Unused, null), WantedCodecs.Pick([], ["H264", "H265"], "H264"));
    }

    [Fact]
    public void The_first_listed_codec_the_stream_offers_is_picked()
    {
        Assert.Equal(new WantedCodec(WantedCodecOutcome.Change, "H264"), WantedCodecs.Pick(["MJPEG", "H264", "H265"], ["H265", "H264"], "H265"));
        Assert.Equal(new WantedCodec(WantedCodecOutcome.Change, "AAC"), WantedCodecs.Pick(["AAC", "G711"], ["G711", "AAC"], "G711"));
    }

    [Fact]
    public void A_stream_that_holds_the_pick_already_is_not_changed()
    {
        Assert.Equal(new WantedCodec(WantedCodecOutcome.Holds, "H265"), WantedCodecs.Pick(["H265", "H264"], ["H264", "H265"], "h265"));
    }

    [Fact]
    public void A_stream_that_offers_none_of_the_list_is_left_alone_and_says_so()
    {
        Assert.Equal(new WantedCodec(WantedCodecOutcome.NoneOffered, null), WantedCodecs.Pick(["AAC"], ["G711", "G726"], "G711"));
        Assert.Equal(new WantedCodec(WantedCodecOutcome.NoneOffered, null), WantedCodecs.Pick(["MJPEG"], ["H264"], "H264"));
    }
}
