using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// What an init segment needs to know about the video: the parameter sets, the picture size,
/// the MSE codec string and the avcC or hvcC record. Built from the Annex B data of a keyframe.
/// Only one SPS, one PPS and (H.265) one VPS are kept; the first of each type wins.
/// </summary>
public sealed class CodecConfiguration
{
    private const int VpsType = 32;
    private const int H264SpsType = 7;
    private const int H265SpsType = 33;

    private readonly Dictionary<int, byte[]> _parameterSets;

    private CodecConfiguration(
        VideoCodec codec,
        int width,
        int height,
        string codecString,
        byte[] record,
        Dictionary<int, byte[]> parameterSets)
    {
        Codec = codec;
        Width = width;
        Height = height;
        CodecString = codecString;
        ConfigurationRecord = record;
        _parameterSets = parameterSets;
    }

    public VideoCodec Codec { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The codecs parameter for MSE, for example <c>avc1.64001F</c> or <c>hvc1.1.6.L93.90</c>.</summary>
    public string CodecString { get; }

    /// <summary>The payload of the avcC (H.264) or hvcC (H.265) box.</summary>
    public ReadOnlyMemory<byte> ConfigurationRecord { get; }

    /// <summary>Finds the parameter sets in an Annex B access unit and builds the configuration.</summary>
    /// <exception cref="ArgumentException">A required parameter set is missing.</exception>
    /// <exception cref="InvalidDataException">The SPS is malformed.</exception>
    public static CodecConfiguration FromAnnexB(VideoCodec codec, ReadOnlyMemory<byte> annexB)
    {
        var sets = new Dictionary<int, byte[]>();
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(annexB))
        {
            int type = NalUnits.TypeOf(codec, nal.Span);
            if (NalUnits.IsParameterSet(codec, type))
            {
                sets.TryAdd(type, nal.ToArray());
            }
        }

        int[] required = codec == VideoCodec.H264 ? [7, 8] : [32, 33, 34];
        foreach (int type in required)
        {
            if (!sets.ContainsKey(type))
            {
                throw new ArgumentException($"The access unit has no {codec} parameter set of NAL type {type}.", nameof(annexB));
            }
        }

        return codec == VideoCodec.H264 ? BuildH264(sets) : BuildH265(sets);
    }

    /// <summary>True when <paramref name="nal"/> is byte for byte the parameter set of this type kept here.</summary>
    public bool HoldsParameterSet(int nalType, ReadOnlySpan<byte> nal) =>
        _parameterSets.TryGetValue(nalType, out byte[]? held) && held.AsSpan().SequenceEqual(nal);

    private static CodecConfiguration BuildH264(Dictionary<int, byte[]> sets)
    {
        byte[] sps = sets[H264SpsType];
        byte[] pps = sets[8];
        H264Sps parsed = H264Sps.Parse(sps);
        var record = new List<byte> { 1, sps[1], sps[2], sps[3], 0xFF, 0xE1 };
        AddWithLength(record, sps);
        record.Add(1);
        AddWithLength(record, pps);
        if (parsed.HasChromaExtension)
        {
            record.AddRange([(byte)(0xFC | parsed.ChromaFormatIdc), (byte)(0xF8 | (parsed.BitDepthLuma - 8)), (byte)(0xF8 | (parsed.BitDepthChroma - 8)), 0]);
        }

        return new CodecConfiguration(VideoCodec.H264, parsed.Width, parsed.Height, parsed.CodecString, [.. record], sets);
    }

    private static CodecConfiguration BuildH265(Dictionary<int, byte[]> sets)
    {
        byte[] sps = sets[H265SpsType];
        H265Sps parsed = H265Sps.Parse(sps);
        var record = new List<byte> { 1, (byte)((parsed.ProfileSpace << 6) | (parsed.HighTier ? 0x20 : 0) | parsed.ProfileIdc) };
        record.AddRange([(byte)(parsed.ProfileCompatibilityFlags >> 24), (byte)(parsed.ProfileCompatibilityFlags >> 16), (byte)(parsed.ProfileCompatibilityFlags >> 8), (byte)parsed.ProfileCompatibilityFlags]);
        record.AddRange(parsed.ConstraintIndicatorFlags);
        record.Add((byte)parsed.LevelIdc);
        record.AddRange([0xF0, 0x00]); // min_spatial_segmentation_idc unknown
        record.Add(0xFC); // parallelismType unknown
        record.Add((byte)(0xFC | parsed.ChromaFormatIdc));
        record.Add((byte)(0xF8 | (parsed.BitDepthLuma - 8)));
        record.Add((byte)(0xF8 | (parsed.BitDepthChroma - 8)));
        record.AddRange([0, 0]); // avgFrameRate unknown
        record.Add((byte)((parsed.MaxSubLayers << 3) | (parsed.TemporalIdNesting ? 4 : 0) | 3)); // 4-byte NAL lengths
        record.Add(3);
        foreach (int type in new[] { VpsType, H265SpsType, 34 })
        {
            record.Add((byte)(0x80 | type));
            record.AddRange([0, 1]);
            AddWithLength(record, sets[type]);
        }

        return new CodecConfiguration(VideoCodec.H265, parsed.Width, parsed.Height, parsed.CodecString, [.. record], sets);
    }

    private static void AddWithLength(List<byte> record, byte[] nal)
    {
        if (nal.Length > SpsLimits.MaxParameterSetBytes)
        {
            throw new InvalidDataException($"A parameter set of {nal.Length} bytes does not fit the 16-bit length of an avcC or hvcC record.");
        }

        record.Add((byte)(nal.Length >> 8));
        record.Add((byte)nal.Length);
        record.AddRange(nal);
    }
}
