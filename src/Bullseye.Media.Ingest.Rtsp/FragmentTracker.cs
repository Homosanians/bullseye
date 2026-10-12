using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What to do with a video RTP payload, as far as fragmentation goes.</summary>
public enum FragmentVerdict
{
    /// <summary>Not a fragmentation unit: the tracker has nothing to say about it.</summary>
    NotAFragment,

    /// <summary>A fragment that belongs to a unit whose start was seen: hand it on.</summary>
    Accept,

    /// <summary>A middle or end fragment with no start before it: it belongs to nothing and must be dropped.</summary>
    Orphan,

    /// <summary>The open unit has passed the size cap: throw away what was collected.</summary>
    TooLarge,
}

/// <summary>
/// Follows the fragments of one NAL unit (H.264 FU-A and FU-B, H.265 FU) by their start
/// and end bits, before the RTSP library sees them. The library appends every fragment
/// to one buffer and clears that buffer only when a start fragment arrives, not when it
/// hands a frame over. A camera that sends middle or end fragments without a start
/// therefore grows the buffer for as long as it likes, whatever else happens around
/// them. The tracker lets a fragment through only while a unit is open: after a start
/// fragment, until the end fragment or until the receiver closes it (a frame was handed
/// over, the collected packets were thrown away, the depacketizer was replaced). It
/// also counts the bytes of the open unit from its start fragment on; that count is
/// started over by nothing but the next start fragment.
/// </summary>
public sealed class FragmentTracker
{
    private const int H264FragmentA = 28;
    private const int H264FragmentB = 29;
    private const int H265Fragment = 49;
    private const int StartBit = 0x80;
    private const int EndBit = 0x40;

    private readonly VideoCodec _codec;
    private readonly int _maxBytes;

    /// <param name="codec">The codec of the track.</param>
    /// <param name="maxBytes">The most payload bytes one fragmented unit may collect.</param>
    public FragmentTracker(VideoCodec codec, int maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _codec = codec;
        _maxBytes = maxBytes;
    }

    /// <summary>A start fragment was let through and its unit has neither ended nor been closed.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The payload bytes let through for the open unit: an upper bound on what the library's fragment buffer holds.</summary>
    public long OpenBytes { get; private set; }

    /// <summary>Judges one RTP payload (without the RTP header) and updates the state for it.</summary>
    public FragmentVerdict Check(ReadOnlySpan<byte> payload)
    {
        if (!TryReadFragmentHeader(payload, out bool isFragment, out bool start, out bool end))
        {
            // A fragmentation unit too short to say whether it starts or ends anything.
            return isFragment ? FragmentVerdict.Orphan : FragmentVerdict.NotAFragment;
        }

        if (start)
        {
            // The library empties its buffer on a start fragment, so the count starts with it too.
            IsOpen = true;
            OpenBytes = 0;
        }
        else if (!IsOpen)
        {
            return FragmentVerdict.Orphan;
        }

        OpenBytes += payload.Length;
        if (OpenBytes > _maxBytes)
        {
            Close();
            return FragmentVerdict.TooLarge;
        }

        if (end)
        {
            Close();
        }

        return FragmentVerdict.Accept;
    }

    /// <summary>
    /// Nothing is open any more: the receiver handed a frame over, threw the collected packets
    /// away or replaced the depacketizer. Fragments are orphans again until the next start.
    /// </summary>
    public void Close()
    {
        IsOpen = false;
        OpenBytes = 0;
    }

    /// <summary>Returns false for a payload that is no fragment, or is one without the byte that holds the bits.</summary>
    private bool TryReadFragmentHeader(ReadOnlySpan<byte> payload, out bool isFragment, out bool start, out bool end)
    {
        start = false;
        end = false;
        int bitsAt;
        if (_codec == VideoCodec.H264)
        {
            isFragment = payload.Length >= 1 && (payload[0] & 0x1F) is H264FragmentA or H264FragmentB;
            bitsAt = 1;
        }
        else
        {
            isFragment = payload.Length >= 2 && ((payload[0] >> 1) & 0x3F) == H265Fragment;
            bitsAt = 2;
        }

        if (!isFragment || payload.Length <= bitsAt)
        {
            return false;
        }

        start = (payload[bitsAt] & StartBit) != 0;
        end = (payload[bitsAt] & EndBit) != 0;
        return true;
    }
}
