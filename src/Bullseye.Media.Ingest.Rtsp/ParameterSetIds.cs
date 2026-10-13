using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What reading the number of a parameter set came to.</summary>
public enum ParameterSetRead
{
    /// <summary>The number was read and is one its type has.</summary>
    Found,

    /// <summary>The set ends before the end of its number.</summary>
    CutOff,

    /// <summary>The number is outside the range of its type.</summary>
    NoSuchNumber,

    /// <summary>The unit is no parameter set.</summary>
    NotAParameterSet,
}

/// <summary>
/// The number a parameter set carries, by which slices and other sets refer to it. A set
/// that arrives under a number already known replaces the one before it, so the sets a
/// stream can have are as many as the numbers its codec has:
/// <list type="bullet">
/// <item>H.264 (ITU-T H.264, 7.4.2.1.1 and 7.4.2.2): seq_parameter_set_id 0 to 31,
/// pic_parameter_set_id 0 to 255.</item>
/// <item>H.265 (ITU-T H.265, 7.4.3.1, 7.4.3.2.1 and 7.4.3.3.1): vps_video_parameter_set_id
/// is four bits, 0 to 15; sps_seq_parameter_set_id 0 to 15; pps_pic_parameter_set_id 0 to 63.</item>
/// </list>
/// The sets are untrusted: nothing is read past the end of a set, a number outside its
/// range is refused, and a set that ends before the end of its number has none.
/// </summary>
public static class ParameterSetIds
{
    /// <summary>The bytes from the beginning of a unit that are looked at. The numbers lie well within them.</summary>
    private const int BytesRead = 128;

    private const int H264Sps = 7;
    private const int H264Pps = 8;
    private const int H265Vps = 32;
    private const int H265Sps = 33;
    private const int H265Pps = 34;
    private const int ProfileBits = 88;
    private const int LevelBits = 8;

    /// <summary>How many numbers sets of this type can have. Zero for a type that is no parameter set.</summary>
    public static int Count(VideoCodec codec, int type) => codec == VideoCodec.H264
        ? type switch { H264Sps => 32, H264Pps => 256, _ => 0 }
        : type switch { H265Vps => 16, H265Sps => 16, H265Pps => 64, _ => 0 };

    /// <summary>Reads the number of a parameter set. True only when it was read whole and is one its type has.</summary>
    public static bool TryRead(VideoCodec codec, ReadOnlySpan<byte> nal, out int id) =>
        Read(codec, nal, out id) == ParameterSetRead.Found;

    /// <summary>
    /// Reads the number of a parameter set, given with its header and without a start code,
    /// and says what became of it. <paramref name="id"/> is the number only for
    /// <see cref="ParameterSetRead.Found"/>.
    /// </summary>
    public static ParameterSetRead Read(VideoCodec codec, ReadOnlySpan<byte> nal, out int id)
    {
        id = 0;
        if (!IsParameterSet(codec, nal, out int type))
        {
            return ParameterSetRead.NotAParameterSet;
        }

        var bits = new Bits(NalUnits.RemoveEmulationPrevention(nal[..Math.Min(nal.Length, BytesRead)]));
        bits.Skip(HeaderLength(codec) * 8);
        int read;
        if (type == H264Sps)
        {
            // profile_idc, the constraint flags and level_idc come first.
            bits.Skip(24);
            read = bits.ReadUe();
        }
        else if (type == H265Vps)
        {
            read = bits.Read(4);
        }
        else if (type == H265Sps)
        {
            // sps_video_parameter_set_id, sps_max_sub_layers_minus1, the nesting flag, then
            // profile_tier_level: the general profile and level, and for each sub-layer two
            // flags that say which of its profile and level follow.
            bits.Skip(4);
            int subLayers = bits.Read(3);
            bits.Skip(1 + ProfileBits + LevelBits);
            int subLayerBits = 0;
            for (int i = 0; i < subLayers; i++)
            {
                subLayerBits += (bits.Read(1) * ProfileBits) + (bits.Read(1) * LevelBits);
            }

            if (subLayers > 0)
            {
                bits.Skip(2 * (8 - subLayers));
            }

            bits.Skip(subLayerBits);
            read = bits.ReadUe();
        }
        else
        {
            // Both picture parameter sets begin with their number.
            read = bits.ReadUe();
        }

        if (bits.PastTheEnd)
        {
            return ParameterSetRead.CutOff;
        }

        if (read < 0 || read >= Count(codec, type))
        {
            return ParameterSetRead.NoSuchNumber;
        }

        id = read;
        return ParameterSetRead.Found;
    }

