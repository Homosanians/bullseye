using System.Buffers.Binary;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Checks a video RTP payload before the RTSP library sees it. The library's aggregation
/// readers rent a buffer for each unit and add it to the frame before checking that the
/// unit fits in the packet; when it does not, the frame goes out with whatever the pooled
/// buffer held before, which can be another camera's video. A packet that does not add
/// up must therefore never reach the library.
/// </summary>
public static class RtpPayloadCheck
{
    private const int H264AggregationA = 24;
    private const int H264FragmentA = 28;
    private const int H265Aggregation = 48;
    private const int H265Fragment = 49;

    /// <param name="codec">The codec of the track.</param>
    /// <param name="payload">The RTP payload, without the RTP header.</param>
    /// <param name="hasDecodingOrderNumbers">H.265 only: the camera announced decoding order numbers.</param>
    public static bool IsWellFormed(VideoCodec codec, ReadOnlySpan<byte> payload, bool hasDecodingOrderNumbers) =>
        codec == VideoCodec.H264 ? IsWellFormedH264(payload) : IsWellFormedH265(payload, hasDecodingOrderNumbers);

    private static bool IsWellFormedH264(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return false;
        }

        return (payload[0] & 0x1F) switch
        {
            H264AggregationA => UnitsFit(payload[1..], skipBeforeEachSize: 0, smallestUnit: 1),
            H264FragmentA => payload.Length >= 2,
            _ => true,
        };
    }

    private static bool IsWellFormedH265(ReadOnlySpan<byte> payload, bool hasDecodingOrderNumbers)
    {
        if (payload.Length < 2)
        {
            return false;
        }

        // The library steps over two bytes of decoding order number before every unit, so the check does the same.
        int numberBytes = hasDecodingOrderNumbers ? 2 : 0;
        return ((payload[0] >> 1) & 0x3F) switch
        {
            H265Aggregation => UnitsFit(payload[2..], numberBytes, smallestUnit: 2),
            H265Fragment => payload.Length >= 3 + numberBytes,
            _ => true,
        };
    }

    /// <summary>Walks the units of an aggregation packet: a 16-bit size, then that many bytes, to the end.</summary>
    private static bool UnitsFit(ReadOnlySpan<byte> units, int skipBeforeEachSize, int smallestUnit)
    {
        if (units.IsEmpty)
        {
            return false;
        }

        while (!units.IsEmpty)
        {
            if (units.Length < skipBeforeEachSize + 2)
            {
                return false;
            }

            int size = BinaryPrimitives.ReadUInt16BigEndian(units[skipBeforeEachSize..]);
            units = units[(skipBeforeEachSize + 2)..];
            if (size < smallestUnit || size > units.Length)
            {
                return false;
            }

            units = units[size..];
        }

        return true;
    }
}
