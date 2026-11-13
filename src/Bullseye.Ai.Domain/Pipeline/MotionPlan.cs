namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// One stretch of the image motion a PTZ command should cause (1k D2, D4), on the frames' own timeline (<see cref="AnalysisFrame"/>'s
/// time, the camera's clock corrected by its offset): from <see cref="From"/> to <see cref="To"/> every box moves by
/// <see cref="DxPerS"/> and <see cref="DyPerS"/> (fractions of the frame per second, the motion of the picture, not of the camera),
/// and its size grows by <see cref="ScalePerS"/>, a rate of the logarithm of the size: over t seconds the size is multiplied by
/// exp(ScalePerS × t), so 0 means no zoom.
/// </summary>
public readonly record struct MotionSegment(DateTimeOffset From, DateTimeOffset To, float DxPerS, float DyPerS, float ScalePerS = 0f);

/// <summary>What a stretch of time moves a box by: <see cref="Dx"/> and <see cref="Dy"/> in fractions of the frame, the size times <see cref="Scale"/>.</summary>
public readonly record struct MotionShift(float Dx, float Dy, float Scale)
{
    public static MotionShift None { get; } = new(0f, 0f, 1f);

    public bool IsNone => Dx == 0f && Dy == 0f && Scale == 1f;
}

/// <summary>
/// The expected image motion of autotrack's own commands (1k D4), from the control host. A new set of segments replaces
/// what was planned from its first segment's start on (a new command supersedes the rest of the one before), and segments wholly
/// before a time the pipeline has stepped past are dropped. Segments are expected to start in the future: motion before the last
/// detector step is not applied. The pipeline clears the plan when its tracks end (a move that is not ours, new settings, the feed's
/// end). Not thread-safe: one per camera, on its pipeline's thread.
/// </summary>
public sealed class MotionPlan
{
    /// <summary>The largest zoom rate a segment may have, either way, in the log of the size per second: about 55 times a second, far past any camera.</summary>
    public const float MaxScalePerS = 4f;

    /// <summary>The largest zoom one stretch can add up to, either way, in the log of the size: 8 times.</summary>
    private static readonly double MaxLogScale = Math.Log(8);

    private readonly List<MotionSegment> _segments = [];

    /// <summary>The segments held now, in time order.</summary>
    public IReadOnlyList<MotionSegment> Segments => _segments;

    /// <summary>
    /// Takes <paramref name="segments"/> in place of what was planned from the earliest of their starts on: a segment held that runs past
    /// that start is cut there. No segments changes nothing; segments <see cref="Check"/> refuses are refused.
    /// </summary>
    public void Set(IReadOnlyList<MotionSegment> segments)
    {
        Check(segments);
        if (segments.Count == 0)
        {
            return;
        }

        DateTimeOffset from = DateTimeOffset.MaxValue;
        foreach (MotionSegment segment in segments)
        {
            from = segment.From < from ? segment.From : from;
        }

        int kept = 0;
        for (int i = 0; i < _segments.Count; i++)
        {
            MotionSegment held = _segments[i];
            if (held.From >= from)
            {
                continue;
            }

            _segments[kept++] = held.To > from ? held with { To = from } : held;
        }

        _segments.RemoveRange(kept, _segments.Count - kept);
        _segments.AddRange(segments);
        _segments.Sort(static (a, b) => a.From.CompareTo(b.From));
    }

    /// <summary>
    /// Refuses, with <see cref="ArgumentException"/>, segments <see cref="Set"/> cannot take: one that ends before it starts, a speed that is
    /// not a number, or a zoom rate past <see cref="MaxScalePerS"/>. Where segments come in (the AI host's <c>SetPtzMotion</c>) they are
    /// checked by it, so the pipeline's thread never meets a bad one.
    /// </summary>
    public static void Check(IReadOnlyList<MotionSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        foreach (MotionSegment segment in segments)
        {
            if (segment.To < segment.From)
            {
                throw new ArgumentException("A motion segment cannot end before it starts.", nameof(segments));
            }

            if (!float.IsFinite(segment.DxPerS) || !float.IsFinite(segment.DyPerS) || !float.IsFinite(segment.ScalePerS))
            {
                throw new ArgumentException("A motion segment's speeds must be finite numbers.", nameof(segments));
            }

            if (Math.Abs(segment.ScalePerS) > MaxScalePerS)
            {
                throw new ArgumentException("A motion segment's zoom rate is beyond what a camera can do.", nameof(segments));
            }
        }
    }

    /// <summary>Drops every segment.</summary>
    public void Clear() => _segments.Clear();

    /// <summary>Drops the segments that end at or before <paramref name="at"/>: no later step can need them.</summary>
    public void DropBefore(DateTimeOffset at)
    {
        // A loop, not RemoveAll: a lambda over at would allocate at every detector step.
        int kept = 0;
        for (int i = 0; i < _segments.Count; i++)
        {
            if (_segments[i].To > at)
            {
                _segments[kept++] = _segments[i];
            }
        }

        _segments.RemoveRange(kept, _segments.Count - kept);
    }

    /// <summary>
    /// The motion from <paramref name="from"/> to <paramref name="to"/>: each segment's speeds times the seconds it overlaps that stretch,
    /// so a stretch that covers part of a segment gets that part's share. None for a stretch that does not go forward.
    /// </summary>
    public MotionShift Integral(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from || _segments.Count == 0)
        {
            return MotionShift.None;
        }

        double dx = 0, dy = 0, logScale = 0;
        foreach (MotionSegment segment in _segments)
        {
            DateTimeOffset start = segment.From > from ? segment.From : from;
            DateTimeOffset end = segment.To < to ? segment.To : to;
            if (end <= start)
            {
                continue;
            }

            double seconds = (end - start).TotalSeconds;
            dx += segment.DxPerS * seconds;
            dy += segment.DyPerS * seconds;
            logScale += segment.ScalePerS * seconds;
        }

        return new MotionShift((float)dx, (float)dy, (float)Math.Exp(Math.Clamp(logScale, -MaxLogScale, MaxLogScale)));
    }
}
