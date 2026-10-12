using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>The number a parameter set carries, read from where each codec puts it.</summary>
public sealed class ParameterSetIdsTests
{
    /// <summary>An unsigned Exp-Golomb number as whole bytes, the rest of the last byte zero.</summary>
    internal static byte[] Ue(int value)
    {
        long coded = value + 1L;
        int length = (2 * (int)Math.Log2(coded)) + 1;
        byte[] bytes = new byte[(length + 7) / 8];
        for (int i = 0; i < length; i++)
        {
            if (((coded >> (length - 1 - i)) & 1) != 0)
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return bytes;
    }

    /// <summary>A parameter set of the codec with the given number and nothing of use behind it.</summary>
    internal static byte[] Set(VideoCodec codec, int type, int id, int more = 0)
    {
        byte[] filler = [.. Enumerable.Repeat((byte)0x11, more)];
        if (codec == VideoCodec.H264)
        {
            return type == 7 ? [0x67, 0x64, 0x00, 0x1F, .. Ue(id), .. filler] : [0x68, .. Ue(id), .. filler];
        }

        return type switch
        {
            32 => [0x40, 0x01, (byte)(id << 4), .. filler],
            33 => [0x42, 0x01, 0x01, .. Enumerable.Repeat((byte)0x11, 12), .. Ue(id), .. filler],
            _ => [0x44, 0x01, .. Ue(id), .. filler],
        };
    }

    [Theory]
    [InlineData(VideoCodec.H264, 7, 32)]
    [InlineData(VideoCodec.H264, 8, 256)]
    [InlineData(VideoCodec.H265, 32, 16)]
    [InlineData(VideoCodec.H265, 33, 16)]
    [InlineData(VideoCodec.H265, 34, 64)]
    public void Every_number_of_a_type_is_read_and_the_one_past_the_last_is_refused(VideoCodec codec, int type, int count)
    {
        Assert.Equal(count, ParameterSetIds.Count(codec, type));
        for (int id = 0; id < count; id++)
        {
            Assert.True(ParameterSetIds.TryRead(codec, Set(codec, type, id, more: 3), out int read));
            Assert.Equal(id, read);
        }

        // Four bits cannot say 16, so the H.265 video parameter set has no number past its last.
        if (type != 32)
        {
            Assert.False(ParameterSetIds.TryRead(codec, Set(codec, type, count), out _));
            Assert.False(ParameterSetIds.TryRead(codec, Set(codec, type, 70_000), out _));
        }
    }

    [Fact]
    public void Units_that_are_no_parameter_sets_have_no_number()
    {
        Assert.Equal(0, ParameterSetIds.Count(VideoCodec.H264, 5));
        Assert.Equal(0, ParameterSetIds.Count(VideoCodec.H265, 39));
        Assert.False(ParameterSetIds.TryRead(VideoCodec.H264, [0x65, 0x88], out _));
        Assert.False(ParameterSetIds.TryRead(VideoCodec.H265, [0x26, 0x01, 0xAF], out _));
        Assert.False(ParameterSetIds.TryRead(VideoCodec.H264, [], out _));
        Assert.False(ParameterSetIds.TryRead(VideoCodec.H265, [0x42], out _));
    }

    [Fact]
    public void The_number_is_read_behind_emulation_prevention_bytes()
    {
        // Profile, flags and level all zero: the 03 after two zero bytes is not part of the set.
        Assert.True(ParameterSetIds.TryRead(VideoCodec.H264, [0x67, 0x00, 0x00, 0x03, 0x00, .. Ue(5)], out int id));
        Assert.Equal(5, id);
    }

    [Fact]
    public void The_h265_sequence_set_number_is_read_behind_the_profiles_of_its_sub_layers()
    {
        // Two sub-layers below the top one. The first has a profile and a level, the second only a level.
        byte[] set =
        [
            0x42, 0x01, 0x05, // video parameter set 0, sps_max_sub_layers_minus1 = 2, nesting
            .. Enumerable.Repeat((byte)0x11, 12), // the general profile and level
            0b1101_0000, 0x00, // present flags 11 and 01, then 2 bits for each of the six layers there are not
            .. Enumerable.Repeat((byte)0x11, 12), // profile and level of the first
            0x11, // level of the second
            .. Ue(9),
        ];

        Assert.True(ParameterSetIds.TryRead(VideoCodec.H265, set, out int id));
        Assert.Equal(9, id);
    }

    [Theory]
    [InlineData(VideoCodec.H264, 7)]
    [InlineData(VideoCodec.H264, 8)]
    [InlineData(VideoCodec.H265, 32)]
    [InlineData(VideoCodec.H265, 33)]
    [InlineData(VideoCodec.H265, 34)]
    public void A_set_cut_off_before_the_end_of_its_number_has_no_number_wherever_it_is_cut(VideoCodec codec, int type)
    {
        // Number 0 is the single bit 1, so a set cut inside a longer number must not read as a shorter one.
        foreach (int number in new[] { 0, 7 })
        {
            byte[] whole = Set(codec, type, number);
            int header = codec == VideoCodec.H264 ? 1 : 2;
            int numberAt = whole.Length - (type == 32 ? 1 : Ue(number).Length);

            for (int length = header; length <= numberAt; length++)
            {
                Assert.Equal(ParameterSetRead.CutOff, ParameterSetIds.Read(codec, whole.AsSpan(0, length), out _));
                Assert.False(ParameterSetIds.TryRead(codec, whole.AsSpan(0, length), out _));
            }

            Assert.Equal(ParameterSetRead.Found, ParameterSetIds.Read(codec, whole, out int id));
            Assert.Equal(number, id);
        }
    }

    [Fact]
    public void A_number_out_of_range_is_told_apart_from_a_set_that_is_cut_off()
    {
        Assert.Equal(ParameterSetRead.NoSuchNumber, ParameterSetIds.Read(VideoCodec.H264, Set(VideoCodec.H264, 7, 32), out _));
        Assert.Equal(ParameterSetRead.NoSuchNumber, ParameterSetIds.Read(VideoCodec.H265, Set(VideoCodec.H265, 34, 64), out _));
        Assert.Equal(ParameterSetRead.CutOff, ParameterSetIds.Read(VideoCodec.H264, [0x67, 0x64, 0x00, 0x1F], out _));
        Assert.Equal(ParameterSetRead.CutOff, ParameterSetIds.Read(VideoCodec.H264, [0x68], out _));
        Assert.Equal(ParameterSetRead.CutOff, ParameterSetIds.Read(VideoCodec.H264, [0x68, 0x00], out _));
        Assert.Equal(ParameterSetRead.NotAParameterSet, ParameterSetIds.Read(VideoCodec.H264, [0x65, 0x88], out _));
    }

    [Fact]
    public void Made_up_sets_never_throw_and_never_give_a_number_out_of_range()
    {
        var random = new Random(20261013);
        byte[] buffer = new byte[300];
        foreach ((VideoCodec codec, byte first, int type) in new[]
        {
            (VideoCodec.H264, (byte)0x67, 7), (VideoCodec.H264, (byte)0x68, 8),
            (VideoCodec.H265, (byte)0x40, 32), (VideoCodec.H265, (byte)0x42, 33), (VideoCodec.H265, (byte)0x44, 34),
        })
        {
            for (int i = 0; i < 20_000; i++)
            {
                Span<byte> set = buffer.AsSpan(0, random.Next(1, 300));
                random.NextBytes(set);
                set[0] = first;
                if (random.Next(3) == 0)
                {
                    set[1..Math.Min(set.Length, random.Next(2, 40))].Clear();
                }

                if (ParameterSetIds.TryRead(codec, set, out int id))
                {
                    Assert.InRange(id, 0, ParameterSetIds.Count(codec, type) - 1);
                }
            }
        }
    }
}
