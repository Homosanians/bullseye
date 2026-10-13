using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// A keyframe leaves with the parameter sets it uses and no others: the picture set its
/// first slice names, the sequence set that one names and, for H.265, the video set that
/// one names. A consumer that takes "the" set of each type from a keyframe then gets the
/// right one, however many the stream has under other numbers.
/// </summary>
public sealed class VideoAccessUnitBuilderChainTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(Start);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    private static byte[] Rbsp(Action<BitWriter> write)
    {
        var writer = new BitWriter();
        write(writer);
        return writer.ToRbsp();
    }

    /// <summary>A video parameter set (H.265 only) with its number.</summary>
    private static byte[] Vps(int id) => [0x40, 0x01, (byte)((id << 4) | 0x0C), 0x01, (byte)(0xF0 + id)];

    /// <summary>A sequence parameter set with its number; for H.265 it names the video set <paramref name="parent"/>.</summary>
    private static byte[] Sps(VideoCodec codec, int id, int parent = 0) => codec == VideoCodec.H264
        ? [0x67, .. Rbsp(w =>
        {
            w.Put(0x64001F, 24);
            w.Ue(id);
            w.Put(0xA0 + id, 8);
        })]
        : [0x42, 0x01, (byte)((parent << 4) | 0x01), 0x01, 0x60, 0x00, 0x00, 0x03, 0x00, 0x90, 0x00, 0x00, 0x03, 0x00, 0x00, 0x03, 0x00, 0x5D, .. Rbsp(w =>
        {
            w.Ue(id);
            w.Put(0xA0 + id, 8);
        })];

    /// <summary>A picture parameter set with its number, naming the sequence set <paramref name="parent"/>.</summary>
    private static byte[] Pps(VideoCodec codec, int id, int parent)
    {
        byte[] body = Rbsp(w =>
        {
            w.Ue(id);
            w.Ue(parent);
            w.Put(0xC0 + id, 8);
        });
        return codec == VideoCodec.H264 ? [0x68, .. body] : [0x44, 0x01, .. body];
    }

    /// <summary>The first slice of a keyframe, naming the picture set <paramref name="pps"/>.</summary>
    private static byte[] Key(VideoCodec codec, int pps) => codec == VideoCodec.H264
        ? [0x65, .. Rbsp(w =>
        {
            w.Ue(0); // first_mb_in_slice
            w.Ue(7); // slice_type
            w.Ue(pps);
            w.Put(0x5A, 8);
        })]
        : [0x26, 0x01, .. Rbsp(w =>
        {
            w.Put(1, 1); // first_slice_segment_in_pic_flag
            w.Put(0, 1); // no_output_of_prior_pics_flag, there for types 16 to 23
            w.Ue(pps);
            w.Put(0x5A, 8);
        })];

    /// <summary>Two full chains: every set under number 0 names number 0, every set under number 1 names number 1.</summary>
    private static byte[][] Chain(VideoCodec codec, int id) => codec == VideoCodec.H264
        ? [Sps(codec, id), Pps(codec, id, id)]
        : [Vps(id), Sps(codec, id, id), Pps(codec, id, id)];

    /// <summary>Puts a 03 after two zero bytes wherever a byte of 3 or less follows, as an encoder does.</summary>
    private static byte[] WithEmulationPrevention(byte[] rbsp)
    {
        var bytes = new List<byte>();
        int zeros = 0;
        foreach (byte value in rbsp)
        {
            if (zeros >= 2 && value <= 3)
            {
                bytes.Add(0x03);
                zeros = 0;
            }

            bytes.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return [.. bytes];
    }

    private static byte[] AnnexB(IEnumerable<byte[]> nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    private static IReadOnlyList<ReadOnlyMemory<byte>> Units(IEnumerable<byte[]> nals) => [.. nals.Select(nal => (ReadOnlyMemory<byte>)nal)];

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, IEnumerable<byte[]>? described = null) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), Units(described ?? []));

    [Theory]
    [InlineData(VideoCodec.H264, 0)]
    [InlineData(VideoCodec.H264, 1)]
    [InlineData(VideoCodec.H265, 0)]
    [InlineData(VideoCodec.H265, 1)]
    public void A_bare_keyframe_gets_exactly_the_sets_its_first_slice_names(VideoCodec codec, int used)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        // The sets of number 0, then those of number 1, each in a unit of their own.
        Assert.Null(builder.Build(Units(Chain(codec, 0)), 1000));
        Assert.Null(builder.Build(Units(Chain(codec, 1)), 1000));
        BuiltAccessUnit? keyframe = builder.Build(Units([Key(codec, used)]), 4600);

        Assert.NotNull(keyframe);
        Assert.True(keyframe.Value.Unit.IsKeyframe);
        Assert.Equal(AnnexB([.. Chain(codec, used), Key(codec, used)]), keyframe.Value.Unit.Data.ToArray());
        Assert.Equal(0, builder.UnresolvedKeyframes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void The_sets_are_followed_by_the_numbers_they_name_not_by_their_own(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[][] sets = codec == VideoCodec.H264
            ? [Sps(codec, 0), Sps(codec, 3), Pps(codec, 0, 0), Pps(codec, 9, 3)]
            : [Vps(0), Vps(5), Sps(codec, 0, 0), Sps(codec, 3, 5), Pps(codec, 0, 0), Pps(codec, 9, 3)];
        byte[][] named = codec == VideoCodec.H264
            ? [Sps(codec, 3), Pps(codec, 9, 3)]
            : [Vps(5), Sps(codec, 3, 5), Pps(codec, 9, 3)];
        builder.Build(Units(sets), 1000);

        BuiltAccessUnit? keyframe = builder.Build(Units([Key(codec, 9)]), 4600);

        Assert.Equal(AnnexB([.. named, Key(codec, 9)]), keyframe!.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Sets_that_come_with_the_keyframe_are_remembered_and_only_the_named_ones_stay_in_it(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[] delimiter = codec == VideoCodec.H264 ? [0x09, 0xF0] : [0x46, 0x01, 0x50];
        byte[] message = codec == VideoCodec.H264 ? [0x06, 0x05, 0x01] : [0x4E, 0x01, 0x05];

        // Both chains in the frame, picture sets before sequence sets, the named ones twice.
        byte[][] frame = [delimiter, .. Chain(codec, 1).Reverse(), .. Chain(codec, 0), .. Chain(codec, 1), message, Key(codec, 1), Key(codec, 1)];
        BuiltAccessUnit? keyframe = builder.Build(Units(frame), 1000);
        BuiltAccessUnit? later = builder.Build(Units([Key(codec, 0)]), 4600);

        // Each named set once, in the order a decoder needs them, behind the delimiter.
        Assert.Equal(AnnexB([delimiter, .. Chain(codec, 1), message, Key(codec, 1), Key(codec, 1)]), keyframe!.Value.Unit.Data.ToArray());
        Assert.Equal(AnnexB([.. Chain(codec, 0), Key(codec, 0)]), later!.Value.Unit.Data.ToArray());
        Assert.Equal(2 * Chain(codec, 0).Length, builder.RememberedParameterSets);
    }

    [Theory]
    [InlineData(VideoCodec.H264, 8)]
    [InlineData(VideoCodec.H264, 7)]
    [InlineData(VideoCodec.H265, 34)]
    [InlineData(VideoCodec.H265, 33)]
    [InlineData(VideoCodec.H265, 32)]
    public void A_keyframe_that_names_a_set_nobody_sent_is_thrown_away_and_counted(VideoCodec codec, int missingType)
    {
        // Everything of number 0, and of number 1 everything but one type.
        IEnumerable<byte[]> known = Chain(codec, 0).Concat(Chain(codec, 1).Where(set => NalUnits.TypeOf(codec, set) != missingType));
        VideoAccessUnitBuilder builder = NewBuilder(codec, known);
        int remembered = builder.RememberedParameterSets;

        BuiltAccessUnit? keyframe = builder.Build(Units([Key(codec, 1)]), 1000);
        BuiltAccessUnit? whole = builder.Build(Units([Key(codec, 0)]), 4600);

        // No guessing: the sets of number 0 are not put in front of a keyframe that names number 1.
        Assert.Null(keyframe);
        Assert.Equal(1, builder.UnresolvedKeyframes);
        Assert.Equal(0, builder.RefusedAccessUnits);
        Assert.Equal(remembered, builder.RememberedParameterSets);
        Assert.Equal(AnnexB([.. Chain(codec, 0), Key(codec, 0)]), whole!.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_whose_slice_ends_before_it_names_its_set_is_thrown_away_and_counted(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec, Chain(codec, 0));
        int header = codec == VideoCodec.H264 ? 1 : 2;
        byte[] key = Key(codec, 0);
        byte[] manyZeros = [.. key[..header], 0x80, 0x00, 0x00, 0x00, 0x00];

        Assert.Null(builder.Build(Units([key[..header]]), 1000));
        Assert.Null(builder.Build(Units([manyZeros]), 4600));
        Assert.Equal(default, builder.LastUnresolved);
        Assert.StartsWith("its first slice names no picture parameter set", builder.LastUnresolved.ToString(), StringComparison.Ordinal);
        Assert.NotNull(builder.Build(Units([key]), 8200));
        Assert.Equal(2, builder.UnresolvedKeyframes);
    }

    [Theory]
    [InlineData(VideoCodec.H264, 8)]
    [InlineData(VideoCodec.H264, 7)]
    [InlineData(VideoCodec.H265, 34)]
    [InlineData(VideoCodec.H265, 33)]
    [InlineData(VideoCodec.H265, 32)]
    public void A_keyframe_that_names_a_set_nobody_sent_says_which_one_was_looked_for(VideoCodec codec, int missingType)
    {
        // Picture set 9 names sequence set 3, which for H.265 names video set 5. One of them is left out.
        byte[][] chain = codec == VideoCodec.H264
            ? [Sps(codec, 3), Pps(codec, 9, 3)]
            : [Vps(5), Sps(codec, 3, 5), Pps(codec, 9, 3)];
        VideoAccessUnitBuilder builder = NewBuilder(codec, [.. Chain(codec, 0), .. chain.Where(set => NalUnits.TypeOf(codec, set) != missingType)]);

        Assert.Null(builder.Build(Units([Key(codec, 9)]), 1000));

        UnresolvedChain expected = missingType switch
        {
            8 or 34 => new(9, null, null, CutOff: false),
            7 or 33 => new(9, 3, null, CutOff: false),
            _ => new(9, 3, 5, CutOff: false),
        };
        Assert.Equal(expected, builder.LastUnresolved);
        string words = builder.LastUnresolved.ToString();
        Assert.EndsWith("is not known", words, StringComparison.Ordinal);
        Assert.Contains("picture parameter set 9", words, StringComparison.Ordinal);
        Assert.Equal(missingType is not (8 or 34), words.Contains("sequence parameter set 3", StringComparison.Ordinal));
        Assert.Equal(missingType == 32, words.StartsWith("video parameter set 5", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_keyframe_whose_picture_set_ends_before_it_names_the_next_says_so(VideoCodec codec)
    {
        // The header of a picture set and the number 1, and nothing behind it.
        byte[] cutOff = codec == VideoCodec.H264 ? [0x68, 0x40] : [0x44, 0x01, 0x40];
        VideoAccessUnitBuilder builder = NewBuilder(codec, [.. Chain(codec, 0), cutOff]);

        Assert.Null(builder.Build(Units([Key(codec, 1)]), 1000));

        Assert.Equal(new UnresolvedChain(1, null, null, CutOff: true), builder.LastUnresolved);
        Assert.Equal("picture parameter set 1 ends before it names the set it is built on", builder.LastUnresolved.ToString());
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_frame_that_is_no_keyframe_is_not_asked_for_its_sets(VideoCodec codec)
    {
        VideoAccessUnitBuilder builder = NewBuilder(codec);
        byte[] slice = codec == VideoCodec.H264 ? [0x41, 0x9A, 0x01] : [0x02, 0x01, 0xD0];

        BuiltAccessUnit? frame = builder.Build(Units([slice]), 1000);

        Assert.Equal(AnnexB([slice]), frame!.Value.Unit.Data.ToArray());
        Assert.Equal(0, builder.UnresolvedKeyframes);
    }

    [Fact]
    public void The_picture_set_is_read_behind_emulation_prevention_bytes_in_the_slice_header()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, [.. Chain(VideoCodec.H264, 0), .. Chain(VideoCodec.H264, 1)]);

        // No real first slice has such a byte before the number of its picture set: it begins with a
        // one bit. This slice claims to begin at macroblock 16,777,215, which is coded as 24 zero bits,
        // a one and 24 more zero bits, so that an encoder has to put a 03 in. What is read must be
        // what a decoder would read.
        byte[] slice = [0x65, .. WithEmulationPrevention(Rbsp(w =>
        {
            w.Ue(16_777_215);
            w.Ue(7);
            w.Ue(1);
            w.Put(0x5A, 8);
        }))];
        Assert.Contains((byte)0x03, slice);

        BuiltAccessUnit? keyframe = builder.Build(Units([slice]), 1000);

        Assert.Equal(AnnexB([.. Chain(VideoCodec.H264, 1), slice]), keyframe!.Value.Unit.Data.ToArray());
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Sets_with_emulation_prevention_bytes_are_followed_and_come_out_byte_for_byte(VideoCodec codec)
    {
        // The H.265 sequence set has them in its profile, before its own number. A picture set
        // cannot have one before the numbers it begins with, so there it follows them.
        byte[] pps = [.. Pps(codec, 1, 1), 0x00, 0x00, 0x03, 0x01, 0x00, 0x00, 0x03, 0x00, 0x80];
        byte[][] chain = [.. Chain(codec, 1)[..^1], pps];
        VideoAccessUnitBuilder builder = NewBuilder(codec, [.. Chain(codec, 0), .. chain]);

        BuiltAccessUnit? keyframe = builder.Build(Units([Key(codec, 1)]), 1000);

        Assert.Equal(AnnexB([.. chain, Key(codec, 1)]), keyframe!.Value.Unit.Data.ToArray());
        if (codec == VideoCodec.H265)
        {
            Assert.Contains((byte)0x03, Sps(codec, 1, 1)[..16]);
        }
    }

    [Fact]
    public void The_mp4_writer_takes_keyframes_of_a_stream_that_has_two_sequence_sets()
    {
        // Real sequence sets, so the writer can read the picture size from them: number 0 is in use,
        // number 1 was sent once and is remembered beside it.
        byte[] sps0 = H264SpsBuilder.Build(widthMbs: 80, heightMapUnits: 45);
        byte[] sps1 = H264SpsBuilder.Build(widthMbs: 40, heightMapUnits: 30, spsId: 1);
        byte[] pps0 = Pps(VideoCodec.H264, 0, 0);
        byte[] pps1 = Pps(VideoCodec.H264, 1, 1);
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        AccessUnit first = builder.Build(Units([sps0, pps0, Key(VideoCodec.H264, 0)]), 0)!.Value.Unit;
        Assert.Null(builder.Build(Units([sps1, pps1]), 3600));
        AccessUnit bare = builder.Build(Units([Key(VideoCodec.H264, 0)]), 90_000)!.Value.Unit;
        AccessUnit withAll = builder.Build(Units([sps0, sps1, pps0, pps1, Key(VideoCodec.H264, 0)]), 180_000)!.Value.Unit;

        // The writer refuses any parameter set that is not the one of its init segment, and the
        // recorder then drops the whole group. Neither later keyframe may carry sequence set 1.
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, first.Data));
        Assert.False(writer.WriteFragment([first], bare.Time).IsEmpty);
        Assert.False(writer.WriteFragment([bare], withAll.Time).IsEmpty);
        Assert.False(writer.WriteFragment([withAll]).IsEmpty);
        Assert.Equal(AnnexB([sps0, pps0, Key(VideoCodec.H264, 0)]), bare.Data.ToArray());
    }
}
