using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Events;

/// <summary>One row of the event log, as much of it as decides the footage it protects.</summary>
/// <param name="CameraId">The camera it is about; null for an event about the whole box.</param>
/// <param name="Source">Where it comes from, as events carry it (<c>onvif_profile_t</c>, <c>system</c>).</param>
/// <param name="Kind">What it is, within the source.</param>
/// <param name="Start">When it began.</param>
/// <param name="End">When it ended; null while it is open.</param>
/// <param name="Alert">
/// Whether its footage, when it counts, is alert footage too: today, whether its review item is an alert; on the filters' rules (F4), whether a
/// keep-footage rule's filter passed it.
/// </param>
/// <param name="EventId">The event's id, for the reader of the filters' rules; null where only the footage matters.</param>
public readonly record struct EventFootageRow(string? CameraId, string Source, string Kind, DateTimeOffset Start, DateTimeOffset? End, bool Alert = false, string? EventId = null)
{
    /// <summary>The row of an event as the log holds it.</summary>
    public static EventFootageRow From(BoxEvent boxEvent)
    {
        ArgumentNullException.ThrowIfNull(boxEvent);
        return new(boxEvent.CameraId, boxEvent.Source, boxEvent.Kind, boxEvent.StartUtc, boxEvent.EndUtc, EventId: boxEvent.Id);
    }
}

/// <summary>A protected range: both ends included.</summary>
public readonly record struct EventFootageRange(DateTimeOffset Start, DateTimeOffset End);

/// <summary>The footage one camera's counted events protect.</summary>
/// <param name="CameraId">The camera.</param>
/// <param name="Ranges">Closed ranges, sorted by start, disjoint and not touching.</param>
/// <param name="OpenFrom">Where the footage of an open event begins, kept with no end; null when no counted event is open.</param>
public sealed record CameraEventFootage(string CameraId, IReadOnlyList<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)
{
    /// <summary>The part of the footage that alerts protect, in the same form as <see cref="Ranges"/>; empty when none.</summary>
    public IReadOnlyList<EventFootageRange> AlertRanges { get; init; } = [];

    /// <summary>Where the footage of an open alert begins, kept with no end; null when no alert is open.</summary>
    public DateTimeOffset? AlertOpenFrom { get; init; }
}

/// <summary>The whole protected set for the media core.</summary>
/// <param name="Cameras">One entry per camera with protected footage, in ordinal order of camera id.</param>
/// <param name="Coarsened">True when the cap merged ranges across gaps to fit.</param>
public sealed record EventFootageSet(IReadOnlyList<CameraEventFootage> Cameras, bool Coarsened)
{
    /// <summary>The number of ranges over all cameras, an open start counted as one, as the media core counts them.</summary>
    public int RangeCount => Cameras.Sum(camera =>
        camera.Ranges.Count + (camera.OpenFrom is null ? 0 : 1) + camera.AlertRanges.Count + (camera.AlertOpenFrom is null ? 0 : 1));
}

/// <summary>
/// Which footage the counted events protect: per camera, the union of <c>[start − pre-roll, end + post-roll]</c> of every event that
/// counts on that camera (whose footage a keep-footage rule keeps), merged where ranges overlap or touch.
/// Pure: no clock, no store.
/// </summary>
public static class EventFootage
{
    /// <summary>
    /// The most ranges in one set, an open start counted as one: packed, about 1.2 MB, under gRPC's 4 MB. The media core refuses a
    /// larger set; its own copy is <c>CoreRules.MaxEventFootageRanges</c> (this pure project references no contract).
    /// </summary>
    public const int MaxRanges = 100_000;

    /// <summary>How far past a camera's footage horizon an ended event still protects, for the clocks and the cadence.</summary>
    public static readonly TimeSpan WindowSlack = TimeSpan.FromDays(1);

    /// <summary>
    /// How long after its end a counted event's footage can still be protected by the camera's event mode, so how long
    /// the event log must keep its row: off, not at all (zero); in days mode the event days of the streams it keeps; a share under the
    /// days strategy no longer than the total days, and under the space strategy as long as the age limit, or without one not past the
    /// event log days (zero): the share is the built-in default, and its rows follow <c>logs.event_days</c> as they
    /// did while the default was off. A camera in Events only keeps the row as long as its footage can be there (<see cref="Horizon"/>), whatever the mode,
    /// and so does a camera in days mode under the space strategy with a regular cap (<c>retention.cap_regular_hq</c>,
    /// <c>cap_regular_lq</c>): there the media core's event cell is the age limit or no age, so without its row the footage would be
    /// regular footage, which the cap deletes sooner.
    /// </summary>
    public static TimeSpan? Protection(EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // Events only: a kept event's footage is all that outlives the hold window, so its row lives as long as the footage can.
        if (settings.Mode == RecordingMode.EventsOnly)
        {
            return Horizon(settings);
        }

        return settings.RetentionEventMode switch
        {
            // Under the space strategy the event cell is the age limit, not the event days: past them, a regular cap would delete
            // footage the row no longer marks as an event's.
            RetentionEventMode.Days when settings.RetentionStrategy == RetentionStrategy.Space
                && (settings.RetentionCapRegularHq is not null || settings.RetentionCapRegularLq is not null) => Horizon(settings),
            RetentionEventMode.Days => TimeSpan.FromDays(settings.EventProtectionDays ?? 0),

            // A share keeps nothing past the days; under the space strategy the age limit bounds it, and without one the event log days.
            RetentionEventMode.Share => settings.RetentionStrategy == RetentionStrategy.Days ? TimeSpan.FromDays(settings.RetentionTotalDays) : Horizon(settings) ?? TimeSpan.Zero,
            _ => TimeSpan.Zero,
        };
    }

