using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using static Bullseye.Tests.Unit.Ingest.SliceFixtures;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// A group of pictures leaves with one picture parameter set: the one its keyframe's first slice
/// names. A recording holds one set of each type per segment, so a frame whose slice names
/// another could not be decoded from it; that frame and the rest of its group are thrown away
/// and counted, and the next keyframe sets the chain up anew.
/// </summary>
public sealed class VideoAccessUnitBuilderGroupTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    /// <summary>The chain of number 0, and a second picture set, number 2, on the same sequence set.</summary>
    private static byte[][] TwoPictureSets(VideoCodec codec) => [.. Chain(codec, 0), Pps(codec, 2, 0)];

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, IEnumerable<byte[]>? described = null) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), Units(described ?? TwoPictureSets(codec)));

    private static bool Delivered(VideoAccessUnitBuilder builder, uint timestamp, params byte[][] nals) =>
        builder.Build(Units(nals), timestamp) is not null;

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_frame_that_names_another_picture_set_than_its_keyframe_is_thrown_away_with_the_rest_of_its_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        bool[] delivered =
        [
            Delivered(builder, 0, KeySlice(codec, 0)),
            Delivered(builder, 3600, DeltaSlice(codec, 0)),
            Delivered(builder, 7200, DeltaSlice(codec, 2)),
            Delivered(builder, 10_800, DeltaSlice(codec, 0)),
            Delivered(builder, 14_400, DeltaSlice(codec, 0)),
        ];

        // The frames after the one that names number 2 lean on it, and are not delivered either.
        Assert.Equal([true, true, false, false, false], delivered);
        Assert.Equal(3, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(new PictureSetMismatch(Established: 0, Named: 2), builder.LastMismatch);
        Assert.Equal(0, builder.UnresolvedKeyframes);
        Assert.Equal(0, builder.RefusedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_group_after_a_mixed_one_is_delivered_when_its_chain_is_consistent(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        Delivered(builder, 3600, DeltaSlice(codec, 2));
        Delivered(builder, 7200, DeltaSlice(codec, 0));

        BuiltAccessUnit? keyframe = builder.Build(Units([KeySlice(codec, 0)]), 90_000);
        BuiltAccessUnit? frame = builder.Build(Units([DeltaSlice(codec, 0)]), 93_600);

        Assert.Equal(AnnexB([.. Chain(codec, 0), KeySlice(codec, 0)]), keyframe!.Value.Unit.Data.ToArray());
        Assert.Equal(AnnexB([DeltaSlice(codec, 0)]), frame!.Value.Unit.Data.ToArray());
        Assert.Equal(2, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Every_slice_of_a_frame_is_asked_not_only_its_first(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        bool whole = Delivered(builder, 3600, DeltaSlice(codec, 0), DeltaSlice(codec, 0, first: false), DeltaSlice(codec, 0, first: false));
        bool mixed = Delivered(builder, 7200, DeltaSlice(codec, 0), DeltaSlice(codec, 0, first: false), DeltaSlice(codec, 2, first: false));

        Assert.True(whole);
        Assert.False(mixed);
        Assert.Equal(1, builder.OutOfChainFrames);
        Assert.Equal(new PictureSetMismatch(0, 2), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_whose_own_slices_name_different_picture_sets_is_thrown_away_with_its_group(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        bool[] delivered =
        [
            Delivered(builder, 0, KeySlice(codec, 0), KeySlice(codec, 2, first: false)),
            Delivered(builder, 3600, DeltaSlice(codec, 0)),
            Delivered(builder, 7200, DeltaSlice(codec, 2)),
            Delivered(builder, 90_000, KeySlice(codec, 0), KeySlice(codec, 0, first: false)),
            Delivered(builder, 93_600, DeltaSlice(codec, 0)),
        ];

        Assert.Equal([false, false, false, true, true], delivered);
        Assert.Equal(3, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(new PictureSetMismatch(0, 2), builder.LastMismatch);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_with_another_chain_than_the_one_before_is_an_ordinary_change_of_configuration(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        Delivered(builder, 3600, DeltaSlice(codec, 0));

        BuiltAccessUnit? keyframe = builder.Build(Units([KeySlice(codec, 2)]), 90_000);
        bool same = Delivered(builder, 93_600, DeltaSlice(codec, 2));
        bool old = Delivered(builder, 97_200, DeltaSlice(codec, 0));

        // The keyframe carries its own chain, so a recorder sees other parameter sets and starts a new segment.
        Assert.Equal(AnnexB([.. Chain(codec, 0)[..^1], Pps(codec, 2, 0), KeySlice(codec, 2)]), keyframe!.Value.Unit.Data.ToArray());
        Assert.True(same);
        Assert.False(old);
        Assert.Equal(new PictureSetMismatch(Established: 2, Named: 0), builder.LastMismatch);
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
    public void A_slice_that_names_a_number_no_picture_set_can_have_is_another_picture_set(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));

        bool delivered = Delivered(builder, 3600, DeltaSlice(codec, 300));

        Assert.False(delivered);
        Assert.Equal(new PictureSetMismatch(Established: 0, Named: null), builder.LastMismatch);
        Assert.Equal(1, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_slice_that_ends_before_it_names_its_picture_set_is_left_to_the_decoder(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        Delivered(builder, 0, KeySlice(codec, 0));
        int header = codec == VideoCodec.H264 ? 1 : 2;

        // It names nothing, so it does not name another set: a damaged frame, as after a lost packet.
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
        bool mixed = Delivered(builder, 7200, Slice(VideoCodec.H264, 2, 2), [0x63, 0x50, 0x11]);

        Assert.True(delivered);
        Assert.False(mixed);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Frames_before_the_first_keyframe_have_no_group_to_be_judged_by(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        Assert.True(Delivered(builder, 0, DeltaSlice(codec, 2)));
        Assert.True(Delivered(builder, 3600, DeltaSlice(codec, 0)));
        Assert.Equal(0, builder.OutOfChainFrames);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void What_is_thrown_away_does_not_move_the_timeline(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        MediaTime first = builder.Build(Units([KeySlice(codec, 0)]), 0)!.Value.Unit.Time;
        Delivered(builder, 3600, DeltaSlice(codec, 2));

        MediaTime next = builder.Build(Units([KeySlice(codec, 0)]), 90_000)!.Value.Unit.Time;

        Assert.Equal(90_000, next.Ticks - first.Ticks);
    }
}
