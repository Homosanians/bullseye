using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The builder remembers parameter sets and puts them in front of keyframes, so what it
/// remembers is bounded: one set for each number a type can have, each of a bounded size.
/// What passes a bound is refused before any of it is copied.
/// </summary>
public sealed class VideoAccessUnitBuilderBoundsTests
{
    private const int SetBytes = VideoAccessUnitBuilder.MaxParameterSetBytes;

    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    public static TheoryData<VideoCodec, int> EveryParameterSetType => new()
    {
        { VideoCodec.H264, 7 }, { VideoCodec.H264, 8 }, { VideoCodec.H265, 32 }, { VideoCodec.H265, 33 }, { VideoCodec.H265, 34 },
    };

    /// <summary>
    /// A parameter set with the given number. A picture parameter set also names sequence set 0,
    /// and an H.265 sequence set video set 0, so that the keyframes here find their sets.
    /// </summary>
    private static byte[] Set(VideoCodec codec, int type, int id, int more = 0)
    {
        if (ParameterSetIds.Count(codec, type) is not (256 or 64))
        {
            return ParameterSetIdsTests.Set(codec, type, id, more);
        }

        var bits = new BitWriter();
        bits.Ue(id);
        bits.Ue(0);
        byte[] header = codec == VideoCodec.H264 ? [0x68] : [0x44, 0x01];
        return [.. header, .. bits.ToRbsp(), .. Enumerable.Repeat((byte)0x11, more)];
    }

    private static int[] Types(VideoCodec codec) => codec == VideoCodec.H264 ? [7, 8] : [32, 33, 34];

    /// <summary>The numbers all types of the codec have together: the most sets that can be remembered.</summary>
    private static int Numbers(VideoCodec codec) => Types(codec).Sum(type => ParameterSetIds.Count(codec, type));

    /// <summary>The parameter sets a camera of this codec describes, one of each type, each number 0.</summary>
    private static byte[][] Described(VideoCodec codec) => [.. Types(codec).Select(type => Set(codec, type, 0, more: 2))];

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? [0x65, 0x88, 0x84] : [0x26, 0x01, 0xAF];

