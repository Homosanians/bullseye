namespace Bullseye.Tests.Unit.Mp4;

/// <summary>Builds a small H.265 SPS (Main profile, level 93, no cropping) so sub-layer syntax can be tested.</summary>
internal static class H265SpsBuilder
{
    public static byte[] Build(int maxSubLayersMinus1, int width, int height)
    {
        var bits = new List<bool>();
        void Put(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) == 1);
            }
        }

        void Ue(int value)
        {
            int length = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(value + 1));
            Put(0, length - 1);
            Put(value + 1, length);
        }

        Put(0, 4); // sps_video_parameter_set_id
        Put(maxSubLayersMinus1, 3);
        Put(1, 1); // sps_temporal_id_nesting_flag
        Put(1, 8); // profile space 0, tier 0, profile 1
        Put(0x60000000, 32); // compatibility flags 1 and 2 (Main, Main 10)
        Put(0xB0, 8); // progressive, non-packed, frame only: the first constraint byte
        Put(0, 40);
        Put(93, 8); // general_level_idc
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            Put(1, 1); // sub_layer_profile_present_flag
            Put(1, 1); // sub_layer_level_present_flag
        }

        if (maxSubLayersMinus1 > 0)
        {
            for (int i = maxSubLayersMinus1; i < 8; i++)
            {
                Put(0, 2); // reserved_zero_2bits
            }
        }

        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            Put(0x1234, 16); // 88 bits of sub-layer profile, filler values
            Put(0, 72);
            Put(90, 8); // sub_layer_level_idc
        }

        Ue(0); // sps_seq_parameter_set_id
        Ue(1); // chroma_format_idc
        Ue(width);
        Ue(height);
        Put(0, 1); // conformance_window_flag
        Ue(0); // bit_depth_luma_minus8
        Ue(0); // bit_depth_chroma_minus8
        Put(1, 1); // stop bit

        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        byte[] rbsp = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                rbsp[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return [0x42, 0x01, .. rbsp];
    }
}
