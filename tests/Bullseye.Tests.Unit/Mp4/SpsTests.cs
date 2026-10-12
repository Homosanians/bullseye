using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// The SPS bytes are real: made with ffmpeg (libx264, libx265) from testsrc2. The expected sizes
/// are what ffprobe reports for the same streams, and the expected codec strings are what ffmpeg's
/// DASH muxer writes into the manifest for them.
/// </summary>
public class SpsTests
{
    // ffmpeg -f lavfi -i testsrc2=size=640x360 -c:v libx264 -profile:v high -level 3.1 -bf 0
    // ffprobe: High, level 31, 640x360 (360 is not a multiple of 16, so the SPS crops 8 rows).
    private static readonly byte[] High360 = Convert.FromHexString("6764001facb201405ff2e022000003000200000300641e306490");

    // Same with -x264-params cqm=jvt: the SPS carries scaling lists. ffprobe: High, level 13, 320x240.
    private static readonly byte[] ScalingLists = Convert.FromHexString("6764000dacb20283f60220000003002000000641e28549");

    // -profile:v baseline -level 3.0: no chroma fields in the SPS. ffprobe: Constrained Baseline, level 30, 320x240.
    private static readonly byte[] Baseline = Convert.FromHexString("6742c01ed90141fb011000000300100000030320f162e480");

    // -c:v libx265 at 650x362. ffprobe: Main, level 63, 650x362 (the SPS crops 6 columns and 6 rows).
    private static readonly byte[] Main650 = Convert.FromHexString(
        "42010101600000030090000003000003003fa005220171c926592a4932bc05a02000000300200000030321");

    [Fact]
    public void Reads_the_size_and_codec_string_of_a_real_h264_sps()
    {
        H264Sps sps = H264Sps.Parse(High360);

        Assert.Equal((640, 360), (sps.Width, sps.Height));
        Assert.Equal("avc1.64001F", sps.CodecString);
        Assert.Equal((100, 8, 8, 1), (sps.ProfileIdc, sps.BitDepthLuma, sps.BitDepthChroma, sps.ChromaFormatIdc));
    }

    [Fact]
    public void Skips_scaling_lists_in_an_h264_sps()
    {
        H264Sps sps = H264Sps.Parse(ScalingLists);

        Assert.Equal((320, 240), (sps.Width, sps.Height));
        Assert.Equal("avc1.64000D", sps.CodecString);
    }

    [Fact]
    public void Reads_an_h264_baseline_sps_that_has_no_chroma_fields()
    {
        H264Sps sps = H264Sps.Parse(Baseline);

        Assert.Equal((320, 240), (sps.Width, sps.Height));
        Assert.Equal("avc1.42C01E", sps.CodecString);
    }

    [Fact]
    public void Rejects_an_h264_sps_that_is_cut_short()
    {
        Assert.Throws<InvalidDataException>(() => H264Sps.Parse(High360.AsSpan(0, 8)));
    }

    [Fact]
    public void Reads_the_size_and_codec_string_of_a_real_h265_sps()
    {
        H265Sps sps = H265Sps.Parse(Main650);

        Assert.Equal((650, 362), (sps.Width, sps.Height));
        Assert.Equal("hvc1.1.6.L63.90", sps.CodecString);
        Assert.Equal((1, 8, 8, 1), (sps.MaxSubLayers, sps.BitDepthLuma, sps.BitDepthChroma, sps.ChromaFormatIdc));
    }

    [Fact]
    public void Skips_sub_layer_profile_fields_in_an_h265_sps()
    {
        H265Sps sps = H265Sps.Parse(H265SpsBuilder.Build(maxSubLayersMinus1: 2, width: 1920, height: 1080));

        Assert.Equal(3, sps.MaxSubLayers);
        Assert.Equal((1920, 1080), (sps.Width, sps.Height));
        Assert.Equal("hvc1.1.6.L93.B0", sps.CodecString);
    }

