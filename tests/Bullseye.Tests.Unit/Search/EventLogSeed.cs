using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.Search;

/// <summary>
/// A repeatable mix of events for the search tests: 4 cameras, 3 days, three sources (the box's own, Profile M and Profile T, with a status report of Profile T),
/// closed events and a few that are still open, events about no camera, and a kind with dots in it. The same mix every time
/// for the same seed, so that a test can work out what a search must return from the list this fills in.
/// </summary>
internal static class EventLogSeed
{
    /// <summary>The time the control host fixture starts at, and the end of the mix.</summary>
    public static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);

    public static readonly string[] Cameras = ["gate", "yard", "shed", "porch"];

    public const string ProfileM = "onvif_profile_m";
    public const string ProfileT = "onvif_profile_t";
    public const string VendorKind = "vendor.RuleEngine/CellMotion";

    /// <summary>A camera's status report: kept in the log, never found by a search.</summary>
    public const string StatusKind = "vendor.Monitoring/ProcessorUsage";

    private static readonly (string Source, string Kind, bool HasCamera)[] Kinds =
    [
        (EventSources.System, SystemEventKinds.CameraOffline, true),
        (EventSources.System, SystemEventKinds.StorageProblem, false),
        (EventSources.System, SystemEventKinds.RecorderUnreachable, false),
        (ProfileM, "person", true),
        (ProfileM, "vehicle", true),
        (ProfileT, "person", true),
        (ProfileT, "motion", true),
        (ProfileT, VendorKind, true),
        (ProfileT, StatusKind, true),
    ];

    /// <summary>
    /// The rows of this mix a search may return: the detections, written out from the mix rather than from the production rule
    /// (<c>EventClasses.IsSearched</c>), so that a wrong rule fails the tests. Not the server's own events, not the status report.
    /// </summary>
    public static bool IsDetection(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Source != EventSources.System && !(e.Source == ProfileT && e.Kind == StatusKind);
    }

    /// <summary>A search as a query string, and what it must return: the rows of the mix an admin may see that it matches.</summary>
    internal sealed record Shape(string Name, string Query, Func<BoxEvent, bool> Matches);

    /// <summary>The names of <see cref="ShapeOf"/>'s shapes, for a theory.</summary>
    public static IEnumerable<object[]> ShapeNames => ShapeList.Select(shape => new object[] { shape.Name });

    public static Shape ShapeOf(string name) => ShapeList.Single(shape => shape.Name == name);

    private static readonly DateTimeOffset DayStart = new(2026, 10, 12, 0, 0, 0, TimeSpan.Zero);

    private static readonly Shape[] ShapeList =
    [
        new("everything", string.Empty, _ => true),
        new("one camera", "camera=gate", e => e.CameraId == "gate"),
        new("two cameras", "camera=gate&camera=yard", e => e.CameraId is "gate" or "yard"),
        new("a source", $"source={ProfileM}", e => e.Source == ProfileM),
        new("a pair", $"type={ProfileM}.person", e => e.Source == ProfileM && e.Kind == "person"),
        new("two pairs of two sources", $"type={ProfileM}.person&type={ProfileT}.person", e => e.Kind == "person" && e.Source is ProfileM or ProfileT),
        new("a source and a pair", $"source={ProfileT}&type={ProfileM}.person", e => e.Source == ProfileT || (e.Source == ProfileM && e.Kind == "person")),
        new("a camera and a source", $"camera=gate&source={ProfileT}", e => e.CameraId == "gate" && e.Source == ProfileT),
        new("a vendor kind with dots", $"type={ProfileT}.{VendorKind}", e => e.Source == ProfileT && e.Kind == VendorKind),
        new("a range", $"from={Iso(DayStart)}&to={Iso(DayStart.AddHours(12))}", e => Overlaps(e, DayStart, DayStart.AddHours(12))),
        new("a range, a camera and a pair", $"from={Iso(DayStart)}&to={Iso(DayStart.AddHours(30))}&camera=yard&type={ProfileM}.vehicle", e => Overlaps(e, DayStart, DayStart.AddHours(30)) && e.CameraId == "yard" && e.Source == ProfileM && e.Kind == "vehicle"),
        new("a source nobody has", "source=nosuchsource", _ => false),
    ];

    private static string Iso(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The overlap rule of D2: it started before <paramref name="to"/>, and it is open or ended at or after <paramref name="from"/>.</summary>
    public static bool Overlaps(BoxEvent e, DateTimeOffset? from, DateTimeOffset? to) =>
        (to is null || e.StartUtc < to) && (from is null || e.EndUtc is null || e.EndUtc >= from);

    /// <summary>Fills the log with <paramref name="count"/> events and returns them, newest first by id.</summary>
    public static IReadOnlyList<BoxEvent> Fill(EventStore store, int count = 2000, int seed = 20261013, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        DateTimeOffset end = now ?? Now;
        var random = new Random(seed);
        HashSet<string> open = [];
        List<BoxEvent> events = [];
        for (int i = 0; i < count; i++)
        {
            (string source, string kind, bool hasCamera) = Kinds[random.Next(Kinds.Length)];
            string? camera = hasCamera ? Cameras[random.Next(Cameras.Length)] : null;
            DateTimeOffset start = end - TimeSpan.FromSeconds(random.Next(300, 3 * 86_400));

            // One open event at most for a source, kind and camera, as the real thing keeps; a few of the rows stay open.
            string key = $"{source}|{kind}|{camera}";
            bool stays = random.Next(40) == 0 && open.Add(key);
            DateTimeOffset? ended = stays ? null : start + TimeSpan.FromSeconds(random.Next(1, 120));
            Dictionary<string, string> data = [];
            if (source != EventSources.System)
            {
                data["rule"] = "rule-" + random.Next(1, 5).ToString(CultureInfo.InvariantCulture);
                data["timeSource"] = random.Next(2) == 0 ? "camera" : "arrival";
                if (kind is "person" or "vehicle")
                {
                    data["objectClass"] = kind;
                    data["confidence"] = (random.Next(50, 100) / 100.0).ToString("0.00", CultureInfo.InvariantCulture);
                }
            }

            var made = new BoxEvent(
                EventIds.Prefix(start) + random.NextInt64().ToString("x16", CultureInfo.InvariantCulture),
                source,
                kind,
                camera,
                EventSeverity.Info,
                start,
                ended,
                $"{source} {kind}",
                data);
            store.Insert(made);
            events.Add(made);
        }

        return [.. events.OrderByDescending(e => e.Id, StringComparer.Ordinal)];
    }
}
