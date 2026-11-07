using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Filters;

/// <summary>One filter the camera alarms conversion makes (F8 item 7).</summary>
/// <param name="Name">"Camera alarms" (or our detector's footage filter's name); a filter of one camera's own list, past the limits, names it.</param>
/// <param name="Alarms">True for a filter of the cameras' own kinds ("Camera alarms"), which carries the notices; false for one of our
/// detector's kinds, which only keeps their footage.</param>
/// <param name="Conditions">Explicit: the cameras, the sources and the kinds; an OR group of a group per list where cameras had lists of their own.</param>
/// <param name="Global">True for the filter that holds the cameras that followed the global list (it keeps the built-in's id).</param>
public sealed record PlannedFilter(string Name, bool Alarms, FilterConditions Conditions, bool Global);

/// <summary>
/// The camera alarms conversion as a plan (F8 item 7, the controller's ruling: one "Camera
/// alarms"). Pure. <c>events.counted</c> is read by camera: the cameras that followed the global list, and each distinct list of a camera's
/// own. The cameras' own kinds (Profile T, Profile M) become one filter, "Camera alarms": its sources and kinds, or, where cameras had lists
/// of their own, an OR group with a group per list (its cameras, sources and kinds). Past <see cref="FilterLimits.MaxConditions"/> it falls
/// back to a filter per list, named by its cameras ("Camera alarms, Yard"), never numbered. Our detector's kinds (its Keep footage column)
/// become one filter alike that only keeps their footage. A whole source with kinds outside the known ones (a camera's vendor topics) keeps
/// them: its kinds left out instead of listed.
/// </summary>
public static class CameraAlarmsPlan
{
    /// <summary>The name of the converted filter, the built-in rule's.</summary>
    public const string AlarmsName = "Camera alarms";

    /// <summary>The name of the filter that only keeps our detector's footage.</summary>
    public const string FootageName = "Bullseye detections, footage kept";

    /// <summary>The kinds each source is known to have, and whether that list is all of them (a camera's vendor topics are Profile T kinds).</summary>
    public static (IReadOnlyList<string> Kinds, bool Closed) KnownKinds(string source) => source switch
    {
        CameraEventSources.ProfileT => (Of(CameraEventSources.ProfileT), false),
        CameraEventSources.ProfileM => (Of(CameraEventSources.ProfileM), true),
        AnalysisSources.ServerAnalytics => (DetectorLabels.All, true),
        _ => ([], false),
    };

    /// <summary>The filters: "Camera alarms" first (when any camera kind was ticked), then our detector's footage filter.</summary>
    public static IReadOnlyList<PlannedFilter> Make(CountedLists lists, IReadOnlyCollection<string> storedCameras, Func<string, string> cameraName) =>
        Make(lists, storedCameras, cameraName, null);

    private static List<PlannedFilter> Make(CountedLists lists, IReadOnlyCollection<string> storedCameras, Func<string, string> cameraName, Func<Unit, bool>? keep)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(storedCameras);
        ArgumentNullException.ThrowIfNull(cameraName);
        string global = Key(lists.GlobalList);
        var own = lists.Cameras.Where(pair => storedCameras.Contains(pair.Key) && Key(pair.Value) != global)
            .GroupBy(pair => Key(pair.Value), StringComparer.Ordinal)
            .Select(group => (Cameras: group.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(), List: group.First().Value))
            .OrderBy(group => group.Cameras[0], StringComparer.Ordinal)
            .ToList();
        string[] overridden = [.. own.SelectMany(group => group.Cameras).Order(StringComparer.Ordinal)];
        var parts = new List<(Pick<string> Cameras, string[] Names, IReadOnlyList<CountedEvent> List, bool Global)>
        {
            (new Pick<string>([], overridden), [], lists.GlobalList, true),
        };
        parts.AddRange(own.Select(group => (Pick.Only(group.Cameras), group.Cameras.Select(cameraName).ToArray(), group.List, false)));

