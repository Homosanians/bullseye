using System.Buffers.Binary;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Reads the H.265 RTP payload format of RFC 7798: single NAL unit packets (types 0 to
/// 47), aggregation packets (48) and fragmentation units (49). When the stream's
/// description says decoding order numbers are in use (sprop-max-don-diff above zero),
/// they are stepped over where the format puts them: 16 bits after the header of a single
/// unit, before the first unit of an aggregation packet and in a start fragment, 8 bits
/// before every later unit of an aggregation packet. The numbers are not used to reorder.
/// PACI packets (50) and the types above are dropped and counted, never buffered. A
/// header with the forbidden bit set, or with a temporal id that does not exist, is
/// dropped as malformed.
/// </summary>
public sealed class H265Depacketizer(bool decodingOrderNumbers, int maxAccessUnitBytes, AccessUnitCompleted completed)
    : VideoDepacketizer(maxAccessUnitBytes, completed)
{
    private const int HeaderLength = 2;
    private const int ForbiddenBit = 0x80;
    private const int LastUnitType = 47;
    private const int LastSliceType = 31;
    private const int Aggregation = 48;
    private const int Fragmentation = 49;
    private const int StartBit = 0x80;
    private const int EndBit = 0x40;
    private const int FragmentTypeBits = 0x3F;
    private const int OrderNumberLength = 2;

    /// <summary>Whether packets are read as carrying decoding order numbers.</summary>
    public bool DecodingOrderNumbers { get; } = decodingOrderNumbers;

    protected override void Take(ReadOnlySpan<byte> payload)
    {
        if (!IsHeader(payload))
        {
            DropMalformed();
            return;
        }

        int type = TypeOf(payload);
        if (type <= LastUnitType)
        {
            TakeSingle(payload);
        }
        else if (type == Aggregation)
        {
            TakeAggregation(payload);
        }
        else if (type == Fragmentation)
        {
            TakeFragment(payload);
        }
        else
        {
            DropUnsupported();
        }
    }

    /// <summary>
    /// Types 0 to 31 are coded slice segments. Their header begins with
    /// first_slice_segment_in_pic_flag: the top bit of the byte after the two-byte unit header.
    /// </summary>
    protected override SliceStart StartOfSlice(ReadOnlySpan<byte> unit)
    {
        if (unit.Length < HeaderLength)
        {
            return SliceStart.Unknown;
        }

        if (TypeOf(unit) > LastSliceType)
        {
            return SliceStart.NotASlice;
        }

        return unit.Length == HeaderLength ? SliceStart.Unknown : (unit[HeaderLength] & 0x80) != 0 ? SliceStart.First : SliceStart.NotFirst;
    }

    private static int TypeOf(ReadOnlySpan<byte> header) => (header[0] >> 1) & 0x3F;

    /// <summary>
    /// Two bytes with the forbidden bit clear and a temporal id (stored plus one) that is not
    /// zero. No header that passes begins with two zero bytes, as a start code does.
    /// </summary>
    private static bool IsHeader(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= HeaderLength && (bytes[0] & ForbiddenBit) == 0 && (bytes[1] & 0x07) != 0;

    private void TakeSingle(ReadOnlySpan<byte> payload)
    {
        if (!DecodingOrderNumbers)
        {
            if (AddUnit(payload, default))
            {
                TookSingleUnit(TypeOf(payload), payload.Length);
            }
        }
        else if (payload.Length < HeaderLength + OrderNumberLength)
        {
            DropMalformed();
        }
        else if (AddUnit(payload[..HeaderLength], payload[(HeaderLength + OrderNumberLength)..]))
        {
            TookSingleUnit(TypeOf(payload), payload.Length - OrderNumberLength);
        }
    }

    /// <summary>Two bytes of packet header, then units, each behind its 16-bit size (and its order number, when in use).</summary>
    private void TakeAggregation(ReadOnlySpan<byte> payload)
    {
        // First every size is checked against the packet; only then is anything copied.
        ReadOnlySpan<byte> rest = payload[HeaderLength..];
        int units = 0;
        while (!rest.IsEmpty)
        {
            int before = OrderNumberBefore(units) + 2;
            if (rest.Length < before)
            {
                DropMalformed();
                return;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(rest[(before - 2)..]);
            rest = rest[before..];
            if (size > rest.Length || !IsHeader(rest[..size]) || TypeOf(rest) > LastUnitType)
            {
                DropMalformed();
                return;
            }

            rest = rest[size..];
            units++;
        }

        if (units == 0)
        {
            DropMalformed();
            return;
        }

        rest = payload[HeaderLength..];
        for (int unit = 0; unit < units; unit++)
        {
            int before = OrderNumberBefore(unit) + 2;
            int size = BinaryPrimitives.ReadUInt16BigEndian(rest[(before - 2)..]);
            if (!AddUnit(rest.Slice(before, size), default))
            {
                return;
            }

            rest = rest[(before + size)..];
        }
    }

    /// <summary>The bytes of order number in front of a unit's size: 16 bits for the first unit, 8 for the others.</summary>
    private int OrderNumberBefore(int unit) => !DecodingOrderNumbers ? 0 : unit == 0 ? OrderNumberLength : 1;

    /// <summary>
    /// The packet header, the fragment header (start, end and the type of the unit), then a
    /// piece of the unit. The unit's own header is the packet header with that type in it.
    /// </summary>
    private void TakeFragment(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderLength + 1)
        {
            DropMalformed();
            return;
        }

        bool start = (payload[2] & StartBit) != 0;
        bool end = (payload[2] & EndBit) != 0;
        int type = payload[2] & FragmentTypeBits;
        if (!start && OpenFragmentType is int open && type != open && type == open << 1)
        {
            // Some cameras write the type of later fragments one bit up, where a unit header has it
            // (0x26 for a keyframe). Only the start fragment gives it as RFC 7798 does. A slice type
            // shifted so is never the type of the unit itself, which is open, so it carries that unit on.
            type = open;
            ShiftedFragmentTypes++;
        }

        if ((start && end) || type > LastUnitType)
        {
            DropMalformed();
            return;
        }

        ReadOnlySpan<byte> data = payload[(HeaderLength + 1)..];
        if (!start)
        {
            AddToFragment(type, data, end);
            return;
        }

        // Only the start fragment carries the order number.
        if (DecodingOrderNumbers)
        {
            if (data.Length < OrderNumberLength)
            {
                DropMalformed();
                return;
            }

            data = data[OrderNumberLength..];
        }

        ReadOnlySpan<byte> header = [(byte)((payload[0] & 0x81) | (type << 1)), payload[1]];
        OpenFragment(type, header, data);
    }
}
