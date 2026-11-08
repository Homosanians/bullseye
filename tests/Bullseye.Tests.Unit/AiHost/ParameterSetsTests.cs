using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Host.Tier2;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>A recorded read's parameter sets give the decoder the main stream's size. The SPS bytes are SpsTests' real ones.</summary>
public class ParameterSetsTests
{
    private static readonly byte[] High360 = Convert.FromHexString("6764001facb201405ff2e022000003000200000300641e306490");

    private static readonly byte[] Main650 = Convert.FromHexString(
        "42010101600000030090000003000003003fa005220171c926592a4932bc05a02000000300200000030321");

    [Fact]
    public void An_h264_sps_with_a_four_byte_start_code_and_a_pps_after_it_gives_the_size()
    {
        byte[] sets = [0, 0, 0, 1, .. High360, 0, 0, 1, 0x68, 0xEB, 0xE3, 0xCB];

        StreamFormat format = ParameterSets.Format(StreamFormat.H264, sets);

        Assert.Equal((640, 360), (format.Width, format.Height));
        Assert.Equal(2, format.AnnexBParameterSets.Count);
        Assert.Equal(4 + High360.Length, format.AnnexBParameterSets[0].Length);
    }

    [Fact]
    public void An_h265_sps_gives_the_size_and_sets_without_one_are_refused()
    {
        StreamFormat format = ParameterSets.Format(StreamFormat.H265, (byte[])[0, 0, 0, 1, .. Main650]);
        Assert.Equal((650, 362), (format.Width, format.Height));

        Assert.Throws<InvalidDataException>(() => ParameterSets.Format(StreamFormat.H264, (byte[])[0, 0, 1, 0x68, 0xEB]));
    }
}
