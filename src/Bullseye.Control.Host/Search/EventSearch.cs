using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Search;

/// <summary>What a result says about the camera's analytics: read from the event's data under these exact keys.</summary>
public sealed record EventDetailsModel(string? Rule, string? ObjectClass, double? Confidence, string? TimeSource)
{
    /// <summary>
    /// Add-only: the tracked object the event is about, as its data names it (<c>objectId</c>: a module's read event, one per
    /// track), so a module can show what it read of it; left out for none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ObjectId { get; init; }

    /// <summary>
    /// Add-only: the object whose best frame is kept, to stand in for footage that is not there; left out when none is kept and for a
    /// camera whose recordings the viewer may not see.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? KeptPictureOf { get; init; }

    /// <summary>Add-only: true when a second look at frames the detector had no time for found it (<c>detection.recheck_skipped</c>); left out otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? FoundLater { get; init; }
}

/// <summary>
/// One result: the event as the event list gives it, its details, and whether footage of it may exist (<see cref="FootageStates"/>).
/// <paramref name="PreRollMs"/> and <paramref name="PostRollMs"/>: the camera's effective pre-roll and post-roll, the clip
/// window the event player shows round the event; absent for an event of no camera.
/// </summary>
public sealed record EventHitModel(
    BoxEventModel Event,
    EventDetailsModel Details,
    string Footage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PreRollMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PostRollMs = null);

/// <summary>The number of results, up to <see cref="EventFilter.CountCap"/>; <paramref name="More"/> when there are more than that.</summary>
public sealed record SearchTotal(int Count, bool More);

/// <summary>The answer of a search. <paramref name="Next"/> is the id to give as <c>before</c>; <paramref name="Total"/> is given on the first page only.</summary>
public sealed record EventSearchResult(IReadOnlyList<EventHitModel> Items, string? Next, SearchTotal? Total, TimeSpan Took);

/// <summary>The footage states of a result, as the contract spells them.</summary>
public static class FootageStates
{
    public const string Available = "available";
    public const string Expired = "expired";
    public const string NotAllowed = "not-allowed";
    public const string Unknown = "unknown";
}

/// <summary>The instruments of search, on the control host's one meter. No tag is ever a filter value or a user.</summary>
public sealed class SearchMeasurements
{
    public SearchMeasurements(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        Duration = meter.CreateHistogram<double>("bullseye.search.events.duration", "ms", "How long an event search took.");
        OpenCapped = meter.CreateCounter<long>("bullseye.search.events.open_capped", "{search}", "Event searches whose read of open events stopped at its cap.");
        Fallback = meter.CreateCounter<long>("bullseye.search.events.fallback", "{search}", "Event searches planned with more than 256 lanes, which read the camera list in SQL instead.");
        GuardDropped = meter.CreateCounter<long>("bullseye.search.events.guard_dropped", "{event}", "Rows the visibility rule dropped after the lanes read them. It must stay 0.");
    }

    public Histogram<double> Duration { get; }

    public Counter<long> OpenCapped { get; }

    public Counter<long> Fallback { get; }

    public Counter<long> GuardDropped { get; }
}

/// <summary>
/// Event search: the lanes over the log, the open events, the visibility rule, the capped count
/// and the footage state. It only reads.
/// </summary>
public sealed class EventSearch(EventSearchStore store, ObjectStore objects, FootageExtents extents, TimeProvider time, SearchMeasurements measurements)
{
    /// <summary>How far before `from` the closed-event lanes start.</summary>
    public static readonly TimeSpan ClosedLookBack = TimeSpan.FromHours(24);

    /// <summary>The most open events one search reads.</summary>
    public const int OpenCap = 1000;

    /// <summary>The most cameras one search writes into its SQL.</summary>
    public const int MaxCameraList = 4096;

