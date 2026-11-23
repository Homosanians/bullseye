using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Health;

/// <summary>One stretch of a camera's health strip: <c>recording</c>, <c>low_quality</c>, <c>down</c>, <c>flapping</c> or <c>gap</c>.</summary>
public sealed record HealthSpan(DateTimeOffset From, DateTimeOffset To, string State);

/// <summary>
/// A camera's health over a range: its spans, oldest first, how much of the time it recorded or could have (null for a camera set to
/// record nothing), how many times its streams dropped, and the minutes of expected footage it lost.
/// </summary>
public sealed record CameraHealthSummary(IReadOnlyList<HealthSpan> Spans, double? AvailabilityPercent, int Drops, int MinutesLost);

/// <summary>A camera's health strip, from its coverage and its health events.</summary>
public static class HealthSpans
{
    public const string Recording = "recording";
    public const string LowQuality = "low_quality";
    public const string Down = "down";
    public const string Flapping = "flapping";
    public const string Gap = "gap";

    /// <summary>
    /// The camera's strip over <paramref name="from"/> to <paramref name="to"/>, starting no earlier than <paramref name="createdUtc"/>:
    /// <list type="bullet">
    /// <item><b>Spans:</b> <c>down</c> under <c>camera_offline</c> and <c>camera_stream_down</c>, <c>flapping</c> under
    /// <c>camera_stream_flapping</c>; then, for a camera that records always, <c>gap</c> where no recorded stream has footage and
    /// <c>low_quality</c> where the sub stream has footage and a recorded main has none (or, recording on events, where
    /// <c>recording_degraded</c> was open); <c>recording</c> otherwise. The first that holds wins, in that order.</item>
    /// <item><b>Availability:</b> recording always, the time a recorded stream has footage; on events, the time the camera was not offline
    /// and had its recorded stream (gaps between events are normal); never, null. Expected downtime (before the camera existed, a mode of
    /// never) is left out.</item>
    /// <item><b>Drops:</b> the sum of the events' counts; <b>minutes lost:</b> the gaps (always) or the events' lost seconds (on events).</item>
    /// </list>
    /// With <paramref name="keptSince"/> (each stream's oldest footage still kept), a camera that records always is measured only from the
    /// oldest footage of a recorded stream, and the main stream is not missed before its own oldest footage: what retention removed was
    /// recorded.
    /// An event still open ends where it cleared (<see cref="HealthData.ClearedAt"/>), or at <paramref name="to"/>.
    /// </summary>
    public static CameraHealthSummary Build(
        DateTimeOffset from,
        DateTimeOffset to,
        RecordingMode mode,
        RecordedStreams streams,
        IReadOnlyList<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)> coverage,
        IReadOnlyList<BoxEvent> healthEvents,
        DateTimeOffset? createdUtc = null,
        IReadOnlyDictionary<StreamRole, DateTimeOffset>? keptSince = null)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        ArgumentNullException.ThrowIfNull(healthEvents);
        if (createdUtc is { } created && created > from)
        {
            from = created;
        }

        bool mainRecorded = streams.Includes(StreamRole.Main);
        bool subRecorded = streams.Includes(StreamRole.Sub);
        DateTimeOffset? mainKeptSince = keptSince is not null && keptSince.TryGetValue(StreamRole.Main, out DateTimeOffset mainOldest) ? mainOldest : null;
        if (mode == RecordingMode.Always && keptSince is not null)
        {
            // Footage older than the oldest kept was recorded and removed by retention: it is no gap, and the strip starts there.
            var oldest = keptSince.Where(kept => streams.Includes(kept.Key)).Select(kept => kept.Value).ToList();
            if (oldest.Count > 0 && oldest.Min() > from)
            {
                from = oldest.Min();
            }
        }

        if (mode == RecordingMode.Never || to <= from)
        {
            return new CameraHealthSummary([], null, 0, 0);
        }

        var events = healthEvents.Select(e => (Event: e, From: Max(e.StartUtc, from), To: Min(EndOf(e, to), to))).Where(item => item.To > item.From).ToList();
        int drops = events.Where(item => item.Event.Kind != SystemEventKinds.RecordingGaps).Sum(item => CountOf(item.Event));

        List<(DateTimeOffset, DateTimeOffset)> down = Union(events.Where(item => item.Event.Kind is SystemEventKinds.CameraOffline or SystemEventKinds.CameraStreamDown).Select(item => (item.From, item.To)));
        List<(DateTimeOffset, DateTimeOffset)> flapping = Union(events.Where(item => item.Event.Kind == SystemEventKinds.CameraStreamFlapping).Select(item => (item.From, item.To)));
        List<(DateTimeOffset, DateTimeOffset)> degraded = Union(events.Where(item => item.Event.Kind == SystemEventKinds.RecordingDegraded).Select(item => (item.From, item.To)));
        List<(DateTimeOffset, DateTimeOffset)> main = Union(RangesOf(coverage, StreamRole.Main, from, to));
        List<(DateTimeOffset, DateTimeOffset)> sub = Union(RangesOf(coverage, StreamRole.Sub, from, to));
        bool always = mode == RecordingMode.Always;

        var cuts = new SortedSet<DateTimeOffset> { from, to };
        foreach ((DateTimeOffset a, DateTimeOffset b) in down.Concat(flapping).Concat(degraded).Concat(main).Concat(sub))
        {
            cuts.Add(a);
            cuts.Add(b);
        }

        var spans = new List<HealthSpan>();
        TimeSpan gapTime = TimeSpan.Zero;
        DateTimeOffset[] points = [.. cuts];
        for (int i = 0; i + 1 < points.Length; i++)
        {
            DateTimeOffset a = points[i];
            DateTimeOffset b = points[i + 1];
            bool hasMain = Holds(main, a);
            bool hasSub = Holds(sub, a);
            bool recorded = (mainRecorded && hasMain) || (subRecorded && hasSub);
            if (always && !recorded)
            {
                gapTime += b - a;
            }

            string state = Holds(down, a) ? Down
                : Holds(flapping, a) ? Flapping
                : always && !recorded ? Gap
                : (always && mainRecorded && !hasMain && hasSub && !(mainKeptSince > a)) || (!always && Holds(degraded, a)) ? LowQuality
                : Recording;
            if (spans.Count > 0 && spans[^1].State == state && spans[^1].To == a)
            {
                spans[^1] = spans[^1] with { To = b };
            }
            else
            {
                spans.Add(new HealthSpan(a, b, state));
            }
        }

        double range = (to - from).TotalMilliseconds;
        if (always)
        {
            return new CameraHealthSummary(spans, Percent(range - gapTime.TotalMilliseconds, range), drops, (int)Math.Round(gapTime.TotalMinutes));
        }

        // On events: the time the camera could not have recorded, offline or with its recorded stream down.
        List<(DateTimeOffset, DateTimeOffset)> unable = Union(events
            .Where(item => item.Event.Kind == SystemEventKinds.CameraOffline || (item.Event.Kind == SystemEventKinds.CameraStreamDown && item.Event.Severity == EventSeverity.Error))
            .Select(item => (item.From, item.To)));
        double unableMs = unable.Sum(item => (item.Item2 - item.Item1).TotalMilliseconds);
        long lostSeconds = events.Sum(item => LostSecondsOf(item.Event));
        return new CameraHealthSummary(spans, Percent(range - unableMs, range), drops, (int)Math.Round(lostSeconds / 60.0));
    }

    /// <summary>
    /// The ranges with the newest reaching <paramref name="now"/> when it ends within <paramref name="slack"/> of it: the fragment being
    /// written is in no index until it ends, so a stream that records now is shown recording up to now.
    /// </summary>
    public static IReadOnlyList<(DateTimeOffset, DateTimeOffset)> ReachNow(IReadOnlyList<(DateTimeOffset, DateTimeOffset)> ranges, DateTimeOffset now, TimeSpan slack)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        if (ranges.Count == 0)
        {
            return ranges;
        }

        (DateTimeOffset start, DateTimeOffset end) = ranges[^1];
        if (end >= now || now - end > slack)
        {
            return ranges;
        }

        return [.. ranges.Take(ranges.Count - 1), (start, now)];
    }

    /// <summary>Where an event ends for the strip: its end, where it cleared while it waits out its merge window, else <paramref name="to"/>.</summary>
    private static DateTimeOffset EndOf(BoxEvent e, DateTimeOffset to)
    {
        if (e.EndUtc is { } end)
        {
            return end;
        }

        return long.TryParse(e.Data.GetValueOrDefault(HealthData.ClearedAt), NumberStyles.Integer, CultureInfo.InvariantCulture, out long cleared)
            ? DateTimeOffset.FromUnixTimeMilliseconds(cleared)
            : to;
    }

    private static int CountOf(BoxEvent e) =>
        int.TryParse(e.Data.GetValueOrDefault(HealthData.Count), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0 ? count : 1;

    private static long LostSecondsOf(BoxEvent e) =>
        long.TryParse(e.Data.GetValueOrDefault(HealthData.LostSeconds), NumberStyles.Integer, CultureInfo.InvariantCulture, out long lost) && lost > 0 ? lost : 0;

    private static double Percent(double part, double whole) => whole <= 0 ? 100 : Math.Clamp(part / whole * 100, 0, 100);

    private static IEnumerable<(DateTimeOffset, DateTimeOffset)> RangesOf(
        IReadOnlyList<(StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges)> coverage, StreamRole role, DateTimeOffset from, DateTimeOffset to) =>
        coverage.Where(stream => stream.Role == role)
            .SelectMany(stream => stream.Ranges)
            .Select(range => (Max(range.Item1, from), Min(range.Item2, to)))
            .Where(range => range.Item2 > range.Item1);

    private static List<(DateTimeOffset, DateTimeOffset)> Union(IEnumerable<(DateTimeOffset, DateTimeOffset)> ranges)
    {
        var merged = new List<(DateTimeOffset, DateTimeOffset)>();
        foreach ((DateTimeOffset a, DateTimeOffset b) in ranges.OrderBy(range => range.Item1))
        {
            if (merged.Count > 0 && a <= merged[^1].Item2)
            {
                merged[^1] = (merged[^1].Item1, Max(merged[^1].Item2, b));
            }
            else
            {
                merged.Add((a, b));
            }
        }

        return merged;
    }

    private static bool Holds(List<(DateTimeOffset, DateTimeOffset)> ranges, DateTimeOffset at) => ranges.Exists(range => range.Item1 <= at && at < range.Item2);

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
