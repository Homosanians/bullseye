using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class NalUnitsTests
{
    private static byte[][] Split(params byte[] annexB) => [.. NalUnits.Split(annexB).Select(nal => nal.ToArray())];

    [Fact]
    public void Splits_units_separated_by_three_byte_start_codes()
    {
        byte[][] nals = Split(0, 0, 1, 0x67, 1, 2, 0, 0, 1, 0x68, 3);

        Assert.Equal([[0x67, 1, 2], [0x68, 3]], nals);
    }

    [Fact]
    public void Splits_units_separated_by_four_byte_start_codes()
    {
        byte[][] nals = Split(0, 0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x68, 3);

        Assert.Equal([[0x67, 1, 2], [0x68, 3]], nals);
    }

    [Fact]
    public void Splits_units_with_mixed_start_codes()
    {
        byte[][] nals = Split(0, 0, 0, 1, 0x65, 9, 0, 0, 1, 0x41, 8);

        Assert.Equal([[0x65, 9], [0x41, 8]], nals);
    }

    [Fact]
    public void Drops_trailing_zero_bytes_of_a_unit()
    {
        byte[][] nals = Split(0, 0, 1, 0x67, 1, 0, 0, 0, 0, 0, 1, 0x68, 3, 0, 0);

        Assert.Equal([[0x67, 1], [0x68, 3]], nals);
    }

    [Fact]
    public void Keeps_zero_bytes_inside_a_unit()
    {
        byte[][] nals = Split(0, 0, 1, 0x65, 0, 5, 0, 0, 3, 1);

        Assert.Equal([[0x65, 0, 5, 0, 0, 3, 1]], nals);
    }

    [Fact]
    public void Ignores_bytes_before_the_first_start_code()
    {
        Assert.Equal([[0x65, 1]], Split(7, 7, 0, 0, 1, 0x65, 1));
    }

    [Fact]
    public void Finds_nothing_in_data_without_a_start_code()
    {
        Assert.Empty(Split(0, 0, 0, 5, 0x65, 1));
    }

    [Fact]
    public void Removes_emulation_prevention_bytes()
    {
        byte[] raw = NalUnits.RemoveEmulationPrevention([0x67, 0, 0, 3, 0, 0, 3, 1, 0, 0, 3]);

        Assert.Equal([0x67, 0, 0, 0, 0, 1, 0, 0], raw);
    }

    [Theory]
    [InlineData(new byte[] { 0x65, 0, 0, 0, 0x80 })]
    [InlineData(new byte[] { 0x65, 0x80, 0, 0, 1, 0x80 })]
    [InlineData(new byte[] { 0x65, 0x80, 0, 0, 2 })]
    [InlineData(new byte[] { 0, 0, 1 })]
    [InlineData(new byte[] { 0x65, 0, 0, 3, 0, 0, 3, 0, 0, 0 })]
    [InlineData(new byte[] { 0x65, 0, 0, 0xFF, 0, 0, 0, 0xFF })]
    public void A_unit_that_holds_00_00_and_a_byte_of_0_1_or_2_emulates_a_start_code(byte[] nal)
    {
        Assert.True(NalUnits.HasStartCodeEmulation(nal));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0 })]
    [InlineData(new byte[] { 0, 0 })]
    [InlineData(new byte[] { 0x65, 0x80, 0, 0 })]
    [InlineData(new byte[] { 0x65, 0, 0, 3 })]
    [InlineData(new byte[] { 0x65, 0, 0, 3, 0, 0, 3, 1, 0, 0, 3, 2, 0, 0, 3, 3 })]
    [InlineData(new byte[] { 0x65, 0, 0, 3, 0xFF })]
    [InlineData(new byte[] { 0x65, 0, 0, 4, 0, 1, 0, 2, 0, 0xFF, 0, 0 })]
    public void A_unit_with_emulation_prevention_bytes_or_scattered_zeros_emulates_none(byte[] nal)
    {
        Assert.False(NalUnits.HasStartCodeEmulation(nal));
    }

    [Theory]
    [InlineData(0x67, 7)]
    [InlineData(0x68, 8)]
    [InlineData(0x65, 5)]
    [InlineData(0x41, 1)]
    public void Reads_the_h264_nal_type_from_the_first_byte(byte header, int type)
    {
        Assert.Equal(type, NalUnits.TypeOf(VideoCodec.H264, [header, 0]));
    }

    [Theory]
    [InlineData(0x40, 32)]
    [InlineData(0x42, 33)]
    [InlineData(0x44, 34)]
    [InlineData(0x26, 19)]
    [InlineData(0x02, 1)]
    public void Reads_the_h265_nal_type_from_the_first_two_bytes(byte header, int type)
    {
        Assert.Equal(type, NalUnits.TypeOf(VideoCodec.H265, [header, 1]));
    }

    [Theory]
    [InlineData(VideoCodec.H264, 7, true)]
    [InlineData(VideoCodec.H264, 8, true)]
    [InlineData(VideoCodec.H264, 5, false)]
    [InlineData(VideoCodec.H264, 32, false)]
    [InlineData(VideoCodec.H265, 32, true)]
    [InlineData(VideoCodec.H265, 33, true)]
    [InlineData(VideoCodec.H265, 34, true)]
    [InlineData(VideoCodec.H265, 7, false)]
    public void Classifies_parameter_sets_per_codec(VideoCodec codec, int type, bool expected)
    {
        Assert.Equal(expected, NalUnits.IsParameterSet(codec, type));
    }

    [Theory]
    [InlineData(VideoCodec.H264, 5, true)]
    [InlineData(VideoCodec.H264, 1, false)]
    [InlineData(VideoCodec.H265, 16, true)]
    [InlineData(VideoCodec.H265, 19, true)]
    [InlineData(VideoCodec.H265, 21, true)]
    [InlineData(VideoCodec.H265, 22, false)]
    [InlineData(VideoCodec.H265, 1, false)]
    public void Classifies_keyframe_units_per_codec(VideoCodec codec, int type, bool expected)
    {
        Assert.Equal(expected, NalUnits.IsKeyframeNal(codec, type));
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void Rejects_an_empty_unit_when_reading_the_type(VideoCodec codec)
    {
        Assert.Throws<ArgumentException>(() => NalUnits.TypeOf(codec, []));
    }

    [Fact]
    public void Rejects_a_one_byte_h265_unit_when_reading_the_type()
    {
        Assert.Throws<ArgumentException>(() => NalUnits.TypeOf(VideoCodec.H265, [0x40]));
    }
}
