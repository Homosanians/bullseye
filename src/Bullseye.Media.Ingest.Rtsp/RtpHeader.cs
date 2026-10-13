using System.Buffers.Binary;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The header of one RTP packet (RFC 3550) and where its payload lies. Everything that
/// moves the payload is checked against the packet before the payload is cut out: the
/// list of contributing sources, a header extension and its length word, and padding
/// with its count in the last byte. The RTSP library's own reader indexes by those
/// fields without checking them, so the driver does not use it for packets.
/// </summary>
public readonly ref struct RtpHeader
{
    private const int FixedLength = 12;
    private const int Version = 2;

    public int PayloadType { get; private init; }

    public bool Marker { get; private init; }

    public ushort SequenceNumber { get; private init; }

    public uint Timestamp { get; private init; }

    public ReadOnlySpan<byte> Payload { get; private init; }

    /// <summary>Reads a packet. Returns false, and an empty header, for anything that is not a whole RTP packet.</summary>
    public static bool TryRead(ReadOnlySpan<byte> packet, out RtpHeader header)
    {
        header = default;
        if (packet.Length < FixedLength || packet[0] >> 6 != Version)
        {
            return false;
        }

        int start = FixedLength + ((packet[0] & 0x0F) * 4);
        if ((packet[0] & 0x10) != 0)
        {
            // An extension: two bytes of profile, then its length in 32-bit words, not counting these four bytes.
            if (packet.Length < start + 4)
            {
                return false;
            }

            start += 4 + (BinaryPrimitives.ReadUInt16BigEndian(packet[(start + 2)..]) * 4);
        }

        if (start > packet.Length)
        {
            return false;
        }

        int end = packet.Length;
        if ((packet[0] & 0x20) != 0)
        {
            // Padding: the last byte says how many bytes at the end are not payload, itself included.
            int padding = start < end ? packet[end - 1] : 0;
            if (padding == 0 || padding > end - start)
            {
                return false;
            }

            end -= padding;
        }

        header = new RtpHeader
        {
            PayloadType = packet[1] & 0x7F,
            Marker = (packet[1] & 0x80) != 0,
            SequenceNumber = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]),
            Timestamp = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]),
            Payload = packet[start..end],
        };
        return true;
    }
}
