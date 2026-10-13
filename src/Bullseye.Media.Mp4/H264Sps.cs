using System.Globalization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>The fields of an H.264 sequence parameter set the writer needs.</summary>
public sealed record H264Sps(
    int ProfileIdc,
    int ConstraintFlags,
    int LevelIdc,
    int ChromaFormatIdc,
    int BitDepthLuma,
    int BitDepthChroma,
    int Width,
    int Height)
{
    /// <summary>The MSE / RFC 6381 codec string, for example <c>avc1.64001F</c>.</summary>
    public string CodecString =>
        string.Create(CultureInfo.InvariantCulture, $"avc1.{ProfileIdc:X2}{ConstraintFlags:X2}{LevelIdc:X2}");

    /// <summary>True for the profiles whose avcC record carries the chroma and bit-depth extension.</summary>
    public bool HasChromaExtension => ProfileIdc is 100 or 110 or 122 or 144 or 244;

    /// <summary>Parses an SPS NAL unit, header byte included.</summary>
    /// <exception cref="InvalidDataException">The SPS is cut short or malformed.</exception>
    public static H264Sps Parse(ReadOnlySpan<byte> nal)
    {
        var reader = new BitReader(NalUnits.RemoveEmulationPrevention(nal));
        reader.Skip(8); // NAL header
        int profile = reader.ReadBits(8);
        int constraints = reader.ReadBits(8);
        int level = reader.ReadBits(8);
        reader.ReadUe(); // seq_parameter_set_id

        int chroma = 1;
        int depthLuma = 8;
        int depthChroma = 8;
        bool separatePlanes = false;
        if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
        {
            chroma = reader.ReadUe();
            if (chroma == 3)
            {
                separatePlanes = reader.ReadBit() == 1;
            }

            depthLuma = reader.ReadUe() + 8;
            depthChroma = reader.ReadUe() + 8;
            reader.ReadBit(); // qpprime_y_zero_transform_bypass_flag
            if (reader.ReadBit() == 1)
            {
                int lists = chroma != 3 ? 8 : 12;
                for (int i = 0; i < lists; i++)
                {
                    if (reader.ReadBit() == 1)
                    {
                        SkipScalingList(reader, i < 6 ? 16 : 64);
                    }
                }
            }
        }

        reader.ReadUe(); // log2_max_frame_num_minus4
        int pocType = reader.ReadUe();
        if (pocType == 0)
        {
            reader.ReadUe();
        }
        else if (pocType == 1)
        {
            reader.ReadBit();
            reader.ReadSe();
            reader.ReadSe();
            int cycle = reader.ReadUe();
            for (int i = 0; i < cycle; i++)
            {
                reader.ReadSe();
            }
        }

        reader.ReadUe(); // max_num_ref_frames
        reader.ReadBit(); // gaps_in_frame_num_value_allowed_flag
        int widthMbs = reader.ReadUe() + 1;
        int heightMapUnits = reader.ReadUe() + 1;
        int frameMbsOnly = reader.ReadBit();
        if (frameMbsOnly == 0)
        {
            reader.ReadBit(); // mb_adaptive_frame_field_flag
        }

        reader.ReadBit(); // direct_8x8_inference_flag
        int cropLeft = 0;
        int cropRight = 0;
        int cropTop = 0;
        int cropBottom = 0;
        if (reader.ReadBit() == 1)
        {
            cropLeft = reader.ReadUe();
            cropRight = reader.ReadUe();
            cropTop = reader.ReadUe();
            cropBottom = reader.ReadUe();
        }

        int arrayType = separatePlanes ? 0 : chroma;
        int unitX = arrayType is 1 or 2 ? 2 : 1;
        int unitY = (arrayType == 1 ? 2 : 1) * (2 - frameMbsOnly);
        long width = ((long)widthMbs * 16) - ((long)unitX * ((long)cropLeft + cropRight));
        long height = ((long)heightMapUnits * 16 * (2 - frameMbsOnly)) - ((long)unitY * ((long)cropTop + cropBottom));
        SpsLimits.Validate(width, height, chroma, depthLuma, depthChroma);
        return new H264Sps(profile, constraints, level, chroma, depthLuma, depthChroma, (int)width, (int)height);
    }

    private static void SkipScalingList(BitReader reader, int size)
    {
        int last = 8;
        int next = 8;
        for (int i = 0; i < size && next != 0; i++)
        {
            next = (last + reader.ReadSe() + 256) % 256;
            if (next != 0)
            {
                last = next;
            }
        }
    }
}
