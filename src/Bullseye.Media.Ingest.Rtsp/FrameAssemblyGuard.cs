namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What a packet means for the frame being put together.</summary>
public enum FrameProgress
{
    /// <summary>The packet belongs to the frame in progress, or starts one.</summary>
    Continue,

    /// <summary>The frame in progress was never completed: this packet has a new timestamp and starts another.</summary>
    TimestampChanged,

    /// <summary>The frame in progress passed the size cap without being completed.</summary>
    TooLarge,
}

/// <summary>
/// Bounds what one frame may hold while its packets are collected. The RTSP library
/// keeps every packet of a frame until it hands the frame over and has no limit of its
/// own, so a camera that never ends a frame would grow the process without end while
/// looking alive. The guard counts payload bytes since the last frame the depacketizer
/// actually completed and tells the receiver when to throw the collected packets away:
/// at the cap, and when the timestamp moves on before the frame was completed.
/// It is not told about marker bits. A marker is the camera's claim that a frame ends;
/// a packet can carry one and still complete nothing (a fragment without its end bit),
/// and the library keeps that packet's bytes all the same.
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
    /// Accounts for one packet. On <see cref="FrameProgress.TimestampChanged"/> the packet is
    /// kept as the first of the new frame: its bytes count and its timestamp is the one to
    /// compare the next packet with. On <see cref="FrameProgress.TooLarge"/> the count
    /// starts over with the next packet.
    /// </summary>
    public FrameProgress Add(uint rtpTimestamp, int payloadBytes)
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

        return progress;
    }

    /// <summary>The depacketizer handed over a frame: nothing is being collected any more.</summary>
    public void Completed() => Reset();

    /// <summary>Forgets the frame in progress, after its packets were thrown away.</summary>
    public void Reset()
    {
        _open = false;
        _bytes = 0;
    }
}
