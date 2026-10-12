using System.Buffers.Binary;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Reads the H.264 RTP payload format of RFC 6184 in the forms cameras send: single NAL
/// unit packets (types 1 to 23), STAP-A aggregation packets (24) and FU-A fragments (28).
/// The interleaved forms (STAP-B 25, MTAP 26 and 27, FU-B 29) and the types the format
/// leaves undefined (0, 30, 31) are dropped and counted, never buffered. A payload with
/// the forbidden bit set is dropped as malformed.
/// </summary>
public sealed class H264Depacketizer(int maxAccessUnitBytes, AccessUnitCompleted completed)
    : VideoDepacketizer(maxAccessUnitBytes, completed)
{
    private const int ForbiddenBit = 0x80;
    private const int TypeBits = 0x1F;
    private const int LastUnitType = 23;
    private const int StapA = 24;
    private const int FuA = 28;
    private const int StartBit = 0x80;
    private const int EndBit = 0x40;

    protected override void Take(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || (payload[0] & ForbiddenBit) != 0)
        {
            DropMalformed();
            return;
        }

        int type = payload[0] & TypeBits;
        if (IsUnitType(type))
        {
            AddUnit(payload, default);
        }
        else if (type == StapA)
        {
            TakeAggregation(payload);
        }
        else if (type == FuA)
        {
            TakeFragment(payload);
        }
        else
        {
            DropUnsupported();
        }
    }

    /// <summary>
    /// Types 1 (slice), 2 (data partition A) and 5 (IDR slice) begin with a slice header, whose
    /// first field is first_mb_in_slice. It is 0 in the first slice of a picture, and 0 is
    /// coded as the single bit 1: the top bit of the byte after the unit header. Partitions B
    /// and C (3, 4) begin with the number of their slice and never begin a picture.
    /// </summary>
    protected override SliceStart StartOfSlice(ReadOnlySpan<byte> unit)
    {
        if (unit.IsEmpty)
        {
            return SliceStart.Unknown;
        }

        int type = unit[0] & TypeBits;
        if (type is < 1 or > 5)
        {
            return SliceStart.NotASlice;
        }

        if (type is 3 or 4)
        {
            return SliceStart.NotFirst;
        }

        return unit.Length < 2 ? SliceStart.Unknown : (unit[1] & 0x80) != 0 ? SliceStart.First : SliceStart.NotFirst;
    }

    /// <summary>A unit that can stand in a packet of its own, in an aggregation packet, or be fragmented.</summary>
    private static bool IsUnitType(int type) => type is >= 1 and <= LastUnitType;

    /// <summary>One byte of packet header, then units, each behind its 16-bit size.</summary>
    private void TakeAggregation(ReadOnlySpan<byte> payload)
    {
        // First every size is checked against the packet; only then is anything copied.
        ReadOnlySpan<byte> rest = payload[1..];
        int units = 0;
        while (!rest.IsEmpty)
        {
            if (rest.Length < 2)
            {
                DropMalformed();
                return;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(rest);
            rest = rest[2..];
            if (size == 0 || size > rest.Length || (rest[0] & ForbiddenBit) != 0 || !IsUnitType(rest[0] & TypeBits))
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

        rest = payload[1..];
        while (!rest.IsEmpty)
        {
            int size = BinaryPrimitives.ReadUInt16BigEndian(rest);
            if (!AddUnit(rest.Slice(2, size), default))
            {
                return;
            }

            rest = rest[(2 + size)..];
        }
    }

    /// <summary>
    /// The indicator byte, the fragment header (start, end and the type of the unit), then a
    /// piece of the unit. The unit's own header is the indicator's importance with that type.
    /// </summary>
    private void TakeFragment(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
        {
            DropMalformed();
            return;
        }

        bool start = (payload[1] & StartBit) != 0;
        bool end = (payload[1] & EndBit) != 0;
        int type = payload[1] & TypeBits;
        if ((start && end) || !IsUnitType(type))
        {
            DropMalformed();
            return;
        }

        ReadOnlySpan<byte> data = payload[2..];
        if (start)
        {
            ReadOnlySpan<byte> header = [(byte)((payload[0] & ~TypeBits) | type)];
            OpenFragment(type, header, data);
        }
        else
        {
            AddToFragment(type, data, end);
        }
    }
}
