using System.Numerics;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Motion;

/// <summary>
/// Server motion, tier 0 of the analysis cascade. Five times a second it compares the grey plane with a
/// running background (alpha 0.05), marks the pixels that differ by more than the sensitivity's threshold, clears the
/// motion mask, erodes once with a 3 × 3 square (so a thin strand or a lone noisy pixel counts for nothing) and takes
/// the share of the unmasked pixels left. Motion starts when 2 of the last 3 samples reach
/// <see cref="MinChangedShare"/> and ends <see cref="EndAfter"/> after the last one that did. A sample over
/// <see cref="WholeFrameShare"/> (a light switched, IR switching, a PTZ move) is ignored and becomes the new background.
/// Integer arithmetic on bytes into arrays allocated when the plane size is first seen: a sample allocates nothing.
/// Not thread-safe; one per camera.
/// </summary>
public sealed class MotionDetector
{
    public static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan EndAfter = TimeSpan.FromSeconds(5);

    /// <summary>The share of unmasked pixels, after erosion, that makes a sample a hit (0.3 %).</summary>
    public const float MinChangedShare = 0.003f;

    /// <summary>The share of unmasked pixels, before erosion, over which a sample is a whole-frame change (60 %).</summary>
    public const float WholeFrameShare = 0.6f;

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
    private DateTimeOffset _lastHitAt;
    private uint _history;

    public MotionDetector(int sensitivity, MotionMask mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        _mask = mask;
        _sizedMask = mask;
        Configure(sensitivity, mask);
    }

    public bool Active { get; private set; }

    /// <summary>The changed share of the last sample: after erosion, or before it for a whole-frame change.</summary>
    public float LastChangedShare { get; private set; }

    /// <summary>The samples examined so far; frames between samples are not.</summary>
    internal long SamplesExamined { get; private set; }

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
        if (_seeded && !backwards && at - _lastSampleAt < SampleEvery)
        {
            return null;
        }

        _lastSampleAt = at;
        SamplesExamined++;

        if (!_seeded || backwards || plane.Width != _width || plane.Height != _height)
        {
            // The first sample, a new size, or the timeline stepped back: start the background again from this frame.
            Seed(plane);
            _history = 0;
            LastChangedShare = 0;
            if (Active)
            {
                _lastHitAt = at;
            }

            return null;
        }

        int unmasked = _sizedMask.UnmaskedCount;
        int raw = MarkAndLearn(plane.Pixels.Span);
        if (unmasked == 0)
        {
            LastChangedShare = 0;
            return Record(at, hit: false);
        }

        if (raw > unmasked * WholeFrameShare)
        {
            // A light switch, IR switching or a PTZ move: no motion, and the new picture is the background.
            LoadBackground(plane.Pixels.Span);
            _history = 0;
            LastChangedShare = (float)raw / unmasked;
            return EndIfQuiet(at);
        }

        LastChangedShare = (float)Erode() / unmasked;
        return Record(at, LastChangedShare >= MinChangedShare);
    }

    private MotionChange? Record(DateTimeOffset at, bool hit)
    {
        _history = ((_history << 1) | (hit ? 1u : 0u)) & 0b111;
        if (!Active)
        {
            if (BitOperations.PopCount(_history) >= 2)
            {
                Active = true;
                _lastHitAt = at;
                return new MotionChange(true, at);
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

    /// <summary>Marks the changed, unmasked pixels and moves the background towards the frame; returns the count marked.</summary>
    private int MarkAndLearn(ReadOnlySpan<byte> pixels)
    {
        Span<int> background = _background;
        Span<byte> changed = _changed;
        ReadOnlySpan<bool> masked = _sizedMask.Masked;
        int threshold = _threshold;
        int count = 0;
        for (int i = 0; i < background.Length; i++)
        {
            int pixel = pixels[i];
            int fixedPixel = pixel << FractionBits;
            int learned = background[i];
            int difference = Math.Abs(pixel - ((learned + (1 << (FractionBits - 1))) >> FractionBits));
            byte mark = difference > threshold && !masked[i] ? (byte)1 : (byte)0;
            changed[i] = mark;
            count += mark;
            background[i] = learned + ((fixedPixel - learned) / AlphaDivisor);
        }

        return count;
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

/// <summary>Server motion started (<paramref name="Started"/>) or ended, at the sample that decided it.</summary>
public sealed record MotionChange(bool Started, DateTimeOffset At);
