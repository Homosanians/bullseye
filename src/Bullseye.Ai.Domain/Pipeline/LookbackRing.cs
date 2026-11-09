using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// <c>detection.motion_lookback_seconds</c>: a camera's most recent frames at its detection rate while the detector sleeps, copied
/// into buffers made once and reused, so that when server motion wakes it the detector also sees the moments before the wake (a
/// fast car is half across the picture before motion builds up). At most <see cref="Capacity"/> frames and <see cref="MaxBytes"/>
/// of pictures, whichever is fewer frames. The frames lent on a wake stay the detector's until each comes back to this ring
/// (<see cref="Return"/>); the ring keeps nothing meanwhile (the camera is awake then, and its frames go to the detector anyway).
/// Not thread-safe: the camera's thread owns it.
/// </summary>
public sealed class LookbackRing
{
    /// <summary>
    /// The most picture bytes one camera's ring holds: the default (1 s at 5 a second) of a 640-wide model's frames is about
    /// 3.5 MB, of a 1280-wide one about 14 MB; past this the ring keeps fewer frames than the seconds ask, the newest.
    /// </summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    /// <summary>A camera awake this long gives its buffers back: they are made again when it sleeps.</summary>
    public static readonly TimeSpan FreeAfterAwake = TimeSpan.FromMinutes(1);

    private readonly Entry[] _entries;
    private readonly List<DecodedFrame> _lent = [];
    private int _limit;
    private int _frameBytes;
    private int _next;
    private int _count;
    private int _buffers;

    public LookbackRing(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _entries = new Entry[capacity];
        for (int i = 0; i < capacity; i++)
        {
            _entries[i] = new Entry();
        }

        _limit = capacity;
    }

    /// <summary>The most frames the ring keeps: the lookback's seconds times the detection rate.</summary>
    public int Capacity => _entries.Length;

    /// <summary>The most frames it keeps at the frames' size: <see cref="Capacity"/>, or fewer under <see cref="MaxBytes"/>.</summary>
    public int Limit => _limit;

    /// <summary>The frames kept now.</summary>
    public int Count => _count;

    /// <summary>Frames lent on a wake and not yet back.</summary>
    public int Lent => _lent.Count;

    /// <summary>Picture buffers made so far: steady, it stops growing.</summary>
    public int Buffers => _buffers;

    /// <summary>The picture bytes the ring holds now.</summary>
    public long Bytes
    {
        get
        {
            long bytes = 0;
            foreach (Entry entry in _entries)
            {
                bytes += entry.Bgr.Length + entry.Grey.Length;
            }

            return bytes;
        }
    }

    /// <summary>
    /// Copies <paramref name="frame"/> over the oldest frame kept. Returns false, keeping nothing, while lent frames are out.
    /// </summary>
    public bool Capture(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_lent.Count > 0)
        {
            return false;
        }

        int frameBytes = (frame.Width * frame.Height * 3) + Math.Min(frame.Grey.Pixels.Length, frame.Grey.Width * frame.Grey.Height);
        if (frameBytes != _frameBytes)
        {
            // A new size (the first frame, or another stream or model): the frames kept are another size, and the byte cap sets anew
            // how many fit. Buffers past it go.
            _frameBytes = frameBytes;
            _limit = (int)Math.Clamp(MaxBytes / Math.Max(frameBytes, 1), 1, _entries.Length);
            for (int i = _limit; i < _entries.Length; i++)
            {
                _entries[i].Free();
            }

            Clear();
        }

        Entry entry = _entries[_next];
        if (entry.Bgr.Length == 0)
        {
            _buffers++;
        }

        entry.CopyFrom(frame);
        _next = (_next + 1) % _limit;
        _count = Math.Min(_count + 1, _limit);
        return true;
    }

    /// <summary>
    /// Lends the frames kept from <paramref name="from"/> (inclusive) to <paramref name="before"/> and later than
    /// <paramref name="after"/> (the last frame the detector saw: its tracker takes frames in time order), oldest first, into
    /// <paramref name="into"/>, and empties the ring. Each lent frame is valid until it is given back (<see cref="Return"/>).
    /// </summary>
    public int Lend(DateTimeOffset after, DateTimeOffset from, DateTimeOffset before, List<DecodedFrame> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        int lent = 0;
        int oldest = (_next - _count + _limit) % _limit;
        for (int i = 0; i < _count; i++)
        {
            Entry entry = _entries[(oldest + i) % _limit];
            if (entry.At > after && entry.At >= from && entry.At < before)
            {
                DecodedFrame frame = entry.Frame();
                into.Add(frame);
                _lent.Add(frame);
                lent++;
            }
        }

        _count = 0;
        return lent;
    }

    /// <summary>The detector is done with <paramref name="frame"/>: true when this ring lent it (it may keep frames again once all are back).</summary>
    public bool Return(DecodedFrame frame)
    {
        for (int i = 0; i < _lent.Count; i++)
        {
            if (ReferenceEquals(_lent[i], frame))
            {
                _lent.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    /// <summary>Forgets the frames kept (settings changed, or time stepped back); lent frames stay out until they are back.</summary>
    public void Clear()
    {
        _count = 0;
        _next = 0;
    }

    /// <summary>Gives the picture buffers back (a camera awake a long while); none while frames are lent. They are made again at the next capture.</summary>
    public void Free()
    {
        if (_lent.Count > 0)
        {
            return;
        }

        Clear();
        foreach (Entry entry in _entries)
        {
            entry.Free();
        }
    }

    private sealed class Entry
    {
        private int _width;
        private int _height;
        private int _greyWidth;
        private int _greyHeight;
        private int _greyLength;

        public byte[] Bgr { get; private set; } = [];

        public byte[] Grey { get; private set; } = [];

        public DateTimeOffset At { get; private set; }

        public void CopyFrom(DecodedFrame frame)
        {
            ReadOnlySpan<byte> bgr = frame.Bgr.Span[..(frame.Width * frame.Height * 3)];
            GreyPlane grey = frame.Grey;
            ReadOnlySpan<byte> pixels = grey.Pixels.Span[..Math.Min(grey.Pixels.Length, grey.Width * grey.Height)];
            if (Bgr.Length < bgr.Length)
            {
                Bgr = new byte[bgr.Length];
            }

            if (Grey.Length < pixels.Length)
            {
                Grey = new byte[pixels.Length];
            }

            bgr.CopyTo(Bgr);
            pixels.CopyTo(Grey);
            At = frame.At;
            _width = frame.Width;
            _height = frame.Height;
            _greyWidth = grey.Width;
            _greyHeight = grey.Height;
            _greyLength = pixels.Length;
        }

        public void Free()
        {
            Bgr = [];
            Grey = [];
        }

        // Made only on a wake, so a kept frame costs no object.
        public DecodedFrame Frame() =>
            new(At, _width, _height, Bgr.AsMemory(0, _width * _height * 3), new GreyPlane(_greyWidth, _greyHeight, Grey.AsMemory(0, _greyLength)));
    }
}
