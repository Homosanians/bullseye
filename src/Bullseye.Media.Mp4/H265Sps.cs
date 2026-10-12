using System.Globalization;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>The fields of an H.265 sequence parameter set the writer needs.</summary>
public sealed record H265Sps(
    int ProfileSpace,
    bool HighTier,
    int ProfileIdc,
    uint ProfileCompatibilityFlags,
    byte[] ConstraintIndicatorFlags,
    int LevelIdc,
    int ChromaFormatIdc,
    int BitDepthLuma,
    int BitDepthChroma,
    int MaxSubLayers,
    bool TemporalIdNesting,
    int Width,
    int Height)
{
    /// <summary>The MSE / RFC 6381 codec string, for example <c>hvc1.1.6.L93.90</c>.</summary>
    public string CodecString
    {
        get
        {
            // The compatibility flags are written bit-reversed, as hex without leading zeros.
            uint reversed = 0;
            for (int i = 0; i < 32; i++)
            {
                if ((ProfileCompatibilityFlags & (1u << i)) != 0)
                {
                    reversed |= 1u << (31 - i);
                }
            }

            int used = ConstraintIndicatorFlags.Length;
            while (used > 0 && ConstraintIndicatorFlags[used - 1] == 0)
            {
                used--;
            }

            string space = ProfileSpace switch { 1 => "A", 2 => "B", 3 => "C", _ => string.Empty };
            string constraints = string.Concat(ConstraintIndicatorFlags.Take(used).Select(b => string.Create(CultureInfo.InvariantCulture, $".{b:X2}")));
            return string.Create(
                CultureInfo.InvariantCulture,
                $"hvc1.{space}{ProfileIdc}.{reversed:X}.{(HighTier ? 'H' : 'L')}{LevelIdc}{constraints}");
        }
    }

    /// <summary>Parses an SPS NAL unit, two header bytes included.</summary>
    /// <exception cref="InvalidDataException">The SPS is cut short or malformed.</exception>
    public static H265Sps Parse(ReadOnlySpan<byte> nal)
    {
        var reader = new BitReader(NalUnits.RemoveEmulationPrevention(nal));
        reader.Skip(16); // NAL header
        reader.Skip(4); // sps_video_parameter_set_id
        int subLayersMinus1 = reader.ReadBits(3);
        bool nesting = reader.ReadBit() == 1;

        int profileSpace = reader.ReadBits(2);
        bool highTier = reader.ReadBit() == 1;
        int profile = reader.ReadBits(5);
        uint compatibility = unchecked((uint)((reader.ReadBits(16) << 16) | reader.ReadBits(16)));
        byte[] constraints = new byte[6];
        for (int i = 0; i < constraints.Length; i++)
        {
            constraints[i] = (byte)reader.ReadBits(8);
        }

        int level = reader.ReadBits(8);
        SkipSubLayerFields(reader, subLayersMinus1);

        reader.ReadUe(); // sps_seq_parameter_set_id
        int chroma = reader.ReadUe();
        bool separatePlanes = false;
        if (chroma == 3)
        {
            separatePlanes = reader.ReadBit() == 1;
        }

        int width = reader.ReadUe();
        int height = reader.ReadUe();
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

        int depthLuma = reader.ReadUe() + 8;
        int depthChroma = reader.ReadUe() + 8;

        int arrayType = separatePlanes ? 0 : chroma;
        int unitX = arrayType is 1 or 2 ? 2 : 1;
        int unitY = arrayType == 1 ? 2 : 1;
        long croppedWidth = (long)width - ((long)unitX * ((long)cropLeft + cropRight));
        long croppedHeight = (long)height - ((long)unitY * ((long)cropTop + cropBottom));
        SpsLimits.Validate(croppedWidth, croppedHeight, chroma, depthLuma, depthChroma);
        return new H265Sps(
            profileSpace,
            highTier,
            profile,
            compatibility,
            constraints,
            level,
            chroma,
            depthLuma,
            depthChroma,
            subLayersMinus1 + 1,
            nesting,
            (int)croppedWidth,
            (int)croppedHeight);
    }

    private static void SkipSubLayerFields(BitReader reader, int subLayersMinus1)
    {
        bool[] profilePresent = new bool[subLayersMinus1];
        bool[] levelPresent = new bool[subLayersMinus1];
        for (int i = 0; i < subLayersMinus1; i++)
        {
            profilePresent[i] = reader.ReadBit() == 1;
            levelPresent[i] = reader.ReadBit() == 1;
        }

        if (subLayersMinus1 > 0)
        {
            reader.Skip(2 * (8 - subLayersMinus1)); // reserved_zero_2bits
        }

        for (int i = 0; i < subLayersMinus1; i++)
        {
            if (profilePresent[i])
            {
                reader.Skip(88);
            }

            if (levelPresent[i])
            {
                reader.Skip(8);
            }
        }
    }
}
