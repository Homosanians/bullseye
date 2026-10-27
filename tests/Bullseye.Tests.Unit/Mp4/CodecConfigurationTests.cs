using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.TestStreams;

namespace Bullseye.Tests.Unit.Mp4;

public class CodecConfigurationTests
{
    [Fact]
    public void Builds_an_h264_configuration_from_a_keyframe()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Keyframe264());

        Assert.Equal((640, 360), (configuration.Width, configuration.Height));
        Assert.Equal("avc1.64001F", configuration.CodecString);
    }

    [Fact]
    public void Writes_the_avcC_record_with_the_sps_the_pps_and_the_high_profile_extension()
    {
        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H264, Keyframe264()).ConfigurationRecord.ToArray();

        byte[] expected =
        [
            1, 0x64, 0x00, 0x1F, 0xFF, 0xE1, 0, (byte)Sps264.Length, .. Sps264,
            1, 0, (byte)Pps264.Length, .. Pps264,
            0xFD, 0xF8, 0xF8, 0,
        ];
        Assert.Equal(expected, record);
    }

    [Fact]
    public void Writes_an_avcC_record_without_the_extension_for_baseline()
    {
        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H264, AnnexB(OtherSps264, OtherPps264, Slice264(true))).ConfigurationRecord.ToArray();

        byte[] expected = [1, 0x42, 0xC0, 0x1E, 0xFF, 0xE1, 0, (byte)OtherSps264.Length, .. OtherSps264, 1, 0, (byte)OtherPps264.Length, .. OtherPps264];
        Assert.Equal(expected, record);
    }

    [Fact]
    public void The_parameter_sets_come_as_annex_b_units_vps_and_sps_first_then_the_picture_sets()
    {
        IReadOnlyList<ReadOnlyMemory<byte>> h264 = CodecConfiguration.FromAnnexB(VideoCodec.H264, Keyframe264()).AnnexBParameterSets;
        IReadOnlyList<ReadOnlyMemory<byte>> h265 = CodecConfiguration.FromAnnexB(VideoCodec.H265, Keyframe265()).AnnexBParameterSets;

        Assert.Equal([AnnexB(Sps264), AnnexB(Pps264)], h264.Select(set => set.ToArray()));
        Assert.Equal([AnnexB(Vps265), AnnexB(Sps265), AnnexB(Pps265)], h265.Select(set => set.ToArray()));
    }

    [Fact]
    public void Builds_an_h265_configuration_from_a_keyframe()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H265, Keyframe265());

        Assert.Equal((650, 362), (configuration.Width, configuration.Height));
        Assert.Equal("hvc1.1.6.L63.90", configuration.CodecString);
    }

    [Fact]
    public void Writes_the_hvcC_record_with_vps_sps_and_pps_arrays()
    {
        byte[] record = CodecConfiguration.FromAnnexB(VideoCodec.H265, Keyframe265()).ConfigurationRecord.ToArray();

        // version, profile byte, compatibility flags (as stored: bit 1 and 2 -> 0x60000000), constraint flags, level
        Assert.Equal([1, 0x01, 0x60, 0, 0, 0, 0x90, 0, 0, 0, 0, 0, 63], record[..13]);
        // chroma 4:2:0, 8-bit depths, frame rate 0, one temporal layer with id nesting, 4-byte lengths
        Assert.Equal([0xF0, 0, 0xFC, 0xFD, 0xF8, 0xF8, 0, 0, 0x0F], record[13..22]);
        byte[] arrays =
        [
            0xA0, 0, 1, 0, (byte)Vps265.Length, .. Vps265,
            0xA1, 0, 1, 0, (byte)Sps265.Length, .. Sps265,
            0xA2, 0, 1, 0, (byte)Pps265.Length, .. Pps265,
        ];
        Assert.Equal([3, .. arrays], record[22..]);
    }

    [Fact]
    public void Requires_a_pps_next_to_the_sps()
    {
        Assert.Throws<ArgumentException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H264, AnnexB(Sps264, Slice264(true))));
    }

    [Fact]
    public void Requires_a_vps_for_h265()
    {
        Assert.Throws<ArgumentException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H265, AnnexB(Sps265, Pps265, Slice265(true))));
    }

    [Fact]
    public void Recognises_its_own_parameter_sets_and_not_others()
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Keyframe264());

        Assert.True(configuration.HoldsParameterSet(7, Sps264));
        Assert.True(configuration.HoldsParameterSet(8, Pps264));
        Assert.False(configuration.HoldsParameterSet(7, OtherSps264));
        Assert.False(configuration.HoldsParameterSet(8, OtherPps264));
    }

    [Fact]
    public void Rejects_a_parameter_set_too_long_for_the_record()
    {
        byte[] hugePps = [0x68, .. Enumerable.Repeat((byte)0xAB, 65_535)];

        Assert.Throws<InvalidDataException>(() => CodecConfiguration.FromAnnexB(VideoCodec.H264, AnnexB(Sps264, hugePps, Slice264(true))));
    }

    [Fact]
    public void Accepts_a_parameter_set_of_exactly_65535_bytes()
    {
        byte[] bigPps = [0x68, .. Enumerable.Repeat((byte)0xAB, 65_534)];

        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, AnnexB(Sps264, bigPps, Slice264(true)));

        Assert.True(configuration.ConfigurationRecord.Length > 65_535);
    }

    [Fact]
    public void Writes_the_avcC_extension_for_the_high_4_4_4_predictive_profile()
    {
        Assert.True(new H264Sps(244, 0, 40, 3, 8, 8, 1280, 720).HasChromaExtension);
    }
}
