namespace Bullseye.Tests.Unit.Mp4;

/// <summary>Builds a small H.265 SPS (Main profile, level 93) so sub-layer syntax and bad values can be tested.</summary>
internal static class H265SpsBuilder
{
    public static byte[] Build(
        int maxSubLayersMinus1,
        int width,
        int height,
        int chroma = 1,
        int cropUnitsRight = 0,
        int bitDepthMinus8 = 0)
    {
        var w = new BitWriter();
        w.Put(0, 4); // sps_video_parameter_set_id
        w.Put(maxSubLayersMinus1, 3);
        w.Put(1, 1); // sps_temporal_id_nesting_flag
        w.Put(1, 8); // profile space 0, tier 0, profile 1
        w.Put(0x60000000, 32); // compatibility flags 1 and 2 (Main, Main 10)
        w.Put(0xB0, 8); // progressive, non-packed, frame only: the first constraint byte
        w.Put(0, 40);
        w.Put(93, 8); // general_level_idc
        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            w.Put(1, 1); // sub_layer_profile_present_flag
            w.Put(1, 1); // sub_layer_level_present_flag
        }

        if (maxSubLayersMinus1 > 0)
        {
            for (int i = maxSubLayersMinus1; i < 8; i++)
            {
                w.Put(0, 2); // reserved_zero_2bits
            }
        }

        for (int i = 0; i < maxSubLayersMinus1; i++)
        {
            w.Put(0x1234, 16); // 88 bits of sub-layer profile, filler values
            w.Put(0, 72);
            w.Put(90, 8); // sub_layer_level_idc
        }

        w.Ue(0); // sps_seq_parameter_set_id
        w.Ue(chroma);
        if (chroma == 3)
        {
            w.Put(0, 1);
        }

        w.Ue(width);
        w.Ue(height);
        if (cropUnitsRight > 0)
        {
            w.Put(1, 1);
            w.Ue(0);
            w.Ue(cropUnitsRight);
            w.Ue(0);
            w.Ue(0);
        }
        else
        {
            w.Put(0, 1);
        }

        w.Ue(bitDepthMinus8);
        w.Ue(bitDepthMinus8);
        return [0x42, 0x01, .. w.ToRbsp()];
    }
}
