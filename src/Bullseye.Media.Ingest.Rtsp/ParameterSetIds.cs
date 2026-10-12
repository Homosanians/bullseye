using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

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
/// The sets are untrusted: nothing is read past the end of a set, and a number outside its
/// range is refused.
/// </summary>
public static class ParameterSetIds
{
    /// <summary>The bytes from the beginning of a set that are looked at. The number lies well within them.</summary>
    private const int BytesRead = 128;

    private const int ProfileBits = 88;
    private const int LevelBits = 8;

    /// <summary>How many numbers sets of this type can have. Zero for a type that is no parameter set.</summary>
    public static int Count(VideoCodec codec, int type) => codec == VideoCodec.H264
        ? type switch { 7 => 32, 8 => 256, _ => 0 }
        : type switch { 32 => 16, 33 => 16, 34 => 64, _ => 0 };

    /// <summary>
    /// Reads the number of a parameter set, given with its header and without a start code.
    /// Returns false for a number outside the range of its type, and for a unit that is no
    /// parameter set. A set that ends before its number is read as number 0: it cannot be
    /// decoded whatever it is called, and so it takes the place of one set at most.
    /// </summary>
    public static bool TryRead(VideoCodec codec, ReadOnlySpan<byte> nal, out int id)
    {
        id = 0;
        int header = codec == VideoCodec.H264 ? 1 : 2;
        if (nal.Length < header)
        {
            return false;
        }

        int type = NalUnits.TypeOf(codec, nal);
        int count = Count(codec, type);
        if (count == 0)
        {
            return false;
        }

        var bits = new Bits(NalUnits.RemoveEmulationPrevention(nal[..Math.Min(nal.Length, BytesRead)]));
        bits.Skip(header * 8);
        if (codec == VideoCodec.H264)
        {
            if (type == 7)
            {
                // profile_idc, the constraint flags and level_idc come first.
                bits.Skip(24);
            }

            id = bits.ReadUe();
        }
        else if (type == 32)
        {
            id = bits.Read(4);
        }
        else if (type == 34)
        {
            id = bits.ReadUe();
        }
        else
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
            id = bits.ReadUe();
        }

        if (bits.PastTheEnd)
        {
            id = 0;
        }

        return id >= 0 && id < count;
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

        /// <summary>An unsigned Exp-Golomb number. One too long to be any number here is returned as -1.</summary>
        public int ReadUe()
        {
            int zeros = 0;
            while (Read(1) == 0)
            {
                if (PastTheEnd || ++zeros > 16)
                {
                    return -1;
                }
            }

            return (1 << zeros) - 1 + Read(zeros);
        }
    }
}