    public async Task<EventSearchResult> RunAsync(Principal viewer, EventFilter filter, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(filter);
        long started = time.GetTimestamp();
        bool admin = viewer.User.Role == Role.Admin;
        bool camerasAsked = filter.Cameras.Count > 0;

        // 1. Cameras: an admin's are the asked ones or any; anyone else's are those of the log they may see, narrowed to the asked ones.
        IReadOnlyList<string>? cameras;
        bool unboundedCameras = false;
        if (admin)
        {
            cameras = camerasAsked ? filter.Cameras : null;
        }
        else
        {
            IEnumerable<string> visible = store.Cameras().Where(camera => AccessControl.Decide(viewer, AccessAction.ViewEvents, camera).Allowed);
            if (camerasAsked)
            {
                HashSet<string> asked = new(filter.Cameras, StringComparer.Ordinal);
                visible = visible.Where(asked.Contains);
            }

            cameras = [.. visible];

            // Bound the camera list that goes into SQL (SQLite allows 32,766 values in a statement): a log with more cameras than this
            // reads every camera and leaves the visibility rule to the guard. The count is then left out of the answer.
            if (cameras.Count > MaxCameraList)
            {
                cameras = null;
                unboundedCameras = true;
            }
        }

        // 2. Types: the asked pairs, and every kind of each asked source. Null for neither. Search finds detections only: the
        // server's own events and a camera's status reports (a restart, its processor load) are kept in the log for Logs and the
        // alerts, and never searched (EventClasses.IsSearched). An asked one is dropped as if it had not been asked, so that an
        // old address that names one searches what is left of it.
        IReadOnlyList<EventType>? types = null;
        List<EventType> askedTypes = [.. filter.Types.Where(type => EventClasses.IsSearched(type.Source, type.Kind))];
        List<string> askedSources = [.. filter.Sources.Where(source => source != EventSources.System).Distinct(StringComparer.Ordinal)];
        if (askedTypes.Count > 0 || askedSources.Count > 0)
        {
            List<EventType> expanded = [];
            HashSet<EventType> seen = [];
            foreach (EventType type in askedTypes)
            {
                if (seen.Add(type))
                {
                    expanded.Add(type);
                }
            }

            foreach (string source in askedSources)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (string kind in store.KindsOf(source))
                {
                    var type = new EventType(source, kind);
                    if (EventClasses.IsSearched(source, kind) && seen.Add(type))
                    {
                        expanded.Add(type);
                    }
                }
            }

            types = expanded;
        }
        else
        {
            // Nothing asked for: every detection. Left as "any type" when the log holds nothing else.
            List<EventType> wanted = [];
            bool left = false;
            foreach (string source in store.Sources())
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (string kind in store.KindsOf(source))
                {
                    if (!EventClasses.IsSearched(source, kind))
                    {
                        left = true;
                    }
                    else
                    {
                        wanted.Add(new EventType(source, kind));
                    }
                }
            }

