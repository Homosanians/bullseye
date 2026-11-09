using System.Numerics;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Motion;

/// <summary>
/// Server motion, tier 0 of the analysis cascade. Five times a second, on a fixed schedule, it compares
/// the grey plane with a running background (alpha 0.05). It marks the pixels that differ by more than the
/// sensitivity's threshold. When the change is global (at least <see cref="GlobalChangeShare"/> of the watched pixels
/// moved one way), the frame's overall brightness is first matched to the background's, so an exposure or gain change,
/// brighter surfaces changing more, is not movement; a large subject on a dark scene is not global and is never
/// matched away. It clears the motion mask, erodes once with
/// a 3 × 3 square (so a thin strand or a lone noisy pixel counts for nothing) and counts what is left.
/// <list type="bullet">
/// <item>A sample is a hit when what is left reaches <see cref="MinChangedShare"/> of the unmasked pixels, and at
/// least <see cref="MinChangedFrameShare"/> of the whole plane, so a camera masked down to a strip is not
/// oversensitive.</item>
/// <item>Motion starts when 2 of the last 3 samples are hits, stamped at the first of them, and ends
/// <see cref="EndAfter"/> after the last hit.</item>
/// <item>A sample whose unmatched difference covers over <see cref="WholeFrameShare"/> (a light switched, IR
/// switching, a PTZ move) is ignored and becomes the new background. For <see cref="SettleFor"/> after it, a sample
/// that would be a hit is taken as the picture settling: it becomes the background and is not a hit. The first quiet
/// sample closes the window early.</item>
/// <item>A step back in time, or a gap over <see cref="MaxGap"/>, ends active motion at the last hit plus
/// <see cref="EndAfter"/> (at the latest when the frames resume) and starts the background again.</item>
/// </list>
/// One measure, two cutoffs: a pixel is marked once against the wake sensitivity (what wakes the detector,
/// <see cref="Active"/>) and once against the event sensitivity (what is kept as a motion event, <see cref="EventActive"/>
/// and the changes <see cref="Offer"/> returns), in the same pass over the one background. Each cutoff has its own hits,
/// start and end. What the background learns (the global brightness test, a whole-frame change and the settling window)
/// is decided once for both, at the more sensitive of the two, so a lighting change cannot slip into either.
/// Integer arithmetic on bytes into arrays allocated when the plane size is first seen: a sample allocates nothing.
/// Not thread-safe; one per camera.
/// </summary>
public sealed class MotionDetector
{
    public static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan EndAfter = TimeSpan.FromSeconds(5);

    /// <summary>A longer silence between frames (10 samples) is a gap: the background is stale after it.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long after a whole-frame change the picture may still be settling (exposure, IR cut filter). Unmeasured (G5):
    /// a subject who switches on a PIR floodlight is inside this window, so their motion is stamped up to about 2.4 s
    /// late (the window, then the 2-of-3 samples). They are found after it, never missed.
    /// </summary>
    public static readonly TimeSpan SettleFor = TimeSpan.FromSeconds(2);

    /// <summary>The share of unmasked pixels, after erosion, that makes a sample a hit (0.3 %).</summary>
    public const float MinChangedShare = 0.003f;

    /// <summary>The floor of a hit as a share of the whole plane, whatever the mask leaves (0.1 %).</summary>
    public const float MinChangedFrameShare = 0.001f;

    /// <summary>The share of unmasked pixels, before erosion and brightness matching, over which a sample is a whole-frame change (60 %).</summary>
    public const float WholeFrameShare = 0.6f;

    /// <summary>The share of watched pixels that must move one way past the noise for a change to count as global (75 %).</summary>
    public const float GlobalChangeShare = 0.75f;

    public const int MinSensitivity = 1, MaxSensitivity = 100;

    // The background is kept with 8 fractional bits, so that alpha 1/20 moves it even on small differences.
    private const int FractionBits = 8;
    private const int AlphaDivisor = 20;

