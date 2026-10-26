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

    private int _threshold;
    private MotionMask _mask;
    private MotionMask _sizedMask;
    private int _width, _height;
    private int[] _background = [];
    private byte[] _changed = [];
    private byte[] _horizontal = [];
    private bool _seeded;
    private DateTimeOffset _lastSampleAt;
    private DateTimeOffset _nextSampleAt;
    private DateTimeOffset _lastHitAt;
    private DateTimeOffset? _settleUntil;

    // The last three samples: bit 0 is the newest; the times go with the bits.
    private uint _history;
    private DateTimeOffset _sample0, _sample1, _sample2;

    public MotionDetector(int sensitivity, MotionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        _mask = mask;
        _sizedMask = mask;
        Configure(sensitivity, mask);
    }

    public bool Active { get; private set; }

    /// <summary>The changed share of the last sample (of the unmasked pixels): after erosion, or before it for a whole-frame change.</summary>
    public float LastChangedShare { get; private set; }

    /// <summary>Whether the last sample was a hit.</summary>
    public bool LastSampleHit { get; private set; }

    /// <summary>The samples examined so far (for the meter); frames between samples are not.</summary>
    public long SamplesExamined { get; private set; }

    /// <summary>The pixel threshold of a sensitivity: 40 grey levels at 1, falling evenly to 6 at 100.</summary>
    public static int ThresholdFor(int sensitivity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sensitivity, MinSensitivity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sensitivity, MaxSensitivity);
        return 40 - ((((sensitivity - 1) * 34) + 49) / 99);
    }

    /// <summary>Changes the sensitivity and the mask; the background and the motion state are kept.</summary>
    public void Configure(int sensitivity, MotionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        _threshold = ThresholdFor(sensitivity);
        _mask = mask;
        _sizedMask = _seeded ? mask.ForSize(_width, _height) : mask;
    }

    /// <summary>Feeds a decoded frame; samples only every SampleEvery; returns a change when motion starts or ends.</summary>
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

        if (!_seeded || backwards || gap || plane.Width != _width || plane.Height != _height)
        {
            // The first sample, a new size, or a break in the timeline: the background is stale, so start it again
            // from this frame, and end motion in the timeline it belongs to.
            MotionChange? ended = null;
            if (Active)
            {
                DateTimeOffset end = _lastHitAt + EndAfter;
                Active = false;
                ended = new MotionChange(false, gap && at < end ? at : end);
            }

            Seed(plane);
            _history = 0;
            _settleUntil = null;
            LastChangedShare = 0;
            LastSampleHit = false;
            return ended;
        }

        int unmasked = _sizedMask.UnmaskedCount;
        if (unmasked == 0)
        {
            LoadBackground(plane.Pixels.Span);
            LastChangedShare = 0;
            return Record(at, hit: false);
        }

        int raw = MarkAndLearn(plane.Pixels.Span);
        if (raw > unmasked * WholeFrameShare)
        {
            // A light switch, IR switching or a PTZ move: no motion, the new picture is the background, and the
            // samples that follow may still be the picture settling.
            LoadBackground(plane.Pixels.Span);
            _history = 0;
            _settleUntil = at + SettleFor;
            LastChangedShare = (float)raw / unmasked;
            LastSampleHit = false;
            return EndIfQuiet(at);
        }

        int eroded = Erode();
        LastChangedShare = (float)eroded / unmasked;
        bool hit = eroded >= Math.Max(MinChangedShare * unmasked, MinChangedFrameShare * _width * _height);

        if (_settleUntil is { } settleUntil)
        {
            if (at < settleUntil && hit)
            {
                LoadBackground(plane.Pixels.Span);
                _history = 0;
                LastSampleHit = false;
                return EndIfQuiet(at);
            }

            _settleUntil = null;
        }

        return Record(at, hit);
    }

    private MotionChange? Record(DateTimeOffset at, bool hit)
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

    private MotionChange? EndIfQuiet(DateTimeOffset at)
    {
        if (Active && at - _lastHitAt >= EndAfter)
        {
            Active = false;
            return new MotionChange(false, at);
        }

        return null;
    }

    /// <summary>
    /// Marks the changed, unmasked pixels (after matching the frame's mean brightness to the background's) and moves the
    /// background towards the frame. Returns the unmasked pixels that differ before the match, for the whole-frame rule.
    /// </summary>
    private int MarkAndLearn(ReadOnlySpan<byte> pixels)
    {
        Span<int> background = _background;
        Span<byte> changed = _changed;
        ReadOnlySpan<bool> masked = _sizedMask.Masked;
        int threshold = _threshold;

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
            byte mark = counts && Math.Abs(matched - expected) > threshold ? (byte)1 : (byte)0;
            changed[i] = mark;
            raw += counts && Math.Abs(pixel - expected) > threshold ? 1 : 0;
            background[i] = learned + (((pixel << FractionBits) - learned) / AlphaDivisor);
        }

        return raw;
    }

    /// <summary>One 3 × 3 erosion (outside the picture counts as unchanged); returns the pixels left.</summary>
    private int Erode()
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

        int count = 0;
        for (int y = 1; y < height - 1; y++)
        {
            int row = y * width;
            for (int i = row + 1; i < row + width - 1; i++)
            {
                count += horizontal[i - width] & horizontal[i] & horizontal[i + width];
            }
        }

        return count;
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
}

/// <summary>Server motion started (<paramref name="Started"/>, at the first hit of the deciding samples) or ended (at the sample that decided it, or the last hit plus EndAfter across a break in time).</summary>
public sealed record MotionChange(bool Started, DateTimeOffset At);