    /// <summary>
    /// How far back a camera's footage can reach: under the days strategy the larger of the total days and, in the event days mode, the
    /// event days (a share keeps nothing past the total days); under the space strategy the most days when set. Null is no bound, and
    /// then the host's query has no bound either.
    /// </summary>
    public static TimeSpan? Horizon(EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.RetentionStrategy == RetentionStrategy.Days
            ? TimeSpan.FromDays(Math.Max(settings.RetentionTotalDays, settings.EventProtectionDays ?? 0))
            : settings.RetentionMaxDays is int maxDays ? TimeSpan.FromDays(maxDays) : null;
    }

    /// <summary>
    /// The protected set. An event counts when its camera is stored and <paramref name="keeps"/> keeps it (F8 item 7: a keep-footage rule's
    /// filter passed it, or it counted in the retired <c>events.counted</c> before the conversion; null keeps every row given); an event of
    /// the box (no camera) never does. Ended events whose <c>end + post-roll</c> is older than the camera's
    /// <see cref="Horizon"/> plus <see cref="WindowSlack"/> are left out; open events are always kept. An open event protects
    /// from <c>start − pre-roll</c> with no end and swallows every closed range that ends at or after that. Over
    /// <paramref name="maxRanges"/> ranges (an open start counts as one), the smallest closed gaps are merged first (across all cameras) until the set fits,
    /// which keeps more footage, never less; it cannot go below one range per camera.
    /// </summary>
    public static EventFootageSet Protect(
        IEnumerable<EventFootageRow> events,
        Func<string, EffectiveSettings> settingsOf,
        IReadOnlySet<string> storedCameras,
        DateTimeOffset now,
        int maxRanges = MaxRanges,
        Func<EventFootageRow, bool>? keeps = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settingsOf);
        ArgumentNullException.ThrowIfNull(storedCameras);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRanges, 1);

        var cameras = new Dictionary<string, CameraWindow>(StringComparer.Ordinal);
        var closed = new List<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>();
        var openFrom = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var alertClosed = new List<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>();
        var alertOpenFrom = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        foreach (EventFootageRow row in events)
        {
            if (row.CameraId is not string cameraId || !storedCameras.Contains(cameraId))
            {
                continue;
            }

            if (!cameras.TryGetValue(cameraId, out CameraWindow window))
            {
                EffectiveSettings settings = settingsOf(cameraId);
                TimeSpan? horizon = Horizon(settings);
                window = new(settings, horizon is TimeSpan reach ? now - reach - WindowSlack : null);
                cameras.Add(cameraId, window);
            }

            // The box's own events (a camera offline, storage) never keep footage; they have no source a camera event or our detector has.
            if (!EventSourceNames.TryParse(row.Source, out _) || keeps is not null && !keeps(row))
            {
                continue;
            }

            DateTimeOffset start = row.Start - window.Settings.PreRoll;
            if (row.End is not DateTimeOffset rowEnd)
            {
                Open(openFrom, cameraId, start);
                if (row.Alert)
                {
                    Open(alertOpenFrom, cameraId, start);
                }

                continue;
            }

            DateTimeOffset end = rowEnd + window.Settings.PostRoll;
            if (window.KeepSince is DateTimeOffset keepSince && end < keepSince)
            {
                continue;
            }

            closed.Add((cameraId, start, end < start ? start : end));
            if (row.Alert)
            {
                alertClosed.Add((cameraId, start, end < start ? start : end));
            }
        }

        // Alert footage is a part of the event footage, sent beside it. Both count toward the cap: the alerts take at most half of
        // it, coarsened first if they need more, and the events the rest. Coarsening only ever keeps more.
        List<(string CameraId, List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)> alerts = Merge(alertClosed, alertOpenFrom);
        bool coarsened = alerts.Count > 0 && Coarsen(alerts, Math.Max(1, maxRanges / 2));
        int alertCount = alerts.Sum(camera => camera.Ranges.Count + (camera.OpenFrom is null ? 0 : 1));
        List<(string CameraId, List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)> merged = Merge(closed, openFrom);
        coarsened |= Coarsen(merged, Math.Max(1, maxRanges - alertCount));
        Dictionary<string, (List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)> alertsOf =
            alerts.ToDictionary(camera => camera.CameraId, camera => (camera.Ranges, camera.OpenFrom), StringComparer.Ordinal);
        return new(
            merged.Select(camera => alertsOf.TryGetValue(camera.CameraId, out (List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom) alert)
                ? new CameraEventFootage(camera.CameraId, camera.Ranges, camera.OpenFrom) { AlertRanges = alert.Ranges, AlertOpenFrom = alert.OpenFrom }
                : new CameraEventFootage(camera.CameraId, camera.Ranges, camera.OpenFrom)).ToList(),
            coarsened);
    }

    private static void Open(Dictionary<string, DateTimeOffset> openFrom, string cameraId, DateTimeOffset start)
    {
        if (!openFrom.TryGetValue(cameraId, out DateTimeOffset earliest) || start < earliest)
        {
            openFrom[cameraId] = start;
        }
    }

    /// <summary>
    /// The oldest raw event end the host must read for this camera: <c>end + post-roll</c> at the window's edge. Null is no bound.
    /// The host queries from the earliest over its cameras, or without a bound when any camera has none.
    /// </summary>
    public static DateTimeOffset? OldestEnd(EffectiveSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Horizon(settings) is TimeSpan horizon ? now - horizon - WindowSlack - settings.PostRoll : null;
    }

    private static List<(string CameraId, List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)> Merge(
        List<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> closed,
        Dictionary<string, DateTimeOffset> openFrom)
    {
        closed.Sort(static (left, right) =>
        {
            int order = string.CompareOrdinal(left.CameraId, right.CameraId);
            if (order == 0)
            {
                order = left.Start.CompareTo(right.Start);
            }

            return order == 0 ? left.End.CompareTo(right.End) : order;
        });

        var byCamera = new Dictionary<string, List<EventFootageRange>>(StringComparer.Ordinal);
        List<EventFootageRange>? ranges = null;
        string? current = null;
        foreach ((string cameraId, DateTimeOffset start, DateTimeOffset end) in closed)
        {
            if (!string.Equals(cameraId, current, StringComparison.Ordinal))
            {
                current = cameraId;
                ranges = [];
                byCamera.Add(cameraId, ranges);
            }

            if (ranges!.Count > 0 && start <= ranges[^1].End)
            {
                if (end > ranges[^1].End)
                {
                    ranges[^1] = ranges[^1] with { End = end };
                }

                continue;
            }

            ranges.Add(new(start, end));
        }

        var result = new List<(string CameraId, List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)>();
        foreach (string cameraId in byCamera.Keys.Union(openFrom.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            List<EventFootageRange> cameraRanges = byCamera.TryGetValue(cameraId, out List<EventFootageRange>? found) ? found : [];
            DateTimeOffset? open = null;
            if (openFrom.TryGetValue(cameraId, out DateTimeOffset from))
            {
                while (cameraRanges.Count > 0 && cameraRanges[^1].End >= from)
                {
                    if (cameraRanges[^1].Start < from)
                    {
                        from = cameraRanges[^1].Start;
                    }

                    cameraRanges.RemoveAt(cameraRanges.Count - 1);
                }

                open = from;
            }

            result.Add((cameraId, cameraRanges, open));
        }

        return result;
    }

    private static bool Coarsen(List<(string CameraId, List<EventFootageRange> Ranges, DateTimeOffset? OpenFrom)> cameras, int maxRanges)
    {
        // An open start counts as a range, as the media core counts it (CoreRules.MaxEventFootageRanges).
        int total = cameras.Sum(camera => camera.Ranges.Count + (camera.OpenFrom is null ? 0 : 1));
        if (total <= maxRanges)
        {
            return false;
        }

        // Each gap merged removes exactly one range, whatever its neighbours do, so the smallest gaps can be picked up front.
        var gaps = new List<(TimeSpan Length, int Camera, int Index)>(total);
        for (int camera = 0; camera < cameras.Count; camera++)
        {
            List<EventFootageRange> ranges = cameras[camera].Ranges;
            for (int index = 1; index < ranges.Count; index++)
            {
                gaps.Add((ranges[index].Start - ranges[index - 1].End, camera, index));
            }
        }

        // Cameras are in ordinal order and gaps in start order, so (length, camera, index) breaks ties deterministically.
        gaps.Sort();
        int merges = Math.Min(total - maxRanges, gaps.Count);
        var joined = new HashSet<(int Camera, int Index)>();
        for (int gap = 0; gap < merges; gap++)
        {
            joined.Add((gaps[gap].Camera, gaps[gap].Index));
        }

        for (int camera = 0; camera < cameras.Count; camera++)
        {
            List<EventFootageRange> ranges = cameras[camera].Ranges;
            var kept = new List<EventFootageRange>(ranges.Count);
            for (int index = 0; index < ranges.Count; index++)
            {
                if (index > 0 && joined.Contains((camera, index)))
                {
                    kept[^1] = kept[^1] with { End = ranges[index].End };
                }
                else
                {
                    kept.Add(ranges[index]);
                }
            }

            cameras[camera] = (cameras[camera].CameraId, kept, cameras[camera].OpenFrom);
        }

        return merges > 0;
    }

    private readonly record struct CameraWindow(EffectiveSettings Settings, DateTimeOffset? KeepSince);
}
