using Bullseye.Media.Domain;

namespace Bullseye.Media.Mp4;

/// <summary>
/// What an init segment needs to know about the video: the parameter sets, the picture size,
/// the MSE codec string and the avcC or hvcC record. Built from the Annex B data of a keyframe.
/// One SPS and (H.265) one VPS are kept; the first of each wins. Every PPS is kept, ordered by
/// its number: a stream may use several on one SPS, one for I slices and another for the rest,
/// and both records have room for them. Two configurations are equal when they hold the same
/// sets, in whatever order they stood in the keyframe.
/// </summary>
public sealed class CodecConfiguration : IEquatable<CodecConfiguration>
{
    /// <summary>The most picture parameter sets an avcC record can name: its count is one byte.</summary>
    public const int MaxAvcPictureSets = 255;

    private const int VpsType = 32;
    private const int H264SpsType = 7;
    private const int H264PpsType = 8;
    private const int H265SpsType = 33;
    private const int H265PpsType = 34;

    private readonly Dictionary<int, byte[]> _parameterSets;
    private readonly byte[][] _pictureSets;
    private readonly byte[] _record;

    private CodecConfiguration(
        VideoCodec codec,
        int width,
        int height,
        string codecString,
        byte[] record,
        Dictionary<int, byte[]> parameterSets,
        byte[][] pictureSets)
    {
        Codec = codec;
        Width = width;
        Height = height;
        CodecString = codecString;
        _record = record;
        _parameterSets = parameterSets;
        _pictureSets = pictureSets;
    }

    public VideoCodec Codec { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The codecs parameter for MSE, for example <c>avc1.64001F</c> or <c>hvc1.1.6.L93.90</c>.</summary>
    public string CodecString { get; }

    /// <summary>The payload of the avcC (H.264) or hvcC (H.265) box.</summary>
    public ReadOnlyMemory<byte> ConfigurationRecord => _record;

    /// <summary>The picture parameter sets, ordered by their numbers.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> PictureSets => [.. _pictureSets.Select(set => (ReadOnlyMemory<byte>)set)];

    /// <summary>
    /// Every parameter set as an Annex-B NAL unit with its four-byte start code: the VPS (H.265), the SPS, then the picture
    /// sets by their numbers. This is the form a decoder takes as its extradata for both codecs (Phase 1d Task 1, V7), where
    /// the <see cref="ConfigurationRecord"/> serves H.264 only. A new list of new arrays at each call.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> AnnexBParameterSets
    {
        get
        {
            var sets = new List<ReadOnlyMemory<byte>>(_parameterSets.Count + _pictureSets.Length);
            foreach (int type in _parameterSets.Keys.Order())
            {
                sets.Add(WithStartCode(_parameterSets[type]));
            }

            foreach (byte[] set in _pictureSets)
            {
                sets.Add(WithStartCode(set));
            }

            return sets;
        }
    }

    /// <summary>Finds the parameter sets in an Annex B access unit and builds the configuration.</summary>
    /// <exception cref="ArgumentException">A required parameter set is missing.</exception>
    /// <exception cref="InvalidDataException">
    /// The SPS is malformed; a PPS ends before its number or has one that does not exist; two PPS
    /// of one number differ; or there are more PPS than the record can name.
    /// </exception>
    public static CodecConfiguration FromAnnexB(VideoCodec codec, ReadOnlyMemory<byte> annexB)
    {
        int pictureSetType = codec == VideoCodec.H264 ? H264PpsType : H265PpsType;
        var sets = new Dictionary<int, byte[]>();
        var pictureSets = new SortedList<int, byte[]>();
        foreach (ReadOnlyMemory<byte> nal in NalUnits.Split(annexB))
        {
            int type = NalUnits.TypeOf(codec, nal.Span);
            if (type == pictureSetType)
            {
                int id = PictureSetId(codec, nal.Span);
                if (!pictureSets.TryGetValue(id, out byte[]? held))
                {
                    pictureSets.Add(id, nal.ToArray());
                }
                else if (!nal.Span.SequenceEqual(held))
                {
                    throw new InvalidDataException($"The access unit has two {codec} picture parameter sets of number {id} that differ.");
                }
            }
            else if (NalUnits.IsParameterSet(codec, type))
            {
                sets.TryAdd(type, nal.ToArray());
            }
        }

        int[] required = codec == VideoCodec.H264 ? [H264SpsType] : [VpsType, H265SpsType];
        foreach (int type in required.Append(pictureSetType))
        {
            if (type == pictureSetType ? pictureSets.Count == 0 : !sets.ContainsKey(type))
            {
                throw new ArgumentException($"The access unit has no {codec} parameter set of NAL type {type}.", nameof(annexB));
            }
        }

        byte[][] ordered = [.. pictureSets.Values];
        return codec == VideoCodec.H264 ? BuildH264(sets, ordered) : BuildH265(sets, ordered);
    }

    /// <summary>
    /// True when <paramref name="nal"/> is byte for byte a parameter set of this type kept here:
    /// the SPS, the VPS, or any one of the PPS.
    /// </summary>
    public bool HoldsParameterSet(int nalType, ReadOnlySpan<byte> nal)
    {
        if (nalType == (Codec == VideoCodec.H264 ? H264PpsType : H265PpsType))
        {
            foreach (byte[] set in _pictureSets)
            {
                if (nal.SequenceEqual(set))
                {
                    return true;
                }
            }

            return false;
        }

        return _parameterSets.TryGetValue(nalType, out byte[]? held) && held.AsSpan().SequenceEqual(nal);
    }

    /// <summary>
    /// The same codec and the same parameter sets. The record names every set, the picture sets
    /// in the order of their numbers, so it is the same exactly when the sets are.
    /// </summary>
    public bool Equals(CodecConfiguration? other) =>
        other is not null && Codec == other.Codec && _record.AsSpan().SequenceEqual(other._record);

    public override bool Equals(object? obj) => Equals(obj as CodecConfiguration);

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        hash.Add(Codec);
        hash.AddBytes(_record);
        return hash.ToHashCode();
    }