            if (left)
            {
                types = wanted;
            }
        }

        // 3. No lane about no camera: the one such event everyone sees (the recorder not answering) is the server's own, which
        // search never finds.
        // 4. The lanes. Over 256, the camera dimension moves into SQL.
        IReadOnlyList<string>? cameraIn = null;
        IReadOnlyList<Lane>? lanes = LanePlan.Plan(cameras, types);
        if (lanes is null)
        {
            measurements.Fallback.Add(1);
            cameraIn = cameras;
            lanes = LanePlan.Plan(null, types) ?? PerType(types!);
        }

        // 5. Read.
        string lower = filter.From is { } from ? EventIds.Prefix(from - ClosedLookBack) : string.Empty;
        long? fromMs = filter.From?.ToUnixTimeMilliseconds();
        long? toMs = filter.To?.ToUnixTimeMilliseconds();
        string upper = "g";
        if (filter.To is { } to)
        {
            upper = EventIds.Prefix(to);
        }

        if (filter.BeforeId is { } before && string.CompareOrdinal(before, upper) < 0)
        {
            upper = before;
        }

        int take = filter.Limit + 1;
        TimeOfDayClause? window = filter.TimeOfDay is { } timeOfDay ? new TimeOfDayClause(timeOfDay, filter.Zone, time.GetUtcNow()) : null;
        List<IReadOnlyList<BoxEvent>> rows = [];
        IReadOnlyList<BoxEvent> open = store.Open(lanes, toMs, upper, OpenCap, cameraIn, filter.Narrow, filter.Saved, window);
        bool openCapped = open.Count >= OpenCap;
        if (openCapped)
        {
            measurements.OpenCapped.Add(1);
        }

        rows.Add(open);
        foreach (Lane lane in lanes)
        {
            cancellation.ThrowIfCancellationRequested();
            rows.Add(store.Lane(lane, lower, upper, fromMs, take, cameraIn, filter.Narrow, filter.Saved, window));
        }

        (IReadOnlyList<BoxEvent> page, bool more) = LaneMerge.Take(rows, filter.Limit, e => e.Id);
        string? next = more && page.Count > 0 ? page[^1].Id : null;

        List<BoxEvent> kept = [];
        foreach (BoxEvent row in page)
        {
            if (EventsApi.MaySee(viewer, row))
            {
                kept.Add(row);
            }
            else
            {
                measurements.GuardDropped.Add(1);
            }
        }

        // 6. The total, on the first page only.
        SearchTotal? total = null;
        if (filter.BeforeId is null && !unboundedCameras)
        {
            int sum = open.Count(row => EventsApi.MaySee(viewer, row));
            bool stopped = false;
            foreach (Lane lane in lanes)
            {
                if (sum > EventFilter.CountCap)
                {
                    break;
                }

                cancellation.ThrowIfCancellationRequested();
                sum += store.Count(lane, lower, upper, fromMs, EventFilter.CountCap + 1 - sum, cameraIn, filter.Narrow, filter.Saved, window);
                // A window's count scans a bounded part of each lane: past it, the count is what was found, and "more".
                stopped |= window is not null && store.LastCountStopped;
            }

            total = new SearchTotal(Math.Min(sum, EventFilter.CountCap), sum > EventFilter.CountCap || openCapped || stopped);
        }

        // 8. Footage, one lookup per camera of the page.
        Dictionary<string, ExtentLookup> lookups = new(StringComparer.Ordinal);
        bool away = false;
        foreach (string camera in kept.Where(e => e.CameraId is not null).Select(e => e.CameraId!).Distinct(StringComparer.Ordinal))
        {
            if (AccessControl.Decide(viewer, AccessAction.ViewRecordings, camera).Allowed)
            {
                // Once one camera finds the media core away, the rest of this search do not ask it again.
                ExtentLookup lookup = away ? ExtentLookup.Unknown : await extents.OldestAsync(camera, cancellation).ConfigureAwait(false);
                away |= !lookup.Known;
                lookups[camera] = lookup;
            }
        }

        IReadOnlyDictionary<string, string> pictures = Pictures(kept, lookups);
        List<EventHitModel> items = [];
        foreach (BoxEvent row in kept)
        {
            items.Add(new EventHitModel(EventsApi.Model(row), Details(row, pictures), Footage(row, lookups)));
        }

        TimeSpan took = time.GetElapsedTime(started);
        measurements.Duration.Record(took.TotalMilliseconds);
        return new EventSearchResult(items, next, total, took);
    }

    /// <summary>
    /// One event as a result, the same as a search finds it: its details and whether footage of it may exist. Null when the viewer may not
    /// see it, so a caller answers it as an event that does not exist.
    /// </summary>
    public async Task<EventHitModel?> OneAsync(Principal viewer, BoxEvent row, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(row);
        if (!EventsApi.MaySee(viewer, row))
        {
            return null;
        }

        Dictionary<string, ExtentLookup> lookups = new(StringComparer.Ordinal);
        if (row.CameraId is { } camera && AccessControl.Decide(viewer, AccessAction.ViewRecordings, camera).Allowed)
        {
            lookups[camera] = await extents.OldestAsync(camera, cancellation).ConfigureAwait(false);
        }

        return new EventHitModel(EventsApi.Model(row), Details(row, Pictures([row], lookups)), Footage(row, lookups));
    }

    /// <summary>More types than fit the lane limit with every camera: one lane for each, still bounded by the types.</summary>
    private static List<Lane> PerType(IReadOnlyList<EventType> types) => [.. types.Select(type => new Lane(null, false, type))];

    private static string Footage(BoxEvent row, Dictionary<string, ExtentLookup> lookups)
    {
        if (row.CameraId is null || !lookups.TryGetValue(row.CameraId, out ExtentLookup? lookup))
        {
            return FootageStates.NotAllowed;
        }

        if (!lookup.Known)
        {
            return FootageStates.Unknown;
        }

        // An open event may have footage whatever the extent says; a closed one has none when it ended before the oldest.
        if (row.EndUtc is not { } end)
        {
            return FootageStates.Available;
        }

        return lookup.Oldest is not { } oldest || end < oldest ? FootageStates.Expired : FootageStates.Available;
    }

    /// <summary>The object with a kept best frame of each event, for the cameras whose recordings the viewer may see (<paramref name="lookups"/>).</summary>
    private IReadOnlyDictionary<string, string> Pictures(IEnumerable<BoxEvent> rows, Dictionary<string, ExtentLookup> lookups) =>
        objects.WithBestFrame([.. rows.Where(row => row.CameraId is { } camera && lookups.ContainsKey(camera)).Select(row => (row.Id, Text(row, "objectId")))]);

    private static EventDetailsModel Details(BoxEvent row, IReadOnlyDictionary<string, string> pictures)
    {
        string? rule = Text(row, "rule");
        string? objectClass = Text(row, "objectClass");
        double? confidence = null;
        if (Text(row, "confidence") is { } text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            && parsed is >= 0 and <= 1)
        {
            confidence = parsed;
        }

        string? timeSource = Text(row, "timeSource") is "camera" or "arrival" ? Text(row, "timeSource") : null;
        return new EventDetailsModel(rule, objectClass, confidence, timeSource)
        {
            ObjectId = Text(row, "objectId"),
            KeptPictureOf = pictures.GetValueOrDefault(row.Id),
            FoundLater = Domain.Analysis.FoundLater.Of(row.Data) ? true : null,
        };
    }

    private static string? Text(BoxEvent row, string key) =>
        row.Data.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value) ? value : null;
}
