namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>A span of frames the detector had no time for: the first and last of them, and how many.</summary>
public readonly record struct ShedSpan(DateTimeOffset From, DateTimeOffset To, int Frames);

/// <summary>
/// Joins a camera's skipped frames into spans (<c>detection.recheck_skipped</c>), so a busy minute is a line or two and not hundreds of frames. It
/// holds one open span and nothing else, whatever comes: a span closes when the next frame is more than <see cref="JoinWithin"/> after it, when it
/// reaches <see cref="LongestSpan"/>, or when it has been quiet for <see cref="JoinWithin"/>. One thread at a time.
/// </summary>
public sealed class ShedCoalescer
{
    /// <summary>Skipped frames this close together are one span.</summary>
    public static readonly TimeSpan JoinWithin = TimeSpan.FromSeconds(5);

    /// <summary>The longest span: what one job of the second look reads, padding aside.</summary>
    public static readonly TimeSpan LongestSpan = TimeSpan.FromSeconds(30);

    /// <summary>The most footage read either side of a span: a PTZ camera that was away closer to it than this has its span cut on that side.</summary>
    public static readonly TimeSpan ReadAround = TimeSpan.FromSeconds(3);

    private ShedSpan? _open;

    /// <summary>A frame of <paramref name="at"/> was skipped. Returns the span this closed, if any.</summary>
    public ShedSpan? Note(DateTimeOffset at)
    {
        if (_open is not { } open)
        {
            _open = new ShedSpan(at, at, 1);
            return null;
        }

        if (at < open.To)
        {
            // Frames come in time order; one that does not is counted where the span already reaches.
            _open = open with { Frames = open.Frames + 1 };
            return null;
        }

        if (at - open.To > JoinWithin || at - open.From > LongestSpan)
        {
            _open = new ShedSpan(at, at, 1);
            return open;
        }

        _open = open with { To = at, Frames = open.Frames + 1 };
        return null;
    }

    /// <summary>The open span, closed, when nothing was skipped for <see cref="JoinWithin"/> before <paramref name="now"/>.</summary>
    public ShedSpan? Due(DateTimeOffset now) => _open is { } open && now - open.To > JoinWithin ? Flush() : null;

    /// <summary>Closes the open span and returns it.</summary>
    public ShedSpan? Flush()
    {
        ShedSpan? open = _open;
        _open = null;
        return open;
    }
}