        var planned = new List<PlannedFilter>();
        planned.AddRange(Join(AlarmsName, true, [.. parts.Select(part => (part, Units(part.List, camera: true).Where(unit => keep?.Invoke(unit) != false).ToList()))]));
        planned.AddRange(Join(FootageName, false, [.. parts.Select(part => (part, Units(part.List, camera: false)))]));
        return planned;
    }

    /// <summary>
    /// The cameras' kinds of Camera alarms whose notification rows <paramref name="keep"/> keeps, per camera as the lists had them: the
    /// conditions of a user's own filter that carries the channels they chose for those kinds. Kinds that never notify (a vendor topic) are
    /// Camera alarms' alone. One set of conditions, or one per list past the limits; none when nothing is kept.
    /// </summary>
    public static IReadOnlyList<FilterConditions> Covering(CountedLists lists, IReadOnlyCollection<string> storedCameras, Func<string, bool> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        return
        [
            .. Make(lists, storedCameras, id => id, unit => Trigger(unit) is { } trigger && keep(trigger))
                .Where(filter => filter.Alarms).Select(filter => filter.Conditions),
        ];
    }

    /// <summary>The notification rows of the cameras' kinds Camera alarms holds on any camera.</summary>
    public static IReadOnlyList<string> Triggers(CountedLists lists, IReadOnlyCollection<string> storedCameras)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(storedCameras);
        IEnumerable<IReadOnlyList<CountedEvent>> all = [lists.GlobalList, .. lists.Cameras.Where(pair => storedCameras.Contains(pair.Key)).Select(pair => pair.Value)];
        return [.. all.SelectMany(list => Units(list, camera: true)).Select(Trigger).OfType<string>().Distinct().Order(StringComparer.Ordinal)];
    }

    private static string? Trigger(Unit unit) => NotificationTriggers.ForCameraEvent(unit.Source, unit.Kind);

    private static IEnumerable<PlannedFilter> Join(string name, bool alarms,
        List<((Pick<string> Cameras, string[] Names, IReadOnlyList<CountedEvent> List, bool Global) Part, List<Unit> Units)> parts)
    {
        var groups = parts.Where(one => one.Units.Count > 0)
            .Select(one => (one.Part, Conditions: Conditions(one.Part.Cameras, one.Units)))
            .ToList();
        if (groups.Count == 0)
        {
            yield break;
        }

        if (groups.Count == 1)
        {
            yield return new PlannedFilter(name, alarms, new FilterConditions(groups[0].Conditions), groups[0].Part.Global);
            yield break;
        }

        if (groups.Sum(group => group.Conditions.Count) <= FilterLimits.MaxConditions)
        {
            yield return new PlannedFilter(name, alarms, new FilterConditions([new AnyOfCondition([.. groups.Select(group => group.Conditions)])]),
                groups.Any(group => group.Part.Global));
            yield break;
        }

        // Past the limits: a filter per list, named by its cameras.
        foreach (var group in groups)
        {
            string named = group.Part.Global ? name : Fit($"{name}, {string.Join(", ", group.Part.Names)}");
            yield return new PlannedFilter(named, alarms, new FilterConditions(group.Conditions), group.Part.Global);
        }
    }

    private static string Fit(string name) => name.Length <= FilterLimits.MaxNameLength ? name : name[..(FilterLimits.MaxNameLength - 1)].TrimEnd() + "…";

    // The units of one list: each known kind ticked, and the rest of a whole source whose kinds are not all known.
    private static List<Unit> Units(IReadOnlyList<CountedEvent> list, bool camera)
    {
        var units = new List<Unit>();
        foreach (CountedEvent entry in list.Distinct())
        {
            string source = EventSourceNames.Name(entry.Source);
            if (CameraEventSources.IsKnown(source) != camera)
            {
                continue;
            }

            (IReadOnlyList<string> known, bool closed) = KnownKinds(source);
            IEnumerable<Unit> made = entry.Kind is { } kind
                ? [new Unit(source, kind)]
                : known.Select(k => new Unit(source, k)).Concat(closed ? [] : [new Unit(source, null)]);
            units.AddRange(made.Where(unit => !units.Contains(unit)));
        }

        return units;
    }

    /// <summary>
    /// The explicit conditions of a set of units: the cameras, the sources, and the kinds listed; or, where a whole source keeps kinds no one
    /// knows, the known kinds not ticked left out (exact: the kinds of the sources do not overlap, and the other sources' lists are closed).
    /// </summary>
    private static List<FilterCondition> Conditions(Pick<string> cameras, List<Unit> units)
    {
        var all = new List<FilterCondition>();
        if (!cameras.IsAny)
        {
            all.Add(new CameraCondition(cameras));
        }

        string[] sources = [.. units.Select(unit => unit.Source).Distinct().Order(StringComparer.Ordinal)];
        all.Add(new SourceCondition(Pick.Only(sources)));
        string[] listed = [.. units.Select(unit => unit.Kind).OfType<string>().Distinct().Order(StringComparer.Ordinal)];
        if (units.All(unit => unit.Kind is not null))
        {
            all.Add(new KindCondition(Pick.Only(listed)));
            return all;
        }

        string[] leaveOut =
        [
            .. sources.SelectMany(source => KnownKinds(source).Kinds.Where(kind => !units.Contains(new Unit(source, kind)))).Distinct().Order(StringComparer.Ordinal),
        ];
        if (leaveOut.Length > 0)
        {
            all.Add(new KindCondition(new Pick<string>([], leaveOut)));
        }

        return all;
    }

    private static string[] Of(string source) =>
        [.. NotificationTriggers.All.Where(trigger => trigger.StartsWith(source + ".", StringComparison.Ordinal)).Select(trigger => trigger[(source.Length + 1)..])];

    private static string Key(IReadOnlyList<CountedEvent> list) =>
        string.Join(",", list.Distinct().Select(entry => EventSourceNames.Name(entry.Source) + ":" + entry.Kind).Order(StringComparer.Ordinal));

    /// <summary>A known kind of a source, or (kind null) the rest of a source whose kinds are not all known.</summary>
    private readonly record struct Unit(string Source, string? Kind);
}
