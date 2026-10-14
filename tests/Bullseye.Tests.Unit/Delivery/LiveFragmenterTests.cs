using System.Text;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

public class LiveFragmenterTests
{
    private static FragmentScan Scan(IEnumerable<LiveMessage> messages)
    {
        var file = new MemoryStream();
        foreach (LiveMessage message in messages.Where(message => !message.IsText))
        {
            file.Write(message.Payload.Span);
        }

        file.Position = 0;
        return FragmentReader.Read(file);
    }

    [Fact]
    public void The_first_keyframe_gives_the_description_and_the_init_segment_and_holds_the_frame()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);

        IReadOnlyList<LiveMessage> messages = fragmenter.Push(Key(0));

        Assert.Equal(2, messages.Count);
        Assert.True(messages[0].IsText);
        Assert.Equal("{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"width\":640,\"height\":360}", Encoding.UTF8.GetString(messages[0].Payload.Span));
        Assert.Equal("ftyp", Encoding.ASCII.GetString(messages[1].Payload.Span.Slice(4, 4)));
    }

    [Fact]
    public void Every_frame_but_the_newest_is_one_fragment_that_lasts_until_the_next()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta(3 * F), Key(4 * F)])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        FragmentScan scan = Scan(messages);

        Assert.Equal(
            [new Fragment(1, 0, F, 1), new Fragment(1, F, 2 * F, 1), new Fragment(1, 3 * F, F, 1)],
            scan.Fragments);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void A_stream_that_does_not_begin_with_a_keyframe_or_changes_its_parameter_sets_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new LiveFragmenter(VideoCodec.H264).Push(Delta(0)));

        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        fragmenter.Push(Delta(F));
        Assert.Throws<CodecConfigurationChangedException>(() =>
        {
            fragmenter.Push(OtherKey(2 * F));
            fragmenter.Push(Delta(3 * F));
        });
    }

    [Fact]
    public void A_frame_whose_time_does_not_move_forward_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(F));

        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta(F)));
        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta(0)));
    }

    [Fact]
    public void A_frame_more_than_thirty_seconds_after_the_one_before_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        Assert.Single(fragmenter.Push(Delta(30 * S)));

        Assert.Throws<ArgumentException>(() => fragmenter.Push(Delta((60 * S) + 1)));
    }

    [Fact]
    public void A_viewers_timeline_starts_at_zero_wherever_the_stream_is()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(1000 * S), Delta((1000 * S) + F), Delta((1000 * S) + (2 * F))])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.Equal([new Fragment(1, 0, F, 1), new Fragment(1, F, F, 1)], Scan(messages).Fragments);
    }

    [Fact]
    public void Each_frame_is_a_message_of_its_own_that_holds_one_moof_and_one_mdat()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var messages = new List<LiveMessage>();
        foreach (AccessUnit unit in (AccessUnit[])[Key(0), Delta(F), Delta(2 * F), Key(3 * F)])
        {
            messages.AddRange(fragmenter.Push(unit));
        }

        Assert.Equal(5, messages.Count);
        Assert.Equal(["ftyp", "moov"], Mp4Box.Parse(messages[1].Payload.Span).Select(box => box.Type));
        Assert.All(messages.Skip(2), message =>
        {
            Assert.False(message.IsText);
            Assert.Equal(["moof", "mdat"], Mp4Box.Parse(message.Payload.Span).Select(box => box.Type));
        });
    }

    [Fact]
    public void With_the_configuration_of_the_session_a_keyframe_without_parameter_sets_is_a_place_to_start()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);
        var fragmenter = new LiveFragmenter(configuration);

        IReadOnlyList<LiveMessage> first = fragmenter.Push(BareKey(S));
        IReadOnlyList<LiveMessage> second = fragmenter.Push(Delta(S + F));

        Assert.Equal("{\"type\":\"init\",\"codec\":\"avc1.64001F\",\"width\":640,\"height\":360}", Encoding.UTF8.GetString(first[0].Payload.Span));
        Assert.Equal([new Fragment(1, 0, F, 1)], Scan([.. first, .. second]).Fragments);

        // Without it there is nothing to make an init segment of.
        Assert.Throws<ArgumentException>(() => new LiveFragmenter(VideoCodec.H264).Push(BareKey(S)));
    }

    [Fact]
    public void With_the_configuration_of_the_session_the_first_frame_is_still_a_keyframe_and_other_sets_are_still_refused()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(0).Data);

        Assert.Throws<ArgumentException>(() => new LiveFragmenter(configuration).Push(Delta(0)));

        var fragmenter = new LiveFragmenter(configuration);
        fragmenter.Push(OtherKey(0));
        Assert.Throws<CodecConfigurationChangedException>(() => fragmenter.Push(Delta(F)));
    }

    [Fact]
    public void A_picture_parameter_set_first_seen_in_front_of_another_frame_than_a_keyframe_is_refused()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        fragmenter.Push(Key(0));
        fragmenter.Push(new AccessUnit(At(F), false, TestStreams.AnnexB(TestStreams.OtherPps264, TestStreams.Slice264(idr: false))));

        CodecConfigurationChangedException refused = Assert.Throws<CodecConfigurationChangedException>(() => fragmenter.Push(Delta(2 * F)));

        Assert.Null(refused.NewConfiguration);
    }

    [Fact]
    public void An_H265_stream_is_described_by_its_own_codec_string()
    {
        var fragmenter = new LiveFragmenter(VideoCodec.H265);

        IReadOnlyList<LiveMessage> messages = fragmenter.Push(Key(0, VideoCodec.H265));

        Assert.Equal("{\"type\":\"init\",\"codec\":\"hvc1.1.6.L63.90\",\"width\":650,\"height\":362}", Encoding.UTF8.GetString(messages[0].Payload.Span));
    }
}