    /// <summary>
    /// Reads from a parameter set the number of the set it is built on: from a picture
    /// parameter set its sequence parameter set, from an H.265 sequence parameter set its video
    /// parameter set. False for any other unit, for a set that ends before that number, and for
    /// a number that does not exist.
    /// </summary>
    public static bool TryReadNamedSet(VideoCodec codec, ReadOnlySpan<byte> set, out int named)
    {
        named = 0;
        if (!IsParameterSet(codec, set, out int type) || type is H264Sps or H265Vps)
        {
            return false;
        }

        var bits = new Bits(NalUnits.RemoveEmulationPrevention(set[..Math.Min(set.Length, BytesRead)]));
        bits.Skip(HeaderLength(codec) * 8);
        int read;
        int count;
        if (codec == VideoCodec.H265 && type == H265Sps)
        {
            // sps_video_parameter_set_id is the first field.
            read = bits.Read(4);
            count = Count(codec, H265Vps);
        }
        else
        {
            // Both picture parameter sets: their own number, then that of the sequence set.
            bits.ReadUe();
            read = bits.ReadUe();
            count = Count(codec, codec == VideoCodec.H264 ? H264Sps : H265Sps);
        }

        if (bits.PastTheEnd || read < 0 || read >= count)
        {
            return false;
        }

        named = read;
        return true;
    }

    /// <summary>
    /// Reads from a coded slice the number of the picture parameter set it uses. H.264 (7.3.3):
    /// first_mb_in_slice, slice_type, pic_parameter_set_id. H.265 (7.3.6.1):
    /// first_slice_segment_in_pic_flag, for the types 16 to 23 no_output_of_prior_pics_flag,
    /// slice_pic_parameter_set_id. False for a unit that is no slice with such a header, for one
    /// that ends before the number, and for a number that does not exist.
    /// </summary>
    public static bool TryReadPictureSetOfSlice(VideoCodec codec, ReadOnlySpan<byte> slice, out int pictureSet) =>
        ReadPictureSetOfSlice(codec, slice, out pictureSet) == ParameterSetRead.Found;

    /// <summary>
    /// Reads from a coded slice the number of the picture parameter set it uses, as
    /// <see cref="TryReadPictureSetOfSlice"/> does, and says what became of it:
    /// <see cref="ParameterSetRead.NotAParameterSet"/> for a unit that has no slice header (H.264
    /// data partitions B and C among them, which name no picture parameter set),
    /// <see cref="ParameterSetRead.CutOff"/> for a slice that ends before the end of the number,
    /// and <see cref="ParameterSetRead.NoSuchNumber"/> for a number no picture parameter set can have.
    /// <paramref name="pictureSet"/> is the number only for <see cref="ParameterSetRead.Found"/>.
    /// </summary>
    public static ParameterSetRead ReadPictureSetOfSlice(VideoCodec codec, ReadOnlySpan<byte> slice, out int pictureSet)
    {
        pictureSet = 0;
        if (slice.Length < HeaderLength(codec))
        {
            return ParameterSetRead.NotAParameterSet;
        }

        int type = NalUnits.TypeOf(codec, slice);
        if (codec == VideoCodec.H264 ? type is not (1 or 2 or 5) : type > 31)
        {
            // H.264: slices, data partition A and IDR slices begin with a slice header.
            return ParameterSetRead.NotAParameterSet;
        }

        var bits = new Bits(NalUnits.RemoveEmulationPrevention(slice[..Math.Min(slice.Length, BytesRead)]));
        bits.Skip(HeaderLength(codec) * 8);
        if (codec == VideoCodec.H264)
        {
            if (bits.ReadUe() < 0 || bits.ReadUe() < 0)
            {
                // A number before it that cannot be read: what follows is not where it would be.
                return ParameterSetRead.CutOff;
            }
        }
        else
        {
            bits.Skip(type is >= 16 and <= 23 ? 2 : 1);
        }

        int read = bits.ReadUe();
        if (bits.PastTheEnd)
        {
            return ParameterSetRead.CutOff;
        }

        if (read < 0 || read >= Count(codec, codec == VideoCodec.H264 ? H264Pps : H265Pps))
        {
            return ParameterSetRead.NoSuchNumber;
        }

        pictureSet = read;
        return ParameterSetRead.Found;
    }

    private static int HeaderLength(VideoCodec codec) => codec == VideoCodec.H264 ? 1 : 2;

    private static bool IsParameterSet(VideoCodec codec, ReadOnlySpan<byte> nal, out int type)
    {
        type = nal.Length < HeaderLength(codec) ? -1 : NalUnits.TypeOf(codec, nal);
        return Count(codec, type) > 0;
    }

    /// <summary>Reads bits from the front of a few bytes. Past the end it reads zeros and says so.</summary>
    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public readonly bool PastTheEnd => _position > _data.Length * 8;

        public void Skip(int count) => _position += count;

        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                int at = _position++;
                int bit = at < _data.Length * 8 ? (_data[at >> 3] >> (7 - (at & 7))) & 1 : 0;
                value = (value << 1) | bit;
            }

            return value;
        }

        /// <summary>
        /// An unsigned Exp-Golomb number: zero bits, a one, and as many more bits as there were
        /// zeros. One that is cut off or longer than the format allows is returned as -1.
        /// </summary>
        public int ReadUe()
        {
            int zeros = 0;
            while (Read(1) == 0)
            {
                if (PastTheEnd || ++zeros > 31)
                {
                    return -1;
                }
            }

            long value = (1L << zeros) - 1;
            for (int i = 0; i < zeros; i++)
            {
                value += (long)Read(1) << (zeros - 1 - i);
            }

            return value > int.MaxValue ? -1 : (int)value;
        }
    }
}
