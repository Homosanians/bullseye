using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// Keeps the measured rates of the space strategy steady, so that budgets do not flap with every pass.
/// A rate is the last week of a stream's writing (<see cref="StreamFigure.BytesWindow"/> over
/// <see cref="StreamFigure.SpanWindow"/>); this recomputes it once per <see cref="Refresh"/> and hands the same figures
/// back in between. A stream met for the first time is measured at once, so that a new camera gets a budget; it then
/// keeps that measurement until the next refresh too. What the figures say about the footage itself (used bytes, oldest,
/// newest) is always the fresh figure: only the rate is held. Not thread-safe; one pass at a time uses it.
/// </summary>
public sealed class RateSmoother(TimeSpan? refresh = null)
{
    /// <summary>How long a measured rate is kept.</summary>
    public TimeSpan Refresh { get; } = refresh ?? TimeSpan.FromHours(1);

    private readonly Dictionary<(string, StreamRole), (long Bytes, TimeSpan Span, TimeSpan Covered, DateTimeOffset At)> _held = [];
    private DateTimeOffset? _at;

    /// <summary>
    /// Whether <see cref="Apply"/> at <paramref name="now"/> hands back the stream's held rate: then the caller need not measure its
    /// window, a week of rows, at all.
    /// </summary>
    public bool Holds(DateTimeOffset now, string cameraId, StreamRole stream) =>
        _at is { } at && now >= at && now - at < Refresh && _held.ContainsKey((cameraId, stream));

    /// <summary>When the stream's held rate was measured: what is set against it is counted up to then. Null when none is held.</summary>
    public DateTimeOffset? MeasuredAt(string cameraId, StreamRole stream) => _held.TryGetValue((cameraId, stream), out var rate) ? rate.At : null;

    /// <summary>The fresh figures with their rates replaced by the held ones.</summary>
    public IReadOnlyList<StreamFigure> Apply(DateTimeOffset now, IReadOnlyList<StreamFigure> fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);

        // The clock going back is treated like the time being up: nothing held can be trusted.
        if (_at is not { } at || now - at >= Refresh || now < at)
        {
            _held.Clear();
            _at = now;
        }

        var result = new List<StreamFigure>(fresh.Count);
        foreach (StreamFigure figure in fresh)
        {
            (string, StreamRole) key = (figure.CameraId, figure.Stream);
            if (!_held.TryGetValue(key, out (long Bytes, TimeSpan Span, TimeSpan Covered, DateTimeOffset At) rate))
            {
                rate = (figure.BytesWindow, figure.SpanWindow, figure.CoveredWindow, now);
                _held[key] = rate;
            }

            result.Add(figure with { BytesWindow = rate.Bytes, SpanWindow = rate.Span, CoveredWindow = rate.Covered });
        }

        return result;
    }
}