    [Fact]
    public void Reads_the_h265_level_that_follows_emulation_prevention_bytes()
    {
        // The real SPS has 00 00 03 inside profile_tier_level; a parser that does not unescape reads a wrong level.
        Assert.True(Main650.AsSpan().IndexOf<byte>([0, 0, 3]) is >= 0 and < 20);
        Assert.Equal(63, H265Sps.Parse(Main650).LevelIdc);
    }

    [Fact]
    public void Rejects_an_h265_sps_that_is_cut_short()
    {
        Assert.Throws<InvalidDataException>(() => H265Sps.Parse(Main650.AsSpan(0, 20)));
    }

    [Fact]
    public void Accepts_the_largest_h264_picture_size()
    {
        H264Sps sps = H264Sps.Parse(H264SpsBuilder.Build(widthMbs: 1024, heightMapUnits: 1024));

        Assert.Equal((16384, 16384), (sps.Width, sps.Height));
    }

    [Theory]
    [InlineData(1025, 45)]
    [InlineData(100_000_000, 45)]
    [InlineData(80, 1025)]
    public void Rejects_an_h264_sps_with_a_picture_larger_than_the_limit(long widthMbs, long heightMapUnits)
    {
        Assert.Throws<InvalidDataException>(() => H264Sps.Parse(H264SpsBuilder.Build(widthMbs, heightMapUnits)));
    }

    [Fact]
    public void Rejects_an_h264_sps_whose_crop_leaves_no_picture()
    {
        // 80 macroblocks = 1280 columns; 640 crop units of 2 columns remove all of them.
        Assert.Throws<InvalidDataException>(() => H264Sps.Parse(H264SpsBuilder.Build(80, 45, cropRightUnits: 640)));
    }

    [Fact]
    public void Rejects_an_h264_sps_whose_crop_makes_the_width_negative()
    {
        Assert.Throws<InvalidDataException>(() => H264Sps.Parse(H264SpsBuilder.Build(80, 45, cropRightUnits: 1_000_000_000)));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(1, 7)]
    public void Rejects_an_h264_sps_with_chroma_format_or_bit_depth_out_of_range(int chroma, int depthMinus8)
    {
        Assert.Throws<InvalidDataException>(() => H264Sps.Parse(H264SpsBuilder.Build(80, 45, chroma: chroma, bitDepthMinus8: depthMinus8)));
    }

    [Fact]
    public void Accepts_the_largest_h264_bit_depth()
    {
        Assert.Equal(14, H264Sps.Parse(H264SpsBuilder.Build(80, 45, bitDepthMinus8: 6)).BitDepthLuma);
    }

    [Theory]
    [InlineData(0, 1080)]
    [InlineData(1920, 0)]
    [InlineData(16385, 1080)]
    [InlineData(1920, 16385)]
    [InlineData(2_000_000_000, 1080)]
    public void Rejects_an_h265_sps_with_a_picture_size_outside_the_limit(int width, int height)
    {
        Assert.Throws<InvalidDataException>(() => H265Sps.Parse(H265SpsBuilder.Build(0, width, height)));
    }

    [Fact]
    public void Accepts_the_largest_h265_picture_size()
    {
        H265Sps sps = H265Sps.Parse(H265SpsBuilder.Build(0, 16384, 16384));

        Assert.Equal((16384, 16384), (sps.Width, sps.Height));
    }

    [Fact]
    public void Rejects_an_h265_sps_whose_crop_leaves_no_picture()
    {
        Assert.Throws<InvalidDataException>(() => H265Sps.Parse(H265SpsBuilder.Build(0, 1920, 1080, cropUnitsRight: 960)));
    }

    [Fact]
    public void Rejects_an_h265_sps_whose_crop_makes_the_width_negative()
    {
        Assert.Throws<InvalidDataException>(() => H265Sps.Parse(H265SpsBuilder.Build(0, 1920, 1080, cropUnitsRight: 1_000_000_000)));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(1, 7)]
    public void Rejects_an_h265_sps_with_chroma_format_or_bit_depth_out_of_range(int chroma, int depthMinus8)
    {
        Assert.Throws<InvalidDataException>(() => H265Sps.Parse(H265SpsBuilder.Build(0, 1920, 1080, chroma: chroma, bitDepthMinus8: depthMinus8)));
    }
}
