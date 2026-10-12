using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The builder remembers parameter sets and puts them in front of keyframes, so what it
/// remembers is bounded: by count per type and by size. What passes the bound is refused
/// before any of it is copied.
/// </summary>
public sealed class VideoAccessUnitBuilderBoundsTests
{
    private const int PerType = VideoAccessUnitBuilder.MaxParameterSetsPerType;
    private const int SetBytes = VideoAccessUnitBuilder.MaxParameterSetBytes;

    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    /// <summary>The parameter sets a camera of this codec describes, one of each type.</summary>
    private static byte[][] Described(VideoCodec codec) =>
        codec == VideoCodec.H264
            ? [[0x67, 0x42, 0x00, 0x0A], [0x68, 0xCE, 0x01]]
            : [[0x40, 0x01, 0xAA], [0x42, 0x01, 0xBB], [0x44, 0x01, 0xCC]];

    /// <summary>A sequence parameter set: its header and <paramref name="more"/> bytes.</summary>
    private static byte[] Sps(VideoCodec codec, int more = 0) =>
        codec == VideoCodec.H264 ? [0x67, .. new byte[more]] : [0x42, 0x01, .. new byte[more]];

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? [0x65, 0x88, 0x84] : [0x26, 0x01, 0xAF];

    private static byte[] AnnexB(IEnumerable<byte[]> nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    private static IReadOnlyList<ReadOnlyMemory<byte>> Units(IEnumerable<byte[]> nals) => [.. nals.Select(nal => (ReadOnlyMemory<byte>)nal)];

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, IEnumerable<byte[]> described) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), Units(described));

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_flood_of_the_smallest_parameter_sets_is_refused_and_nothing_of_it_is_remembered(VideoCodec codec)
    {
        byte[][] described = Described(codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec, described);
        int rememberedBefore = builder.RememberedParameterSetBytes;

        // One byte each for H.264, two for H.265: a million of them, with a keyframe behind and alone.
        byte[] smallest = Sps(codec);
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
    [MemberData(nameof(BothCodecs))]
    public void As_many_parameter_sets_of_a_type_as_the_bound_pass_and_one_more_does_not(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        byte[][] most = [.. Enumerable.Range(0, PerType).Select(i => Sps(codec, i + 1))];

        BuiltAccessUnit? passes = builder.Build(Units([.. most, Key(codec)]), 1000);
        int remembered = builder.RememberedParameterSetBytes;
        BuiltAccessUnit? refused = builder.Build(Units([.. most, Sps(codec), Key(codec)]), 4600);

        Assert.NotNull(passes);
        Assert.Null(refused);
        Assert.Equal(1, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSetBytes);
        Assert.Equal(PerType + Described(codec).Length - 1, builder.RememberedParameterSets);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_parameter_set_of_the_largest_size_passes_and_one_byte_more_does_not(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int header = Sps(codec).Length;

        BuiltAccessUnit? passes = builder.Build(Units([Sps(codec, SetBytes - header), Key(codec)]), 1000);
        int remembered = builder.RememberedParameterSetBytes;
        BuiltAccessUnit? refused = builder.Build(Units([Sps(codec, SetBytes - header + 1), Key(codec)]), 4600);

        Assert.NotNull(passes);
        Assert.Null(refused);
        Assert.Equal(1, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSetBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void What_is_remembered_never_passes_the_bound_however_many_access_units_bring_sets(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Described(codec));
        int types = Described(codec).Length;
        var random = new Random(20261012);

        for (uint i = 0; i < 2000; i++)
        {
            byte[][] sets = [.. Enumerable.Range(0, random.Next(1, 40)).Select(_ => Sps(codec, random.Next(0, 6000)))];
            builder.Build(Units(random.Next(2) == 0 ? sets : [.. sets, Key(codec)]), 1000 + (i * 3600));

            Assert.InRange(builder.RememberedParameterSets, 1, types * PerType);
            Assert.InRange(builder.RememberedParameterSetBytes, 1, types * PerType * SetBytes);
        }

        Assert.InRange(builder.RefusedAccessUnits, 500, 2000);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Described_parameter_sets_past_the_bound_are_left_out(VideoCodec codec)
    {
        byte[][] described = Described(codec);
        byte[] tooLarge = Sps(codec, SetBytes);
        VideoAccessUnitBuilder builder = NewBuilder(
            codec,
            [tooLarge, .. Enumerable.Range(0, 1000).Select(i => Sps(codec, 1 + (i % 7))), .. described]);

        // Of a thousand and one sets of one type the first sixteen that fit are kept; the other types are untouched.
        Assert.Equal(PerType + described.Length - 1, builder.RememberedParameterSets);
        Assert.InRange(builder.RememberedParameterSetBytes, 1, (PerType * 10) + described.Sum(set => set.Length));
        Assert.Equal(0, builder.RefusedAccessUnits);
    }
}
