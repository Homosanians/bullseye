using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class FragmentTrackerTests
{
    private const int Cap = 4000;
    private const byte Start = 0x80;
    private const byte End = 0x40;

    public static TheoryData<VideoCodec> Codecs => [VideoCodec.H264, VideoCodec.H265];

    /// <summary>A fragmentation unit: FU-A for H.264 (type 28), FU for H.265 (type 49), with the given start and end bits.</summary>
    private static byte[] Fragment(VideoCodec codec, byte bits, int dataLength = 100) =>
        codec == VideoCodec.H264
            ? [0x7C, (byte)(bits | 0x05), .. new byte[dataLength]]
            : [0x62, 0x01, (byte)(bits | 0x13), .. new byte[dataLength]];

    private static byte[] Single(VideoCodec codec) => codec == VideoCodec.H264 ? [0x41, 0x9A, 0x01] : [0x02, 0x01, 0xD0];

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_packet_that_is_not_a_fragment_is_none_of_its_business(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);

        Assert.Equal(FragmentVerdict.NotAFragment, tracker.Check(Single(codec)));
        Assert.False(tracker.IsOpen);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Start_middle_and_end_are_accepted_and_the_end_closes_the_unit(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);

        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, Start)));
        Assert.True(tracker.IsOpen);
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, 0)));
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, End)));
        Assert.False(tracker.IsOpen);
        Assert.Equal(0, tracker.OpenBytes);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_middle_or_end_fragment_with_no_start_before_it_is_an_orphan(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);

        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(Fragment(codec, 0)));
        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(Fragment(codec, End)));
        Assert.False(tracker.IsOpen);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void After_the_end_fragment_another_middle_or_end_is_an_orphan(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);
        tracker.Check(Fragment(codec, Start));
        tracker.Check(Fragment(codec, End));

        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(Fragment(codec, End)));
        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(Fragment(codec, 0)));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Closing_makes_what_follows_an_orphan_until_the_next_start(VideoCodec codec)
    {
        // Closed by the receiver when a frame is handed over, thrown away, or the depacketizer is replaced.
        var tracker = new FragmentTracker(codec, Cap);
        tracker.Check(Fragment(codec, Start));

        tracker.Close();

        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(Fragment(codec, 0)));
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, Start)));
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, 0)));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void The_bytes_of_the_open_unit_are_counted_from_its_start_and_capped(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);
        byte[] start = Fragment(codec, Start, 1000);
        byte[] middle = Fragment(codec, 0, 1000);

        Assert.Equal(FragmentVerdict.Accept, tracker.Check(start));
        Assert.Equal(start.Length, tracker.OpenBytes);
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(middle));
        Assert.Equal(FragmentVerdict.Accept, tracker.Check(middle));
        Assert.Equal(FragmentVerdict.TooLarge, tracker.Check(middle));
        Assert.False(tracker.IsOpen);
        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(middle));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_start_fragment_starts_the_count_over(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);
        tracker.Check(Fragment(codec, Start, 3000));

        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, Start, 3000)));
        Assert.InRange(tracker.OpenBytes, 3000, 3010);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_start_fragment_larger_than_the_cap_is_too_large_by_itself(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);

        Assert.Equal(FragmentVerdict.TooLarge, tracker.Check(Fragment(codec, Start, 5000)));
        Assert.False(tracker.IsOpen);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_fragment_with_start_and_end_both_set_is_accepted_and_leaves_nothing_open(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);

        Assert.Equal(FragmentVerdict.Accept, tracker.Check(Fragment(codec, Start | End)));
        Assert.False(tracker.IsOpen);
    }

    [Fact]
    public void The_h264_fu_b_type_is_tracked_like_fu_a()
    {
        var tracker = new FragmentTracker(VideoCodec.H264, Cap);

        Assert.Equal(FragmentVerdict.Orphan, tracker.Check([0x7D, 0x05, 0, 0, 1]));
        Assert.Equal(FragmentVerdict.Accept, tracker.Check([0x7D, 0x85, 0, 0, 1]));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_fragment_too_short_to_have_its_header_is_an_orphan(VideoCodec codec)
    {
        var tracker = new FragmentTracker(codec, Cap);
        byte[] headerOnly = codec == VideoCodec.H264 ? [0x7C] : [0x62, 0x01];

        Assert.Equal(FragmentVerdict.Orphan, tracker.Check(headerOnly));
    }
}
