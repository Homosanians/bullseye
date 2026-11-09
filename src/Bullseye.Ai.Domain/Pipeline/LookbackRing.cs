using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// <c>detection.motion_lookback_seconds</c>: a camera's most recent frames at its detection rate while the detector sleeps, copied
/// into buffers made once and reused, so that when server motion wakes it the detector also sees the moments before the wake (a
/// fast car is half across the picture before motion builds up). The frames lent on a wake stay the detector's until they come
/// back; the ring keeps nothing meanwhile (the camera is awake then, and its frames go to the detector anyway). Not thread-safe:
/// the camera's thread owns it.
/// </summary>
public sealed class LookbackRing
{
    private readonly Entry[] _entries;
    private int _next;
    private int _count;
    private int _lent;
    private int _buffers;

    public LookbackRing(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _entries = new Entry[capacity];
        for (int i = 0; i < capacity; i++)
        {
            _entries[i] = new Entry();
        }
    }

    /// <summary>The most frames the ring keeps: the lookback's seconds times the detection rate.</summary>
    public int Capacity => _entries.Length;

    /// <summary>The frames kept now.</summary>
    public int Count => _count;

    /// <summary>Frames lent on a wake and not yet back.</summary>
    public int Lent => _lent;

    /// <summary>Picture buffers made so far: at most <see cref="Capacity"/>, then steady.</summary>
    public int Buffers => _buffers;

    /// <summary>
    /// Copies <paramref name="frame"/> over the oldest frame kept. Returns false, keeping nothing, while lent frames are out.
    /// </summary>
    public bool Capture(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_lent > 0)
        {
            return false;
        }

        Entry entry = _entries[_next];
        if (entry.Bgr.Length == 0)
        {
            _buffers++;
        }

        entry.CopyFrom(frame);
        _next = (_next + 1) % _entries.Length;
        _count = Math.Min(_count + 1, _entries.Length);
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
        int oldest = (_next - _count + _entries.Length) % _entries.Length;
        for (int i = 0; i < _count; i++)
        {
            Entry entry = _entries[(oldest + i) % _entries.Length];
            if (entry.At > after && entry.At >= from && entry.At < before)
            {
                into.Add(entry.Frame());
                lent++;
            }
        }

        _count = 0;
        _lent += lent;
        return lent;
    }

    /// <summary>The detector is done with <paramref name="count"/> lent frames.</summary>
    public void Return(int count) => _lent = Math.Max(0, _lent - count);

    /// <summary>Forgets the frames kept (settings changed, or time stepped back); lent frames stay out until they are back.</summary>
    public void Clear() => _count = 0;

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

        // Made only on a wake, so a kept frame costs no object.
        public DecodedFrame Frame() =>
            new(At, _width, _height, Bgr.AsMemory(0, _width * _height * 3), new GreyPlane(_greyWidth, _greyHeight, Grey.AsMemory(0, _greyLength)));
    }
}
