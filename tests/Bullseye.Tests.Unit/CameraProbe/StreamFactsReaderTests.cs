using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class StreamFactsReaderTests
{
    private const long FrameTicks = 3600; // 40 ms at 90 kHz: 25 frames a second

    /// <summary>Frames in the order they were shown, a keyframe every <paramref name="gop"/> frames.</summary>
    private static WatchedFrame[] Frames(int count, int gop, int first = 0) =>
        [.. Enumerable.Range(first, count).Select(i => new WatchedFrame(new MediaTime(i * FrameTicks), i % gop == 0))];

    [Fact]
    public void An_h264_stream_gives_its_profile_and_size_from_the_first_keyframe()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch
        {
            Video = VideoCodec.H264,
            FirstKeyframe = TestStreams.Keyframe264(),
            Before = Frames(100, 25),
            After = Frames(50, 25, first: 100),
        });

        Assert.Equal("h264", facts.VideoCodec);
        Assert.Equal("High", facts.VideoProfile);
        Assert.Equal(640, facts.Width);
        Assert.Equal(360, facts.Height);
    }

    [Fact]
    public void A_baseline_stream_that_sets_the_constraint_is_constrained_baseline()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch
        {
            Video = VideoCodec.H264,
            FirstKeyframe = TestStreams.AnnexB(TestStreams.OtherSps264, TestStreams.OtherPps264, TestStreams.Slice264(idr: true)),
        });

        Assert.Equal("Constrained Baseline", facts.VideoProfile);
        Assert.Equal(320, facts.Width);
        Assert.Equal(240, facts.Height);
    }

    [Fact]
    public void An_h265_stream_gives_its_profile_and_size_from_the_first_keyframe()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch
        {
            Video = VideoCodec.H265,
            FirstKeyframe = TestStreams.Keyframe265(),
        });

        Assert.Equal("hevc", facts.VideoCodec);
        Assert.Equal("Main", facts.VideoProfile);
        Assert.Equal(650, facts.Width);
        Assert.Equal(362, facts.Height);
    }

    [Fact]
    public void A_keyframe_that_cannot_be_read_leaves_the_codec_and_no_profile_or_size()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch
        {
            Video = VideoCodec.H264,
            FirstKeyframe = TestStreams.AnnexB([0x67, 0x64], TestStreams.Slice264(idr: true)),
        });

        Assert.Equal("h264", facts.VideoCodec);
        Assert.Null(facts.VideoProfile);
        Assert.Null(facts.Width);
        Assert.Null(facts.Height);
    }

    [Fact]
    public void The_frame_rate_is_what_was_seen_over_the_whole_watch()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch
        {
            Video = VideoCodec.H264,
            Before = Frames(100, 25),
            After = Frames(51, 25, first: 100),
        });

        Assert.NotNull(facts.FrameRate);
        Assert.Equal(25, facts.FrameRate.Value, precision: 6);
    }

    [Fact]
    public void The_gop_is_counted_before_the_keyframe_request_only()
    {
        // After the request the camera begins a new GOP early; that one must not count.
        WatchedFrame[] after = [.. Frames(10, 50, first: 140), .. Frames(60, 10, first: 150)];

        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H264, Before = Frames(140, 50), After = after });

        Assert.Equal(50, facts.GopFrames);
        Assert.Equal(2, facts.GopSeconds);
    }

    [Fact]
    public void Frames_that_arrive_in_the_order_they_are_shown_mean_no_b_frames()
    {
        Assert.False(StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H264, Before = Frames(50, 25) }).HasBFrames);
    }

    [Fact]
    public void A_frame_shown_before_the_one_that_arrived_ahead_of_it_means_b_frames()
    {
        // Sent I P B B: the P frame is shown after the two B frames that follow it.
        WatchedFrame[] frames =
        [
            new(new MediaTime(0), true),
            new(new MediaTime(3 * FrameTicks), false),
            new(new MediaTime(1 * FrameTicks), false),
            new(new MediaTime(2 * FrameTicks), false),
            new(new MediaTime(6 * FrameTicks), false),
            new(new MediaTime(4 * FrameTicks), false),
            new(new MediaTime(5 * FrameTicks), false),
        ];

        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H264, Before = frames });

        Assert.True(facts.HasBFrames);
        Assert.NotNull(facts.FrameRate);
        Assert.Equal(25, facts.FrameRate.Value, precision: 6);
    }

    [Fact]
    public void Too_few_frames_say_nothing_about_rate_or_b_frames()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H264, Before = Frames(1, 25) });

        Assert.Null(facts.FrameRate);
        Assert.Null(facts.HasBFrames);
        Assert.Null(facts.GopFrames);
    }

    [Theory]
    [InlineData("PCMA", 8000, "pcm_alaw")]
    [InlineData("PCMU", 8000, "pcm_mulaw")]
    [InlineData("AAC", 16000, "aac")]
    public void The_audio_codec_and_sample_rate_come_from_the_stream_description(string codec, int clockRate, string expected)
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H264, AudioCodec = codec, AudioClockRate = clockRate });

        Assert.Equal(expected, facts.AudioCodec);
        Assert.Equal(clockRate, facts.AudioSampleRate);
    }

    [Fact]
    public void A_stream_without_audio_has_none()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Video = VideoCodec.H265 });

        Assert.Null(facts.AudioCodec);
        Assert.Null(facts.AudioSampleRate);
    }

    [Fact]
    public void A_watch_that_failed_before_the_description_has_no_facts()
    {
        StreamFacts facts = StreamFactsReader.Read(new StreamWatch { Failure = RtspEndReason.Refused, FailureDetail = "could not connect" });

        Assert.Null(facts.VideoCodec);
    }
}