    private static byte[] WithStartCode(byte[] nal)
    {
        byte[] unit = new byte[4 + nal.Length];
        unit[3] = 1;
        nal.CopyTo(unit, 4);
        return unit;
    }

    /// <summary>
    /// The number of a picture parameter set: the first field behind its header in both codecs
    /// (H.264 7.3.2.2 pic_parameter_set_id, 0 to 255; H.265 7.3.2.3.1 pps_pic_parameter_set_id, 0 to 63).
    /// </summary>
    private static int PictureSetId(VideoCodec codec, ReadOnlySpan<byte> nal)
    {
        // The number is at most 17 bits long; eight bytes are more than it can take, also with
        // emulation prevention bytes among them.
        int header = codec == VideoCodec.H264 ? 1 : 2;
        ReadOnlySpan<byte> front = nal[Math.Min(header, nal.Length)..];
        var bits = new BitReader(NalUnits.RemoveEmulationPrevention(front[..Math.Min(front.Length, 8)]));
        int id = bits.ReadUe();
        return id < (codec == VideoCodec.H264 ? 256 : 64)
            ? id
            : throw new InvalidDataException($"A {codec} picture parameter set has the number {id}, which does not exist.");
    }

    private static CodecConfiguration BuildH264(Dictionary<int, byte[]> sets, byte[][] pictureSets)
    {
        if (pictureSets.Length > MaxAvcPictureSets)
        {
            throw new InvalidDataException($"{pictureSets.Length} picture parameter sets do not fit an avcC record, which names at most {MaxAvcPictureSets}.");
        }

        byte[] sps = sets[H264SpsType];
        H264Sps parsed = H264Sps.Parse(sps);

        // ISO/IEC 14496-15, AVCDecoderConfigurationRecord: one SPS (the count is the low five bits
        // of 0xE1), then numOfPictureParameterSets in a byte of its own and each PPS behind its length.
        var record = new List<byte> { 1, sps[1], sps[2], sps[3], 0xFF, 0xE1 };
        AddWithLength(record, sps);
        record.Add((byte)pictureSets.Length);
        foreach (byte[] pps in pictureSets)
        {
            AddWithLength(record, pps);
        }

        if (parsed.HasChromaExtension)
        {
            record.AddRange([(byte)(0xFC | parsed.ChromaFormatIdc), (byte)(0xF8 | (parsed.BitDepthLuma - 8)), (byte)(0xF8 | (parsed.BitDepthChroma - 8)), 0]);
        }

        return new CodecConfiguration(VideoCodec.H264, parsed.Width, parsed.Height, parsed.CodecString, [.. record], sets, pictureSets);
    }

    private static CodecConfiguration BuildH265(Dictionary<int, byte[]> sets, byte[][] pictureSets)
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


        // Three arrays, each: array_completeness set and the NAL unit type, numNalus in 16 bits,
        // and every unit behind its length. The PPS array names them all (at most 64 numbers).
        record.Add(3);
        foreach (int type in new[] { VpsType, H265SpsType, H265PpsType })
        {
            byte[][] units = type == H265PpsType ? pictureSets : [sets[type]];
            record.Add((byte)(0x80 | type));
            record.AddRange([(byte)(units.Length >> 8), (byte)units.Length]);
            foreach (byte[] unit in units)
            {
                AddWithLength(record, unit);
            }
        }

        return new CodecConfiguration(VideoCodec.H265, parsed.Width, parsed.Height, parsed.CodecString, [.. record], sets, pictureSets);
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
