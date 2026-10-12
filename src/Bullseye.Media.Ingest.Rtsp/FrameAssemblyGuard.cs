namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What a packet means for the frame being put together.</summary>
public enum FrameProgress
{
    /// <summary>The packet belongs to the frame in progress, or starts one.</summary>
    Continue,

    /// <summary>The frame in progress never got its marker: this packet has a new timestamp and starts another.</summary>
    TimestampChanged,

    /// <summary>The frame in progress passed the size cap without a marker.</summary>
    TooLarge,
}

/// <summary>
/// Bounds what one frame may hold while its packets are collected. The RTSP library
/// keeps every packet of a frame until the packet with the RTP marker bit and has no
/// limit of its own, so a camera that never sets the marker would grow the process
/// without end while looking alive. The guard counts payload bytes since the last
/// completed frame and tells the receiver when to throw the collected packets away:
/// at the cap, and when the timestamp moves on before a marker came.
/// </summary>
public sealed class FrameAssemblyGuard
{
    private readonly int _maxFrameBytes;
    private bool _open;
    private uint _timestamp;
    private long _bytes;

    public FrameAssemblyGuard(int maxFrameBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        _maxFrameBytes = maxFrameBytes;
    }

    /// <summary>
    /// Accounts for one packet. On <see cref="FrameProgress.TimestampChanged"/> the packet
    /// already counts toward the new frame; on <see cref="FrameProgress.TooLarge"/> the
    /// count starts over with the next packet.
    /// </summary>
    public FrameProgress Add(uint rtpTimestamp, int payloadBytes, bool marker)
    {
        FrameProgress progress = FrameProgress.Continue;
        if (_open && rtpTimestamp != _timestamp)
        {
            progress = FrameProgress.TimestampChanged;
            _bytes = 0;
        }

        _open = true;
        _timestamp = rtpTimestamp;
        _bytes += payloadBytes;
        if (_bytes > _maxFrameBytes)
        {
            Reset();
            return FrameProgress.TooLarge;
        }

        if (marker)
        {
            Reset();
        }

        return progress;
    }

    /// <summary>Forgets the frame in progress.</summary>
    public void Reset()
    {
        _open = false;
        _bytes = 0;
    }
}
