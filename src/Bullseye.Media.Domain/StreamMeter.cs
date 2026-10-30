namespace Bullseye.Media.Domain;

/// <summary>
/// What a stream was measured to send over the last window. A rate is null until there is enough
/// to measure it: two frames at different times for the frame rate and the bitrate, two keyframes
/// for the GOP. <paramref name="Frames"/> and <paramref name="Keyframes"/> count everything since
/// the meter was made or last reset. <paramref name="LastFrame"/> is the stream time of the newest
/// frame, null before any frame since the meter was made or reset.
/// </summary>
public readonly record struct StreamMeasurement(double? FramesPerSecond, double? GopSeconds, double? BitsPerSecond, long Frames, long Keyframes, MediaTime? LastFrame);

/// <summary>
/// Measures one stream from its frames: frame rate, GOP length and bitrate over a sliding window
/// of stream time (10 s by default). It reads timeline times only, never a clock, so a burst of
/// frames handed over at once is measured by the time the frames carry, and a stalled clock
/// cannot divide by zero. Cameras send anything from 6 to 25 frames a second and GOPs from half
/// a second to eight, so nothing here is counted per second of wall time.
/// <para>
/// A step backward in time, or a silence longer than the window, ends the measurement in
/// progress: the old frames no longer join up with the new ones, so rates are null until two
/// frames at different times have arrived again. The counts are not touched. Frames at the same
/// time are kept (a rate needs a span, so they give none by themselves).
/// </para>
/// <para>
/// The GOP is the mean distance between the keyframes held, at least the two newest, so a GOP
/// longer than the window is still measured.
/// </para>
/// <para>
/// Memory is fixed: at most <see cref="MaxFrames"/> frames and <see cref="MaxKeyframes"/>
/// keyframes are held however long the window or however dense the frames; past that the oldest
/// go first and the window is effectively shorter. When the cap shortens the window below one GOP
/// the frames held may contain no keyframe, and the bitrate reads low. A window shorter than one
/// GOP shifts the bitrate the same way, up or down, depending on whether it catches a keyframe.
/// Totals are 64-bit integers. No timestamp, however wrong, makes <see cref="Add"/> or
/// <see cref="Read"/> throw: differences saturate instead of wrapping.
/// </para>
/// <para>
/// The meter has no clock. A stream that stops keeps its last rates; the consumer decides when a
/// measurement is stale, by comparing <see cref="StreamMeasurement.LastFrame"/> with its own
/// time or by the stream's state.
/// </para>
/// <para>
/// Threading: exactly one thread calls <see cref="Add"/>; any thread may call <see cref="Read"/>
/// and <see cref="Reset"/> at any time. Every call takes one short lock, and a read is one
/// whole measurement from one moment, never a mix of two.
/// </para>
/// </summary>
public sealed class StreamMeter
{
    /// <summary>The most frames held; at 60 fps that is a window of over a minute.</summary>
    public const int MaxFrames = 4096;

    /// <summary>The most keyframes held.</summary>
    public const int MaxKeyframes = 512;

    private static readonly TimeSpan _longestWindow = TimeSpan.FromHours(1);

    private readonly Lock _gate = new();
    private readonly long _windowTicks;
    private readonly Queue<(long Ticks, int Bytes)> _frames = new();
    private readonly Queue<long> _keyframes = new();
    private long _lastTicks;
    private long _newestKeyframe;
    private long _bytesInWindow;
    private long _frameCount;
    private long _keyframeCount;

    /// <param name="window">How much stream time to measure over; 10 s when null. At most one hour.</param>
    public StreamMeter(TimeSpan? window = null)
    {
        TimeSpan span = window ?? TimeSpan.FromSeconds(10);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(span, TimeSpan.Zero, nameof(window));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(span, _longestWindow, nameof(window));
        _windowTicks = span.Ticks * MediaTime.ClockRate / TimeSpan.TicksPerSecond;
    }

    public void Add(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        Add(unit.Time.Ticks, unit.Data.Length, unit.IsKeyframe);
    }

    /// <summary>An audio frame: measured as a frame that is never a keyframe, so its meter has rates and no GOP.</summary>
    public void Add(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        Add(unit.Time.Ticks, unit.Data.Length, keyframe: false);
    }

    private void Add(long ticks, int bytes, bool keyframe)
    {
        lock (_gate)
        {
            if (_frames.Count > 0 && (ticks < _lastTicks || Minus(ticks, _lastTicks) > _windowTicks))
            {
                ForgetWindow();
            }

            _lastTicks = ticks;
            _frames.Enqueue((ticks, bytes));
            _bytesInWindow += bytes;
            _frameCount++;
            if (keyframe)
            {
                _keyframes.Enqueue(ticks);
                _newestKeyframe = ticks;
                _keyframeCount++;
            }

            long cutoff = Minus(ticks, _windowTicks);
            while (_frames.Count > 0 && (_frames.Count > MaxFrames || _frames.Peek().Ticks < cutoff))
            {
                _bytesInWindow -= _frames.Dequeue().Bytes;
            }

            // The two newest keyframes stay even when they are further apart than the window.
            while (_keyframes.Count > 0 && (_keyframes.Count > MaxKeyframes || (_keyframes.Count > 2 && _keyframes.Peek() < cutoff)))
            {
                _keyframes.Dequeue();
            }
        }
    }

    public StreamMeasurement Read()
    {
        lock (_gate)
        {
            double? framesPerSecond = null;
            double? bitsPerSecond = null;
            if (_frames.Count >= 2)
            {
                (long first, int firstBytes) = _frames.Peek();
                long spanTicks = Minus(_lastTicks, first);
                if (spanTicks > 0)
                {
                    double seconds = spanTicks / (double)MediaTime.ClockRate;

                    // N frames span N - 1 intervals; the first frame's bytes belong to the interval before it.
                    framesPerSecond = (_frames.Count - 1) / seconds;
                    bitsPerSecond = (_bytesInWindow - firstBytes) * 8 / seconds;
                }
            }

            double? gopSeconds = null;
            if (_keyframes.Count >= 2 && _newestKeyframe > _keyframes.Peek())
            {
                long spanTicks = Minus(_newestKeyframe, _keyframes.Peek());
                gopSeconds = spanTicks / (double)MediaTime.ClockRate / (_keyframes.Count - 1);
            }

            return new StreamMeasurement(framesPerSecond, gopSeconds, bitsPerSecond, _frameCount, _keyframeCount, _frameCount > 0 ? new MediaTime(_lastTicks) : null);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            ForgetWindow();
            _frameCount = 0;
            _keyframeCount = 0;
        }
    }

    /// <summary>a - b, held at the ends of the range instead of wrapping: a bad camera time must not throw or flip sign.</summary>
    private static long Minus(long a, long b)
    {
        long difference = unchecked(a - b);
        return ((a ^ b) & (a ^ difference)) < 0 ? (a < 0 ? long.MinValue : long.MaxValue) : difference;
    }

    private void ForgetWindow()
    {
        _frames.Clear();
        _keyframes.Clear();
        _bytesInWindow = 0;
    }
}
