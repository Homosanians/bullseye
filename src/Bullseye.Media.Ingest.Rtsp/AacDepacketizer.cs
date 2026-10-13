using System.Buffers.Binary;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Takes AAC frames out of RTP payloads in the AAC-hbr mode of RFC 3640, the form cameras
/// use: a header section that gives the size of every frame in the packet (13 bits each,
/// plus 3 bits of index), then the frames. One packet may hold several whole frames, or
/// one piece of a frame too large for a packet. The RTSP library's own reader returns
/// only the first frame of a packet that holds several, which loses most of the audio of
/// a camera that packs them, so the driver does not use it.
/// </summary>
public sealed class AacDepacketizer
{
    private const int HeaderBits = 16;

    private byte[]? _partial;
    private int _partialLength;

    /// <summary>
    /// Returns the frames completed by this payload, in order. <paramref name="marker"/> is
    /// the RTP marker bit, set on the packet that ends a frame. A payload that does not
    /// add up is dropped whole; it never throws.
    /// </summary>
    public IReadOnlyList<byte[]> Read(ReadOnlySpan<byte> payload, bool marker)
    {
        if (payload.Length < 2)
        {
            return Drop();
        }

        int headersBits = BinaryPrimitives.ReadUInt16BigEndian(payload);
        int count = headersBits / HeaderBits;
        if (count == 0 || headersBits % HeaderBits != 0 || 2 + (count * 2) > payload.Length)
        {
            return Drop();
        }

        ReadOnlySpan<byte> headers = payload.Slice(2, count * 2);
        ReadOnlySpan<byte> data = payload[(2 + (count * 2))..];
        int firstSize = SizeAt(headers, 0);
        if (count == 1 && firstSize > data.Length)
        {
            return ReadPiece(firstSize, data, marker);
        }

        _partial = null;
        var frames = new List<byte[]>(count);
        int position = 0;
        for (int i = 0; i < count; i++)
        {
            int size = SizeAt(headers, i);
            if (position + size > data.Length)
            {
                return [];
            }

            if (size > 0)
            {
                frames.Add(data.Slice(position, size).ToArray());
            }

            position += size;
        }

        return frames;
    }

    private static int SizeAt(ReadOnlySpan<byte> headers, int index) =>
        BinaryPrimitives.ReadUInt16BigEndian(headers[(index * 2)..]) >> 3;

    /// <summary>One piece of a frame that is larger than a packet. Every piece repeats the size of the whole frame.</summary>
    private byte[][] ReadPiece(int frameSize, ReadOnlySpan<byte> piece, bool marker)
    {
        if (_partial is null || _partial.Length != frameSize)
        {
            _partial = new byte[frameSize];
            _partialLength = 0;
        }

        if (_partialLength + piece.Length > frameSize)
        {
            return Drop();
        }

        piece.CopyTo(_partial.AsSpan(_partialLength));
        _partialLength += piece.Length;
        if (_partialLength == frameSize)
        {
            byte[] whole = _partial;
            _partial = null;
            return [whole];
        }

        // The marker ends the frame; if it is still short, a piece was lost.
        return marker ? Drop() : [];
    }

    private byte[][] Drop()
    {
        _partial = null;
        return [];
    }
}
