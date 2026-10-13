using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using static Bullseye.Tests.Unit.Ingest.SliceFixtures;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// A group of pictures leaves with the sets of its keyframe: one sequence parameter set and
/// every picture parameter set known on it at that moment. A stream may use several, one for I
/// slices and another for the rest, and all of its frames are delivered. Only a slice that
/// names a picture set outside those costs its frame and the rest of its group; the next
/// keyframe sets the configuration up anew.
/// </summary>
public sealed class VideoAccessUnitBuilderGroupTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    /// <summary>
    /// What the camera described: the chain of number 0 with a second picture set, number 1, on the
    /// same sequence set; and sequence set 1 (on video set 0) with picture set 7 on it.
    /// </summary>
    private static byte[][] Described(VideoCodec codec) => [.. Chain(codec, 0), Pps(codec, 1, 0), Sps(codec, 1, 0), Pps(codec, 7, 1)];

    /// <summary>The sets a keyframe on sequence set 0 leaves with, when nothing else was sent.</summary>
    private static byte[][] SetsOfSequenceSet0(VideoCodec codec) => [.. Chain(codec, 0), Pps(codec, 1, 0)];

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, IEnumerable<byte[]>? described = null) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), Units(described ?? Described(codec)));

    private static bool Delivered(VideoAccessUnitBuilder builder, uint timestamp, params byte[][] nals) =>
        builder.Build(Units(nals), timestamp) is not null;

    private static byte[] Data(VideoAccessUnitBuilder builder, uint timestamp, params byte[][] nals) =>
        builder.Build(Units(nals), timestamp)!.Value.Unit.Data.ToArray();

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_stream_with_one_picture_set_for_keyframes_and_another_for_the_rest_is_delivered_whole(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        bool[] delivered =
        [
            Delivered(builder, 0, KeySlice(codec, 0)),
            Delivered(builder, 3600, DeltaSlice(codec, 1)),
            Delivered(builder, 7200, DeltaSlice(codec, 1), DeltaSlice(codec, 1, first: false)),
            Delivered(builder, 90_000, KeySlice(codec, 0), KeySlice(codec, 0, first: false)),
            Delivered(builder, 93_600, DeltaSlice(codec, 1)),
            Delivered(builder, 97_200, DeltaSlice(codec, 0)),
        ];

        Assert.All(delivered, Assert.True);
        Assert.Equal(0, builder.OutOfChainFrames);
        Assert.Equal(0, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_leaves_with_every_picture_set_on_its_sequence_set_ordered_by_number_and_no_other(VideoCodec codec)
    {
        // Picture sets 3, 0 and 1 on sequence set 0, in that order; picture set 7 on sequence set 1.
        byte[][] described = [.. Chain(codec, 0)[..^1], Pps(codec, 3, 0), Pps(codec, 0, 0), Pps(codec, 1, 0), Sps(codec, 1, 0), Pps(codec, 7, 1)];
        VideoAccessUnitBuilder builder = NewBuilder(codec, described);

        byte[] keyframe = Data(builder, 0, KeySlice(codec, 3));
        byte[] other = Data(builder, 90_000, KeySlice(codec, 7));

        Assert.Equal(AnnexB([.. Chain(codec, 0)[..^1], Pps(codec, 0, 0), Pps(codec, 1, 0), Pps(codec, 3, 0), KeySlice(codec, 3)]), keyframe);
        byte[][] onSequenceSet1 = codec == VideoCodec.H264 ? [Sps(codec, 1), Pps(codec, 7, 1)] : [Vps(0), Sps(codec, 1, 0), Pps(codec, 7, 1)];
        Assert.Equal(AnnexB([.. onSequenceSet1, KeySlice(codec, 7)]), other);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_frame_that_names_a_picture_set_nobody_sent_is_thrown_away_with_the_rest_of_its_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        bool[] delivered =
        [
            Delivered(builder, 0, KeySlice(codec, 0)),
            Delivered(builder, 3600, DeltaSlice(codec, 1)),
            Delivered(builder, 7200, DeltaSlice(codec, 5)),
            Delivered(builder, 10_800, DeltaSlice(codec, 1)),
            Delivered(builder, 14_400, DeltaSlice(codec, 0)),
        ];

        // The frames after the one that names number 5 lean on it, and are not delivered either.
        Assert.Equal([true, true, false, false, false], delivered);
        Assert.Equal(3, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(new PictureSetMismatch(Named: 5, SequenceSet: 0, Configured: [0, 1]), builder.LastMismatch);
        Assert.Equal(0, builder.UnresolvedKeyframes);
        Assert.Equal(0, builder.RefusedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_frame_that_names_a_picture_set_on_another_sequence_set_is_thrown_away_with_the_rest_of_its_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        // Picture set 7 is known, but it is on sequence set 1: the group's consumer does not hold it.
        bool delivered = Delivered(builder, 3600, DeltaSlice(codec, 7));

        Assert.False(delivered);
        Assert.Equal(new PictureSetMismatch(7, 0, [0, 1]), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_group_after_one_that_was_given_up_is_delivered(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        Delivered(builder, 3600, DeltaSlice(codec, 5));
        Delivered(builder, 7200, DeltaSlice(codec, 1));

        byte[] keyframe = Data(builder, 90_000, KeySlice(codec, 0));
        byte[] frame = Data(builder, 93_600, DeltaSlice(codec, 1));

        Assert.Equal(AnnexB([.. SetsOfSequenceSet0(codec), KeySlice(codec, 0)]), keyframe);
        Assert.Equal(AnnexB([DeltaSlice(codec, 1)]), frame);
        Assert.Equal(2, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_picture_set_that_comes_in_the_stream_after_the_keyframe_costs_at_most_the_rest_of_that_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[] third = Pps(codec, 2, 0);
        Delivered(builder, 0, KeySlice(codec, 0));

        // It comes in a frame whose slice names a set of the group: that frame is whole, and leaves
        // without the new set, which the group's consumer would not know what to do with.
        byte[] carrier = Data(builder, 3600, third, DeltaSlice(codec, 1));
        bool before = Delivered(builder, 7200, DeltaSlice(codec, 1));
        bool naming = Delivered(builder, 10_800, DeltaSlice(codec, 2));
        bool after = Delivered(builder, 14_400, DeltaSlice(codec, 1));

        Assert.Equal(AnnexB([DeltaSlice(codec, 1)]), carrier);
        Assert.Equal([true, false, false], [before, naming, after]);
        Assert.Equal(new PictureSetMismatch(2, 0, [0, 1]), builder.LastMismatch);

        // The next keyframe takes the new set in, and a frame that names it is delivered.
        byte[] keyframe = Data(builder, 90_000, KeySlice(codec, 0));
        Assert.Equal(AnnexB([.. SetsOfSequenceSet0(codec), third, KeySlice(codec, 0)]), keyframe);
        Assert.True(Delivered(builder, 93_600, DeltaSlice(codec, 2)));
        Assert.Equal(2, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_picture_set_of_the_group_that_comes_again_unchanged_is_a_harmless_repeat(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        byte[] carrier = Data(builder, 3600, Pps(codec, 1, 0), DeltaSlice(codec, 1));
        Assert.Null(builder.Build(Units([Pps(codec, 0, 0)]), 3600));
        bool after = Delivered(builder, 7200, DeltaSlice(codec, 0), DeltaSlice(codec, 1, first: false));

        Assert.Equal(AnnexB([Pps(codec, 1, 0), DeltaSlice(codec, 1)]), carrier);
        Assert.True(after);
        Assert.Equal(0, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_picture_set_of_the_group_sent_again_with_other_content_is_no_longer_one_of_the_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[] changed = Pps(codec, 1, 0, tail: 0x3C);
        Delivered(builder, 0, KeySlice(codec, 0));

        // The frame that brings it names picture set 0, which is as it was: it is delivered, without the changed set.
        byte[] carrier = Data(builder, 3600, changed, DeltaSlice(codec, 0));
        bool unchanged = Delivered(builder, 7200, DeltaSlice(codec, 0));
        bool naming = Delivered(builder, 10_800, DeltaSlice(codec, 1));

        Assert.Equal(AnnexB([DeltaSlice(codec, 0)]), carrier);
        Assert.True(unchanged);
        Assert.False(naming);
        Assert.Equal(new PictureSetMismatch(1, 0, [0, 1]), builder.LastMismatch);

        // At the next keyframe it is a change of configuration: the keyframe carries the new content.
        byte[] keyframe = Data(builder, 90_000, KeySlice(codec, 0));
        Assert.Equal(AnnexB([.. Chain(codec, 0), changed, KeySlice(codec, 0)]), keyframe);
        Assert.True(Delivered(builder, 93_600, DeltaSlice(codec, 1)));
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_sequence_set_sent_again_with_other_content_takes_every_picture_set_of_the_group_with_it(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[] changed = [.. Sps(codec, 0), 0x3C];
        Delivered(builder, 0, KeySlice(codec, 0));

        Assert.Null(builder.Build(Units([changed]), 3600));
        bool delivered = Delivered(builder, 3600, DeltaSlice(codec, 0));

        Assert.False(delivered);
        Assert.Equal(1, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Every_slice_of_a_frame_is_asked_not_only_its_first(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        bool whole = Delivered(builder, 3600, DeltaSlice(codec, 0), DeltaSlice(codec, 1, first: false), DeltaSlice(codec, 0, first: false));
        bool mixed = Delivered(builder, 7200, DeltaSlice(codec, 0), DeltaSlice(codec, 1, first: false), DeltaSlice(codec, 5, first: false));

        Assert.True(whole);
        Assert.False(mixed);
        Assert.Equal(1, builder.OutOfChainFrames);
        Assert.Equal(new PictureSetMismatch(5, 0, [0, 1]), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_with_a_slice_that_names_a_picture_set_outside_its_own_sets_is_thrown_away_with_its_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        bool[] delivered =
        [
            Delivered(builder, 90_000, KeySlice(codec, 0), KeySlice(codec, 7, first: false)),
            Delivered(builder, 93_600, DeltaSlice(codec, 0)),
            Delivered(builder, 97_200, DeltaSlice(codec, 1)),
            Delivered(builder, 180_000, KeySlice(codec, 0), KeySlice(codec, 1, first: false)),
            Delivered(builder, 183_600, DeltaSlice(codec, 0)),
        ];

        Assert.Equal([false, false, false, true, true], delivered);
        Assert.Equal(3, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(new PictureSetMismatch(7, 0, [0, 1]), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_frames_after_a_first_keyframe_thrown_away_for_its_picture_sets_are_still_frames_before_a_keyframe(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        // No group was delivered yet, so there is none to give up: the keyframe is counted, and
        // the frames behind it pass to whoever waits for the first keyframe and counts them.
        Assert.False(Delivered(builder, 0, KeySlice(codec, 0), KeySlice(codec, 7, first: false)));
        Assert.True(Delivered(builder, 3600, DeltaSlice(codec, 0)));
        Assert.Equal(1, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_on_another_sequence_set_than_the_one_before_is_an_ordinary_change_of_configuration(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        Delivered(builder, 3600, DeltaSlice(codec, 1));

        bool keyframe = Delivered(builder, 90_000, KeySlice(codec, 7));
        bool same = Delivered(builder, 93_600, DeltaSlice(codec, 7));
        bool old = Delivered(builder, 97_200, DeltaSlice(codec, 0));

        // The keyframe carries its own sets, so a recorder sees other parameter sets and starts a new segment.
        Assert.True(keyframe);
        Assert.True(same);
        Assert.False(old);
        Assert.Equal(new PictureSetMismatch(Named: 0, SequenceSet: 1, Configured: [7]), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_frames_after_a_keyframe_that_was_not_delivered_are_not_judged_by_the_group_before_it(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        // Picture set 5 was never sent. The frames behind that keyframe lean on it, whatever they name.
        bool[] delivered =
        [
            Delivered(builder, 90_000, KeySlice(codec, 5)),
            Delivered(builder, 93_600, DeltaSlice(codec, 0)),
            Delivered(builder, 97_200, DeltaSlice(codec, 5)),
            Delivered(builder, 180_000, KeySlice(codec, 0)),
        ];

        Assert.Equal([false, false, false, true], delivered);
        Assert.Equal(1, builder.UnresolvedKeyframes);
        Assert.Equal(2, builder.OutOfChainFrames);
        Assert.Equal(0, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_frames_after_an_unresolved_keyframe_that_no_keyframe_came_before_are_still_frames_before_a_keyframe(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        // No group was delivered yet, so there is none to give up: whoever waits for the first
        // keyframe counts these frames, and warns when it never comes.
        Assert.False(Delivered(builder, 0, KeySlice(codec, 5)));
        Assert.True(Delivered(builder, 3600, DeltaSlice(codec, 0)));
        Assert.Equal(0, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_slice_that_names_a_number_no_picture_set_can_have_names_a_set_outside_the_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        bool delivered = Delivered(builder, 3600, DeltaSlice(codec, 300));

        Assert.False(delivered);
        Assert.Equal(new PictureSetMismatch(Named: null, SequenceSet: 0, Configured: [0, 1]), builder.LastMismatch);
        Assert.Equal(1, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_slice_that_ends_before_it_names_its_picture_set_is_left_to_the_decoder(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        int header = codec == VideoCodec.H264 ? 1 : 2;

        // It names nothing, so it names no set outside the group: a damaged frame, as after a lost packet.
        bool delivered = Delivered(builder, 3600, DeltaSlice(codec, 0), DeltaSlice(codec, 0)[..header]);

        Assert.True(delivered);
        Assert.Equal(0, builder.OutOfChainFrames);
    }

    [Fact]
    public void The_h264_data_partitions_that_carry_no_slice_header_are_not_asked()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);
        Delivered(builder, 0, KeySlice(VideoCodec.H264, 0));

        // Partition A (type 2) has the header; B (3) and C (4) begin with the number of their slice.
        bool delivered = Delivered(builder, 3600, Slice(VideoCodec.H264, 2, 0), [0x63, 0x50, 0x11], [0x64, 0x50, 0x11]);
        bool outside = Delivered(builder, 7200, Slice(VideoCodec.H264, 2, 5), [0x63, 0x50, 0x11]);

        Assert.True(delivered);
        Assert.False(outside);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Frames_before_the_first_keyframe_have_no_group_to_be_judged_by(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        Assert.True(Delivered(builder, 0, DeltaSlice(codec, 5)));
        Assert.Equal(AnnexB([Pps(codec, 2, 0), DeltaSlice(codec, 0)]), Data(builder, 3600, Pps(codec, 2, 0), DeltaSlice(codec, 0)));
        Assert.Equal(0, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void What_is_thrown_away_does_not_move_the_timeline(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        MediaTime first = builder.Build(Units([KeySlice(codec, 0)]), 0)!.Value.Unit.Time;
        Delivered(builder, 3600, DeltaSlice(codec, 5));

        MediaTime next = builder.Build(Units([KeySlice(codec, 0)]), 90_000)!.Value.Unit.Time;

        Assert.Equal(90_000, next.Ticks - first.Ticks);
    }

    [Fact]
    public void An_h264_group_leaves_with_at_most_255_picture_sets_its_keyframes_own_among_them()
    {
        // H.264 has 256 numbers, and an avcC record names at most 255 sets. All 256 on one sequence set.
        byte[][] all = [.. Enumerable.Range(0, 256).Select(id => Pps(VideoCodec.H264, id, 0))];
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, [Sps(VideoCodec.H264, 0), .. all]);

        // The keyframe names the highest: it stays, with the 254 lowest. Number 254 is left out.
        byte[] keyframe = Data(builder, 0, KeySlice(VideoCodec.H264, 255));
        bool lowest = Delivered(builder, 3600, DeltaSlice(VideoCodec.H264, 0));
        bool kept = Delivered(builder, 7200, DeltaSlice(VideoCodec.H264, 253));
        bool leftOut = Delivered(builder, 10_800, DeltaSlice(VideoCodec.H264, 254));

        Assert.Equal(AnnexB([Sps(VideoCodec.H264, 0), .. all[..254], all[255], KeySlice(VideoCodec.H264, 255)]), keyframe);
        Assert.Equal([true, true, false], [lowest, kept, leftOut]);
        Assert.Equal(254, builder.LastMismatch.Named);
        Assert.Equal(255, builder.LastMismatch.Configured.Count);

        // A keyframe that names a low number leaves with the 255 lowest.
        byte[] next = Data(builder, 90_000, KeySlice(VideoCodec.H264, 3));
        Assert.Equal(AnnexB([Sps(VideoCodec.H264, 0), .. all[..255], KeySlice(VideoCodec.H264, 3)]), next);
    }

    [Fact]
    public void An_h265_group_leaves_with_all_64_picture_sets()
    {
        byte[][] all = [.. Enumerable.Range(0, 64).Select(id => Pps(VideoCodec.H265, id, 0))];
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, [Vps(0), Sps(VideoCodec.H265, 0), .. all]);

        byte[] keyframe = Data(builder, 0, KeySlice(VideoCodec.H265, 63));

        Assert.Equal(AnnexB([Vps(0), Sps(VideoCodec.H265, 0), .. all, KeySlice(VideoCodec.H265, 63)]), keyframe);
    }
}