    // A pixel's mark: bit 0 past the wake threshold, bit 1 past the event threshold. The erosion keeps the bits apart.
    private const byte WakeMark = 1, EventMark = 2;

    // The trace's grid of cells (MotionSample.Cells): 16 × 9, one bit each.
    private const int CellColumns = 16, CellRows = 9;

    private readonly Cutoff _wake = new();
    private readonly Cutoff _event = new();
    private readonly byte[] _cells = new byte[((CellColumns * CellRows) + 7) / 8];
    private bool _lastSettling;
    private int _wakeThreshold;
    private int _eventThreshold;
    private MotionMask _mask;
    private MotionMask _sizedMask;
    private int _width, _height;
    private int[] _background = [];
    private byte[] _changed = [];
    private byte[] _horizontal = [];
    private bool _seeded;
    private DateTimeOffset _lastSampleAt;
    private DateTimeOffset _nextSampleAt;
    private DateTimeOffset? _settleUntil;

    /// <summary>One sensitivity for both what wakes the detector and what is kept as a motion event.</summary>
    public MotionDetector(int sensitivity, MotionMask mask)
        : this(sensitivity, sensitivity, mask)
    {
    }

    /// <param name="wakeSensitivity">What wakes the detector (<see cref="Active"/>), 1 to 100.</param>
    /// <param name="eventSensitivity">What is kept as a motion event (<see cref="EventActive"/>), 1 to 100.</param>
    public MotionDetector(int wakeSensitivity, int eventSensitivity, MotionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        _mask = mask;
        _sizedMask = mask;
        Configure(wakeSensitivity, eventSensitivity, mask);
    }

    /// <summary>Motion over the wake cutoff: the detector is woken.</summary>
    public bool Active => _wake.Active;

    /// <summary>Motion over the event cutoff: a motion event is open.</summary>
    public bool EventActive => _event.Active;

    /// <summary>
    /// The changed share of the last sample (of the unmasked pixels) at the wake cutoff: after erosion, or before it, at the
    /// more sensitive cutoff, for a whole-frame change.
    /// </summary>
    public float LastChangedShare { get; private set; }

    /// <summary>Whether the last sample was a hit at the wake cutoff.</summary>
    public bool LastSampleHit => _wake.LastSampleHit;

    /// <summary>The samples examined so far (for the meter); frames between samples are not.</summary>
    public long SamplesExamined { get; private set; }

    /// <summary>
    /// Whether each sample also marks the 16 × 9 cells that hold a changed pixel at the wake cutoff (<see cref="MotionSample.Cells"/>):
    /// one more pass over the plane. Off unless a pipeline trace asks for it; live analysis never does.
    /// </summary>
    public bool CaptureCells { get; set; }

    /// <summary>The last sample against the wake cutoff. Its cells are this detector's buffer, rewritten at the next sample.</summary>
    public MotionSample Last => new(LastChangedShare, WakeLine(_sizedMask.UnmaskedCount), Active, _lastSettling, CaptureCells ? _cells : ReadOnlyMemory<byte>.Empty);