    private static byte[] AnnexB(IEnumerable<byte[]> nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    private static IReadOnlyList<ReadOnlyMemory<byte>> Units(IEnumerable<byte[]> nals) => [.. nals.Select(nal => (ReadOnlyMemory<byte>)nal)];

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, IEnumerable<byte[]> described) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), Units(described));

    [Theory]
    [InlineData(VideoCodec.H264, (32 + 256) * 4096)]
    [InlineData(VideoCodec.H265, (16 + 16 + 64) * 4096)]
    public void The_most_bytes_remembered_are_one_set_of_the_largest_size_for_every_number(VideoCodec codec, int bytes)
    {
        Assert.Equal(4096, SetBytes);
        Assert.Equal(bytes, VideoAccessUnitBuilder.MaxRememberedParameterSetBytes(codec));
        Assert.Equal(bytes, Numbers(codec) * SetBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_flood_of_the_smallest_parameter_sets_is_refused_and_nothing_of_it_is_remembered(VideoCodec codec)
    {
        byte[][] described = Described(codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec, described);
        int rememberedBefore = builder.RememberedParameterSetBytes;

        // One byte each for H.264, two for H.265: a million of them, with a keyframe behind and alone.
        byte[] smallest = codec == VideoCodec.H264 ? [0x67] : [0x42, 0x01];
        BuiltAccessUnit? withPicture = builder.Build(Units(Enumerable.Repeat(smallest, 1_000_000).Append(Key(codec))), 1000);
        BuiltAccessUnit? alone = builder.Build(Units(Enumerable.Repeat(smallest, 1_000_000)), 4600);

        Assert.Null(withPicture);
        Assert.Null(alone);
        Assert.Equal(2, builder.RefusedAccessUnits);
        Assert.Equal(described.Sum(set => set.Length), rememberedBefore);
        Assert.Equal(rememberedBefore, builder.RememberedParameterSetBytes);
        Assert.Equal(described.Length, builder.RememberedParameterSets);

        // The next keyframe costs what a keyframe costs: the sets the camera described, and itself.
        BuiltAccessUnit? next = builder.Build(Units([Key(codec)]), 8200);
        Assert.NotNull(next);
        Assert.Equal(AnnexB([.. described, Key(codec)]), next.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(EveryParameterSetType))]
    public void A_frame_may_carry_a_set_for_every_number_of_a_type_and_not_one_more(VideoCodec codec, int type)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int count = ParameterSetIds.Count(codec, type);
        byte[][] all = [.. Enumerable.Range(0, count).Select(id => Set(codec, type, id, more: 4))];

        // 256 picture parameter sets in one H.264 frame are within the standard, and so they pass.
        BuiltAccessUnit? passes = builder.Build(Units([.. all, Key(codec)]), 1000);
        int remembered = builder.RememberedParameterSetBytes;
        BuiltAccessUnit? refused = builder.Build(Units([.. all, all[0], Key(codec)]), 4600);

        Assert.NotNull(passes);
        Assert.Null(refused);
        Assert.Equal(1, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSetBytes);
        Assert.Equal(count + Types(codec).Length - 1, builder.RememberedParameterSets);
    }

    [Theory]
    [MemberData(nameof(EveryParameterSetType))]
    public void A_set_that_comes_again_under_its_number_takes_the_place_of_the_one_before(VideoCodec codec, int type)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int others = Described(codec).Sum(set => set.Length) - Described(codec)[Array.IndexOf(Types(codec), type)].Length;
        byte[] last = [];

        for (uint i = 0; i < 500; i++)
        {
            last = Set(codec, type, 0, more: 1 + ((int)i % 40));
            builder.Build(Units(i % 2 == 0 ? [last] : [last, Key(codec)]), 1000 + (i * 3600));

            Assert.Equal(Types(codec).Length, builder.RememberedParameterSets);
            Assert.Equal(others + last.Length, builder.RememberedParameterSetBytes);
        }

        BuiltAccessUnit? keyframe = builder.Build(Units([Key(codec)]), 9_000_000);
        byte[][] expected = [.. Described(codec)];
        expected[Array.IndexOf(Types(codec), type)] = last;
        Assert.Equal(AnnexB([.. expected, Key(codec)]), keyframe!.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(EveryParameterSetType))]
    public void A_parameter_set_of_the_largest_size_passes_and_one_byte_more_does_not(VideoCodec codec, int type)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int smallest = Set(codec, type, 1).Length;

        BuiltAccessUnit? passes = builder.Build(Units([Set(codec, type, 1, SetBytes - smallest), Key(codec)]), 1000);
        int remembered = builder.RememberedParameterSetBytes;
        BuiltAccessUnit? refused = builder.Build(Units([Set(codec, type, 1, SetBytes - smallest + 1), Key(codec)]), 4600);

        Assert.NotNull(passes);
        Assert.Null(refused);
        Assert.Equal(1, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSetBytes);
    }

    [Theory]
    [InlineData(VideoCodec.H264, 7)]
    [InlineData(VideoCodec.H264, 8)]
    [InlineData(VideoCodec.H265, 33)]
    [InlineData(VideoCodec.H265, 34)]
    public void A_frame_with_a_set_whose_number_does_not_exist_is_refused(VideoCodec codec, int type)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int remembered = builder.RememberedParameterSetBytes;

        BuiltAccessUnit? refused = builder.Build(Units([Set(codec, type, ParameterSetIds.Count(codec, type)), Key(codec)]), 1000);

        Assert.Null(refused);
        Assert.Equal(1, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSetBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void What_is_remembered_never_passes_the_bound_however_many_access_units_bring_sets(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int[] types = Types(codec);
        var random = new Random(20261012);
        int largestFrame = 0;

        for (uint i = 0; i < 3000; i++)
        {
            // Numbers from all over the range and a little past it, sizes up to a little past the bound.
            byte[][] sets =
            [
                .. Enumerable.Range(0, random.Next(1, 60)).Select(_ =>
                {
                    int type = types[random.Next(types.Length)];
                    int size = random.Next(8) == 0 ? random.Next(SetBytes - 40, SetBytes + 4) : random.Next(0, 60);
                    return Set(codec, type, random.Next(ParameterSetIds.Count(codec, type) + (random.Next(40) == 0 ? 2 : 0)), size);
                }),
            ];
            BuiltAccessUnit? built = builder.Build(Units(random.Next(2) == 0 ? sets : [.. sets, Key(codec)]), 1000 + (i * 3600));
            largestFrame = Math.Max(largestFrame, built?.Unit.Data.Length ?? 0);

            Assert.InRange(builder.RememberedParameterSets, 1, Numbers(codec));
            Assert.InRange(builder.RememberedParameterSetBytes, 1, VideoAccessUnitBuilder.MaxRememberedParameterSetBytes(codec));
        }

        // Most numbers have been seen by now, some with large sets, and frames were refused for both reasons.
        Assert.InRange(builder.RememberedParameterSets, Numbers(codec) / 2, Numbers(codec));
        Assert.InRange(builder.RefusedAccessUnits, 100, 2900);
        Assert.InRange(largestFrame, 1, VideoAccessUnitBuilder.MaxRememberedParameterSetBytes(codec) + (4 * Numbers(codec)) + (60 * (SetBytes + 4)) + 100);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Described_parameter_sets_past_the_bounds_are_left_out(VideoCodec codec)
    {
        byte[][] described = Described(codec);
        int type = Types(codec)[^1];
        int count = ParameterSetIds.Count(codec, type);
        VideoAccessUnitBuilder builder = NewBuilder(
            codec,
            [
                Set(codec, type, 1, SetBytes),
                Set(codec, type, count),
                .. Enumerable.Range(0, 5000).Select(i => Set(codec, type, i % 3, more: 1 + (i % 7))),
                .. described,
            ]);

        // Five thousand sets under three numbers are three sets; the one too large and the one whose
        // number does not exist are not among them. Number 0 is the described one, which came last.
        Assert.Equal(described.Length + 2, builder.RememberedParameterSets);
        Assert.InRange(builder.RememberedParameterSetBytes, 1, described.Sum(set => set.Length) + (2 * 12));
        Assert.Equal(0, builder.RefusedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(EveryParameterSetType))]
    public void A_set_cut_off_before_its_number_is_not_remembered_and_the_frame_is_still_delivered(VideoCodec codec, int type)
    {
        byte[][] described = Described(codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec, described);
        int header = codec == VideoCodec.H264 ? 1 : 2;
        byte[] cutOff = Set(codec, type, 0)[..header];

        BuiltAccessUnit? frame = builder.Build(Units([cutOff, Key(codec)]), 1000);
        BuiltAccessUnit? next = builder.Build(Units([Key(codec)]), 4600);

        // The good set under number 0 is still there for the keyframe that follows.
        Assert.NotNull(frame);
        Assert.Equal(0, builder.RefusedAccessUnits);
        Assert.Equal(described.Length, builder.RememberedParameterSets);
        Assert.Equal(described.Sum(set => set.Length), builder.RememberedParameterSetBytes);
        Assert.Equal(AnnexB([.. described, Key(codec)]), next!.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_described_set_cut_off_before_its_number_is_left_out(VideoCodec codec)
    {
        int header = codec == VideoCodec.H264 ? 1 : 2;
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec).Select(set => set[..header]));

        Assert.Equal(0, builder.RememberedParameterSets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_described_parameter_set_that_holds_a_start_code_is_left_out(byte third)
    {
        // The camera's description is not read by the depacketizer, which refuses such units; what
        // it says would otherwise be copied in front of every keyframe and be cut apart there.
        byte[] sps = [0x67, 0x42, 0x00, 0x0A, 0xF8];
        byte[] pps = [0x68, 0xCE, 0x01, 0x00, 0x00, third, 0x80];
        var builder = new VideoAccessUnitBuilder(
            VideoCodec.H264,
            new StreamTimeline(new UnifiedClock(new ManualTimeProvider(DateTimeOffset.UnixEpoch))),
            [sps, pps]);

        Assert.Equal(1, builder.RememberedParameterSets);
        Assert.Null(builder.Build([new byte[] { 0x65, 0x88, 0x84, 0x00 }], 1000));
        Assert.Equal(1, builder.UnresolvedKeyframes);
    }

    [Fact]
    public void Zero_bytes_at_the_end_of_a_described_parameter_set_are_padding_and_are_cut_off()
    {
        byte[] sps = [0x67, 0x42, 0x00, 0x0A, 0xF8];
        byte[] pps = [0x68, 0xCE, 0x01];
        var builder = new VideoAccessUnitBuilder(
            VideoCodec.H264,
            new StreamTimeline(new UnifiedClock(new ManualTimeProvider(DateTimeOffset.UnixEpoch))),
            [(byte[])[.. sps, 0, 0, 0, 0], (byte[])[0, 0, 0, 1, .. pps, 0]]);
        byte[] slice = [0x65, 0x88, 0x84, 0x21];

        BuiltAccessUnit? keyframe = builder.Build([slice], 1000);

        Assert.Equal(sps.Length + pps.Length, builder.RememberedParameterSetBytes);
        Assert.Equal((byte[])[0, 0, 0, 1, .. sps, 0, 0, 0, 1, .. pps, 0, 0, 0, 1, .. slice], keyframe!.Value.Unit.Data.ToArray());
    }
}
