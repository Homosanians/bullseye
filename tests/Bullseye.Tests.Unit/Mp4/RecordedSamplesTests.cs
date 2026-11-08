using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>What the recorder writes, read back out as access units (Phase 1f D4): the round trip through the real writer.</summary>
public sealed class RecordedSamplesTests
{
    private const long Frame = MediaTime.ClockRate / 5;

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void The_init_segment_gives_the_codec_and_its_parameter_sets_as_annex_b(VideoCodec codec)
    {
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, Key(codec)));

        RecordedVideoTrack track = Assert.IsType<RecordedVideoTrack>(RecordedSamples.VideoTrack(writer.CreateInitSegment().Span));

        byte[] expected = codec == VideoCodec.H264
            ? TestStreams.AnnexB(TestStreams.Sps264, TestStreams.Pps264)
            : TestStreams.AnnexB(TestStreams.Vps265, TestStreams.Sps265, TestStreams.Pps265);
        Assert.Equal((codec, 1u, 4), (track.Codec, track.TrackId, track.NalLengthSize));
        Assert.Equal(expected, track.ParameterSets);
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void A_fragment_gives_back_its_access_units_in_annex_b_without_parameter_sets_and_with_their_times(VideoCodec codec)
    {
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, Key(codec)));
        RecordedVideoTrack track = RecordedSamples.VideoTrack(writer.CreateInitSegment().Span)!;
        writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Key(codec)), new AccessUnit(new MediaTime(Frame), false, Delta(codec))], new MediaTime(2 * Frame));
        byte[] second = writer.WriteFragment([new AccessUnit(new MediaTime(2 * Frame), true, Key(codec)), new AccessUnit(new MediaTime(3 * Frame), false, Delta(codec))], new MediaTime(4 * Frame)).ToArray();

        RecordedFragment fragment = Assert.IsType<RecordedFragment>(RecordedSamples.Read(second, fragmentOffset: 1000, track));

        byte[] keySlice = codec == VideoCodec.H264 ? TestStreams.AnnexB(TestStreams.Slice264(idr: true)) : TestStreams.AnnexB(TestStreams.Slice265(irap: true));
        Assert.Equal((1u, 2 * Frame), (fragment.TrackId, fragment.BaseDecodeTime));
        Assert.Equal([(2 * Frame, true), (3 * Frame, false)], fragment.Samples.Select(sample => (sample.DecodeTime, sample.Keyframe)));
        Assert.Equal(keySlice, fragment.Samples[0].AnnexB);
        Assert.Equal(Delta(codec), fragment.Samples[1].AnnexB);
        Assert.Equal((1u, 2 * Frame), RecordedSamples.Head(second));
    }

    [Fact]
    public void Bytes_that_are_not_a_whole_fragment_are_not_read()
    {
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(VideoCodec.H264)));
        RecordedVideoTrack track = RecordedSamples.VideoTrack(writer.CreateInitSegment().Span)!;
        byte[] fragment = writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Key(VideoCodec.H264))], new MediaTime(Frame)).ToArray();

        Assert.Null(RecordedSamples.Read(fragment.AsSpan(0, fragment.Length - 3), 0, track));
        Assert.Null(RecordedSamples.Read(fragment.AsSpan(0, 20), 0, track));
        Assert.Null(RecordedSamples.VideoTrack(writer.CreateInitSegment().Span[..40]));
    }

    [Fact]
    public void Nal_lengths_become_start_codes_and_a_length_past_the_sample_is_refused()
    {
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x65, 7, 0, 0, 0, 1, 0x41 }, RecordedSamples.ToAnnexB([0, 2, 0x65, 7, 0, 1, 0x41], nalLengthSize: 2));
        Assert.Throws<InvalidDataException>(() => RecordedSamples.ToAnnexB([0, 0, 0, 9, 0x65], nalLengthSize: 4));
    }

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? TestStreams.Keyframe264() : TestStreams.Keyframe265();

    private static byte[] Delta(VideoCodec codec) => codec == VideoCodec.H264 ? TestStreams.Delta264() : TestStreams.Delta265();
}