    /// <summary>The pixel threshold of a sensitivity: 40 grey levels at 1, falling evenly to 6 at 100.</summary>
    public static int ThresholdFor(int sensitivity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sensitivity, MinSensitivity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sensitivity, MaxSensitivity);
        return 40 - ((((sensitivity - 1) * 34) + 49) / 99);
    }

    /// <summary>Changes the one sensitivity of both cutoffs and the mask; the background and the motion state are kept.</summary>
    public void Configure(int sensitivity, MotionMask mask) => Configure(sensitivity, sensitivity, mask);

    /// <summary>Changes the two sensitivities and the mask; the background and the motion state are kept.</summary>
    public void Configure(int wakeSensitivity, int eventSensitivity, MotionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        int wake = ThresholdFor(wakeSensitivity), motionEvent = ThresholdFor(eventSensitivity);
        _wakeThreshold = wake;
        _eventThreshold = motionEvent;
        _mask = mask;
        _sizedMask = _seeded ? mask.ForSize(_width, _height) : mask;
    }

    /// <summary>
    /// Feeds a decoded frame; samples only every SampleEvery; returns a change when the motion event starts or ends.
    /// Whether the detector is woken is <see cref="Active"/>.
    /// </summary>
    public MotionChange? Offer(DateTimeOffset at, GreyPlane plane)
    {
        if (plane.Width < 3 || plane.Height < 3 || plane.Pixels.Length < plane.Width * plane.Height)
        {
            throw new ArgumentException("A grey plane of at least 3 × 3 pixels, with all its pixels, is needed.", nameof(plane));
        }

        bool backwards = _seeded && at < _lastSampleAt;
        bool gap = _seeded && !backwards && at - _lastSampleAt > MaxGap;
        if (_seeded && !backwards && !gap && at < _nextSampleAt)
        {
            return null;
        }

        // A fixed schedule: the next sample is due one period after this one was, unless the frames fell behind it.
        _nextSampleAt = _seeded && !backwards && !gap && at - _nextSampleAt < SampleEvery
            ? _nextSampleAt + SampleEvery
            : at + SampleEvery;
        _lastSampleAt = at;
        SamplesExamined++;
        _lastSettling = false;
        if (CaptureCells)
        {
            Array.Clear(_cells);
        }

        if (!_seeded || backwards || gap || plane.Width != _width || plane.Height != _height)
        {
            // The first sample, a new size, or a break in the timeline: the background is stale, so start it again
            // from this frame, and end motion in the timeline it belongs to.
            _wake.Break(at, gap);
            MotionChange? ended = _event.Break(at, gap);
            Seed(plane);
            _settleUntil = null;
            LastChangedShare = 0;
            return ended;
        }

        int unmasked = _sizedMask.UnmaskedCount;
        if (unmasked == 0)
        {
            LoadBackground(plane.Pixels.Span);
            LastChangedShare = 0;
            _wake.Record(at, hit: false);
            return _event.Record(at, hit: false);
        }

        int raw = MarkAndLearn(plane.Pixels.Span);
        if (raw > unmasked * WholeFrameShare)
        {
            // A light switch, IR switching or a PTZ move: no motion, the new picture is the background, and the
            // samples that follow may still be the picture settling.
            LoadBackground(plane.Pixels.Span);
            _settleUntil = at + SettleFor;
            LastChangedShare = (float)raw / unmasked;
            _lastSettling = true;
            return Relearn(at);
        }

        (int wakeLeft, int eventLeft) = Erode();
        if (CaptureCells)
        {
            MarkCells();
        }

        LastChangedShare = (float)wakeLeft / unmasked;
        float floor = HitFloor(unmasked);
        bool wakeHit = wakeLeft >= floor, eventHit = eventLeft >= floor;

        if (_settleUntil is { } settleUntil)
        {
            if (at < settleUntil && (wakeHit || eventHit))
            {
                LoadBackground(plane.Pixels.Span);
                _lastSettling = true;
                return Relearn(at);
            }

            _settleUntil = null;
        }

        _wake.Record(at, wakeHit);
        return _event.Record(at, eventHit);
    }

    /// <summary>The changed pixels, after erosion, that make a sample a hit at either cutoff.</summary>
    private float HitFloor(int unmasked) => Math.Max(MinChangedShare * unmasked, MinChangedFrameShare * _width * _height);

    /// <summary>The wake line: <see cref="HitFloor"/> as a share of the unmasked pixels, as <see cref="LastChangedShare"/> is.</summary>
    private float WakeLine(int unmasked) => unmasked == 0 ? 0f : HitFloor(unmasked) / unmasked;

    /// <summary>
    /// For the trace only: marks each of the 16 × 9 cells that holds a pixel left by the erosion at the wake cutoff. Reads the
    /// erosion's horizontal pass again rather than slowing <see cref="Erode"/>, which live analysis runs on every sample.
    /// </summary>
    private void MarkCells()
    {
        int width = _width, height = _height;
        ReadOnlySpan<byte> horizontal = _horizontal;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            int cellRow = y * CellRows / height * CellColumns;
            for (int x = 1; x < width - 1; x++)
            {
                int i = row + x;
                if ((horizontal[i - width] & horizontal[i] & horizontal[i + width] & WakeMark) != 0)
                {
                    int cell = cellRow + (x * CellColumns / width);
                    _cells[cell >> 3] |= (byte)(1 << (cell & 7));
                }
            }
        }
    }

    /// <summary>The background was loaded from this sample: no hit at either cutoff, and their histories start again.</summary>
    private MotionChange? Relearn(DateTimeOffset at)
    {
        _wake.Forget();
        _event.Forget();
        _wake.EndIfQuiet(at);
        return _event.EndIfQuiet(at);
    }

    /// <summary>
    /// Marks the changed, unmasked pixels at both cutoffs (after matching the frame's mean brightness to the background's)
    /// and moves the background towards the frame. Returns the unmasked pixels that differ before the match at the more
    /// sensitive cutoff, for the whole-frame rule.
    /// </summary>
    private int MarkAndLearn(ReadOnlySpan<byte> pixels)
    {
        Span<int> background = _background;
        Span<byte> changed = _changed;
        ReadOnlySpan<bool> masked = _sizedMask.Masked;
        int wakeThreshold = _wakeThreshold, eventThreshold = _eventThreshold;
        int threshold = Math.Min(wakeThreshold, eventThreshold);

        const int Half = 1 << (FractionBits - 1);
        int deadBand = Math.Max(2, threshold / 4);
        long frameSum = 0, backgroundSum = 0;
        int brighter = 0, darker = 0, unmasked = 0;
        for (int i = 0; i < background.Length; i++)
        {
            if (!masked[i])
            {
                int pixel = pixels[i];
                int learned = background[i];
                int step = pixel - ((learned + Half) >> FractionBits);
                frameSum += pixel;
                backgroundSum += learned;
                brighter += step > deadBand ? 1 : 0;
                darker += step < -deadBand ? 1 : 0;
                unmasked++;
            }
        }

        // Brightness is matched only for a global change (exposure, gain, IR): one direction past the noise covers
        // GlobalChangeShare of the watched pixels. A subject, however large and bright, moves only its own pixels; the
        // rest keep the noise's random sign, so the gain stays 1 and the subject's difference is kept whole. The gain
        // brings the frame's mean to the background's, in 8.8 fixed point, held to 0.25..4.
        bool global = Math.Max(brighter, darker) >= unmasked * GlobalChangeShare;
        int gain = !global || frameSum == 0 ? 1 << FractionBits : (int)Math.Clamp(backgroundSum / frameSum, 64, 1024);

        int raw = 0;
        for (int i = 0; i < background.Length; i++)
        {
            int pixel = pixels[i];
            int learned = background[i];
            int expected = (learned + Half) >> FractionBits;
            int matched = Math.Min(255, ((pixel * gain) + Half) >> FractionBits);
            bool counts = !masked[i];
            int difference = counts ? Math.Abs(matched - expected) : 0;
            changed[i] = (byte)((difference > wakeThreshold ? WakeMark : 0) | (difference > eventThreshold ? EventMark : 0));
            raw += counts && Math.Abs(pixel - expected) > threshold ? 1 : 0;
            background[i] = learned + (((pixel << FractionBits) - learned) / AlphaDivisor);
        }

        return raw;
    }

    /// <summary>One 3 × 3 erosion of both marks at once (outside the picture counts as unchanged); returns the pixels left at each cutoff.</summary>
    private (int Wake, int Event) Erode()
    {
        int width = _width, height = _height;
        ReadOnlySpan<byte> changed = _changed;
        Span<byte> horizontal = _horizontal;
        for (int row = 0; row < changed.Length; row += width)
        {
            horizontal[row] = 0;
            horizontal[row + width - 1] = 0;
            for (int i = row + 1; i < row + width - 1; i++)
            {
                horizontal[i] = (byte)(changed[i - 1] & changed[i] & changed[i + 1]);
            }
        }

        int wake = 0, motionEvent = 0;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int i = row + 1; i < row + width - 1; i++)
            {
                int left = horizontal[i - width] & horizontal[i] & horizontal[i + width];
                wake += left & WakeMark;
                motionEvent += left >> 1;
            }
        }

        return (wake, motionEvent);
    }

    private void Seed(GreyPlane plane)
    {
        if (plane.Width != _width || plane.Height != _height || !_seeded)
        {
            _width = plane.Width;
            _height = plane.Height;
            int length = _width * _height;
            if (_background.Length != length)
            {
                _background = new int[length];
                _changed = new byte[length];
                _horizontal = new byte[length];
            }

            _sizedMask = _mask.ForSize(_width, _height);
        }

        LoadBackground(plane.Pixels.Span);
        _seeded = true;
    }

    private void LoadBackground(ReadOnlySpan<byte> pixels)
    {
        Span<int> background = _background;
        for (int i = 0; i < background.Length; i++)
        {
            background[i] = pixels[i] << FractionBits;
        }
    }

    /// <summary>One cutoff's motion: its last three samples, whether it is active and its last hit.</summary>
    private sealed class Cutoff
    {
        // The last three samples: bit 0 is the newest; the times go with the bits.
        private uint _history;
        private DateTimeOffset _sample0, _sample1, _sample2;
        private DateTimeOffset _lastHitAt;

        public bool Active { get; private set; }

        public bool LastSampleHit { get; private set; }

        public MotionChange? Record(DateTimeOffset at, bool hit)
        {
            LastSampleHit = hit;
            _history = ((_history << 1) | (hit ? 1u : 0u)) & 0b111;
            _sample2 = _sample1;
            _sample1 = _sample0;
            _sample0 = at;
            if (!Active)
            {
                if (BitOperations.PopCount(_history) >= 2)
                {
                    Active = true;
                    _lastHitAt = at;
                    DateTimeOffset firstHit = (_history & 0b100) != 0 ? _sample2 : _sample1;
                    return new MotionChange(true, firstHit);
                }

                return null;
            }

            if (hit)
            {
                _lastHitAt = at;
                return null;
            }

            return EndIfQuiet(at);
        }

        public MotionChange? EndIfQuiet(DateTimeOffset at)
        {
            if (Active && at - _lastHitAt >= EndAfter)
            {
                Active = false;
                return new MotionChange(false, at);
            }

            return null;
        }

        /// <summary>The sample was not a hit and the history starts again; active motion goes on.</summary>
        public void Forget()
        {
            _history = 0;
            LastSampleHit = false;
        }

        /// <summary>A break in the timeline: active motion ends at the last hit plus EndAfter (at the latest at <paramref name="at"/> after a gap).</summary>
        public MotionChange? Break(DateTimeOffset at, bool gap)
        {
            Forget();
            if (!Active)
            {
                return null;
            }

            DateTimeOffset end = _lastHitAt + EndAfter;
            Active = false;
            return new MotionChange(false, gap && at < end ? at : end);
        }
    }
}

/// <summary>Server motion started (<paramref name="Started"/>, at the first hit of the deciding samples) or ended (at the sample that decided it, or the last hit plus EndAfter across a break in time).</summary>
public sealed record MotionChange(bool Started, DateTimeOffset At);

/// <summary>
/// One motion sample against the wake cutoff: the changed share of the unmasked pixels, the share that makes a hit (the wake
/// line), whether motion is active after it, and whether it was taken as the picture settling (a whole-frame change, or a hit
/// inside the settling window after one). <paramref name="Cells"/> is a 16 × 9 bitset (row by row, bit 0 of byte 0 the top left)
/// of the cells holding a changed pixel at the wake cutoff, filled only with <see cref="MotionDetector.CaptureCells"/>; it is the
/// detector's reused buffer.
/// </summary>
public readonly record struct MotionSample(float ChangedShare, float WakeShare, bool Active, bool Settling, ReadOnlyMemory<byte> Cells);
