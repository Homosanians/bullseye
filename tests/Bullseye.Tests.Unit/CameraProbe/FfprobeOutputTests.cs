using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class FfprobeOutputTests
{
    [Fact]
    public void Reads_video_and_audio_facts_from_the_stream_list()
    {
        const string Json = """
            {"streams":[
              {"index":0,"codec_name":"hevc","profile":"Main","codec_type":"video","width":2560,"height":1440,"has_b_frames":0,"avg_frame_rate":"20/1"},
              {"index":1,"codec_name":"pcm_mulaw","codec_type":"audio","sample_rate":"8000"}
            ]}
            """;

        StreamFacts facts = FfprobeOutput.ParseStreams(Json, gopFrames: 80);

        Assert.Equal(new StreamFacts("hevc", "Main", 2560, 1440, 20, false, 80, "pcm_mulaw", 8000), facts);
        Assert.Equal(4, facts.GopSeconds);
    }

    [Fact]
    public void A_stream_without_audio_or_with_no_output_has_nulls()
    {
        StreamFacts videoOnly = FfprobeOutput.ParseStreams(
            """{"streams":[{"codec_name":"h264","codec_type":"video","width":640,"height":360,"has_b_frames":2,"avg_frame_rate":"0/0","r_frame_rate":"25/1"}]}""",
            gopFrames: null);
        StreamFacts nothing = FfprobeOutput.ParseStreams(string.Empty, gopFrames: null);

        Assert.Null(videoOnly.AudioCodec);
        Assert.True(videoOnly.HasBFrames);
        Assert.Equal(25, videoOnly.FrameRate);
        Assert.Null(videoOnly.GopSeconds);
        Assert.Null(nothing.VideoCodec);
    }

    [Fact]
    public void The_gop_is_the_number_of_packets_from_one_keyframe_to_the_next()
    {
        string flags = string.Join('\n', Enumerable.Range(0, 250).Select(i => i % 80 == 0 ? "K__" : "___"));

        Assert.Equal(80, FfprobeOutput.GopFrames(flags));
    }

    [Fact]
    public void Two_key_packets_in_a_row_at_the_start_are_not_a_one_frame_gop()
    {
        // What a real camera sent: parameter sets and the first picture are both flagged K.
        string flags = "K__\nK__\n" + string.Join('\n', Enumerable.Repeat("___", 78)) + "\nK__\n" + string.Join('\n', Enumerable.Repeat("___", 79)) + "\nK__\n";

        Assert.Equal(80, FfprobeOutput.GopFrames(flags));
    }

    [Theory]
    [InlineData("")]
    [InlineData("___\n___\n")]
    [InlineData("K__\n___\n___\n")]
    public void Fewer_than_two_keyframes_give_no_gop(string flags)
    {
        Assert.Null(FfprobeOutput.GopFrames(flags));
    }
}

public class KeyframeRequestOutcomeTests
{
    private static string Flags(params int[] gops) =>
        string.Join('\n', gops.SelectMany(gop => Enumerable.Range(0, gop).Select(i => i == 0 ? "K__" : "___"))) + "\nK__\n";

    [Fact]
    public void A_gop_clearly_shorter_than_usual_means_the_keyframe_came()
    {
        Assert.Equal(KeyframeRequestOutcome.Honored, FfprobeOutput.KeyframeRequestOutcome(Flags(100, 37, 100), usualGopFrames: 100));
    }

    [Fact]
    public void Only_usual_gops_mean_no_extra_keyframe_was_seen()
    {
        Assert.Equal(KeyframeRequestOutcome.NotSeen, FfprobeOutput.KeyframeRequestOutcome(Flags(100, 100, 100), usualGopFrames: 100));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(null)]
    public void A_short_or_unknown_usual_gop_cannot_show_it(int? usual)
    {
        Assert.Equal(KeyframeRequestOutcome.CannotTell, FfprobeOutput.KeyframeRequestOutcome(Flags(12, 5, 12), usual));
    }
}
