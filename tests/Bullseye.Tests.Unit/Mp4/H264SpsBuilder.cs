namespace Bullseye.Tests.Unit.Mp4;

/// <summary>Builds a High profile H.264 SPS with chosen size, crop, chroma and bit depth, to test bad values.</summary>
internal static class H264SpsBuilder
{
    public static byte[] Build(
        long widthMbs,
        long heightMapUnits,
        long cropRightUnits = 0,
        int chroma = 1,
        int bitDepthMinus8 = 0,
        int spsId = 0)
    {
        var w = new BitWriter();
        w.Put(100, 8); // High
        w.Put(0, 8);
        w.Put(31, 8);
        w.Ue(spsId);
        w.Ue(chroma);
        if (chroma == 3)
        {
            w.Put(0, 1);
        }

        w.Ue(bitDepthMinus8);
        w.Ue(bitDepthMinus8);
        w.Put(0, 1); // qpprime_y_zero_transform_bypass_flag
        w.Put(0, 1); // seq_scaling_matrix_present_flag
        w.Ue(0); // log2_max_frame_num_minus4
        w.Ue(0); // pic_order_cnt_type
        w.Ue(0); // log2_max_pic_order_cnt_lsb_minus4
        w.Ue(1); // max_num_ref_frames
        w.Put(0, 1);
        w.Ue(widthMbs - 1);
        w.Ue(heightMapUnits - 1);
        w.Put(1, 1); // frame_mbs_only_flag
        w.Put(1, 1); // direct_8x8_inference_flag
        if (cropRightUnits > 0)
        {
            w.Put(1, 1);
            w.Ue(0);
            w.Ue(cropRightUnits);
            w.Ue(0);
            w.Ue(0);
        }
        else
        {
            w.Put(0, 1);
        }

        return [0x67, .. w.ToRbsp()];
    }
}
