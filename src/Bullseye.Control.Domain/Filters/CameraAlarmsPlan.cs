using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Filters;

/// <summary>One filter the camera alarms conversion makes (F8 item 7).</summary>
/// <param name="Cameras">The cameras it covers: every camera that followed the global list (the overridden ones left out), or the cameras that
/// had this list of their own.</param>
/// <param name="Alarms">True for a filter of the cameras' own kinds ("Camera alarms"), which carries the notices; false for one of our
/// detector's kinds, which only keeps their footage.</param>
/// <param name="Conditions">Explicit: the cameras, the sources and the kinds.</param>
/// <param name="Triggers">The notification rows (<c>&lt;source&gt;.&lt;kind&gt;</c>) whose subscriptions it takes; empty for a footage filter.</param>
/// <param name="Global">True for the filters of the cameras that followed the global list.</param>
public sealed record PlannedFilter(Pick<string> Cameras, bool Alarms, FilterConditions Conditions, IReadOnlyList<string> Triggers, bool Global);

/// <summary>
/// The camera alarms conversion as a plan (F8 item 7). Pure. <c>events.counted</c> is split by
/// camera: the cameras that followed the global list, and each distinct list of a camera's own. Each part becomes explicit filters:
/// <list type="bullet">
/// <item>the cameras' own kinds (Profile T, Profile M): "Camera alarms", which notifies and keeps footage. When its users chose different
/// channels for different kinds (their notification rows), the kinds are split by what everyone chose, so that no one gets a notice they did
/// not get before: one filter per distinct set, which with the defaults is one;</item>
/// <item>our detector's kinds (its Keep footage column): a filter that only keeps their footage.</item>
/// </list>
/// A whole source with kinds outside the known ones (a camera's vendor topics) keeps them: its kinds left out instead of listed.
/// </summary>
public static class CameraAlarmsPlan
{
    /// <summary>The name of the converted filter, the built-in rule's.</summary>
    public const string AlarmsName = "Camera alarms";

    /// <summary>The name of a filter that only keeps our detector's footage.</summary>
    public const string FootageName = "Bullseye detections, footage kept";

    /// <summary>The kinds each source is known to have, and whether that list is all of them (a camera's vendor topics are Profile T kinds).</summary>
    public static (IReadOnlyList<string> Kinds, bool Closed) KnownKinds(string source) => source switch
    {
        CameraEventSources.ProfileT => (Of(CameraEventSources.ProfileT), false),
        CameraEventSources.ProfileM => (Of(CameraEventSources.ProfileM), true),
        AnalysisSources.ServerAnalytics => (DetectorLabels.All, true),
        _ => ([], false),
    };

    /// <summary>
    /// The filters. <paramref name="noticeKey"/> gives, for a notification row, a key that is equal for two rows exactly when every user (and a
    /// user made later) gets the same notices by them; kinds of equal keys share a filter.
    /// </summary>
    public static IReadOnlyList<PlannedFilter> Make(CountedLists lists, IReadOnlyCollection<string> storedCameras, Func<string, string> noticeKey)
    {
        ArgumentNullException.ThrowIfNull(lists);
        ArgumentNullException.ThrowIfNull(storedCameras);
        ArgumentNullException.ThrowIfNull(noticeKey);
        string global = Key(lists.GlobalList);
        var own = lists.Cameras.Where(pair => storedCameras.Contains(pair.Key) && Key(pair.Value) != global)
            .GroupBy(pair => Key(pair.Value), StringComparer.Ordinal)
            .Select(group => (Cameras: group.Select(pair => pair.Key).Order(StringComparer.Ordinal).ToArray(), List: group.First().Value))
            .OrderBy(group => group.Cameras[0], StringComparer.Ordinal)
            .ToList();
        string[] overridden = [.. own.SelectMany(group => group.Cameras).Order(StringComparer.Ordinal)];
        var planned = new List<PlannedFilter>();
        planned.AddRange(Part(new Pick<string>([], overridden), lists.GlobalList, noticeKey, global: true));
        foreach ((string[] cameras, IReadOnlyList<CountedEvent> list) in own)
        {
            planned.AddRange(Part(Pick.Only(cameras), list, noticeKey, global: false));
        }

        return planned;
    }

    private static IEnumerable<PlannedFilter> Part(Pick<string> cameras, IReadOnlyList<CountedEvent> list, Func<string, string> noticeKey, bool global)
    {
        // The units: each known kind ticked, and the rest of a whole source whose kinds are not all known.
        var camera = new List<Unit>();
        var ours = new List<Unit>();
        foreach (CountedEvent entry in list.Distinct())
        {
            string source = EventSourceNames.Name(entry.Source);
            List<Unit> units = CameraEventSources.IsKnown(source) ? camera : ours;
            (IReadOnlyList<string> known, bool closed) = KnownKinds(source);
            IEnumerable<Unit> made = entry.Kind is { } kind
                ? [new Unit(source, kind)]
                : known.Select(k => new Unit(source, k)).Concat(closed ? [] : [new Unit(source, null)]);
            units.AddRange(made.Where(unit => !units.Contains(unit)));
        }

        // Our detector's kinds only keep footage: one filter.
        var classes = new List<List<Unit>>();
        foreach (IGrouping<string, Unit> group in camera.Where(unit => Trigger(unit) is not null).GroupBy(unit => noticeKey(Trigger(unit)!), StringComparer.Ordinal))
        {
            classes.Add([.. group]);
        }

        // A unit that never notifies (a vendor topic, the rest of a source) joins the class with most of its source's kinds.
        foreach (Unit quiet in camera.Where(unit => Trigger(unit) is null))
        {
            List<Unit>? home = classes.OrderByDescending(units => units.Count(unit => unit.Source == quiet.Source)).ThenByDescending(units => units.Count).FirstOrDefault();
            if (home is null)
            {
                home = [];
                classes.Add(home);
            }

            home.Add(quiet);
        }

        foreach (List<Unit> units in classes.OrderByDescending(units => units.Count(unit => Trigger(unit) is not null)))
        {
            yield return new PlannedFilter(cameras, true, Conditions(cameras, units), [.. units.Select(Trigger).OfType<string>()], global);
        }

        if (ours.Count > 0)
        {
            yield return new PlannedFilter(cameras, false, Conditions(cameras, ours), [], global);
        }
    }

    /// <summary>
    /// The explicit conditions of a set of units: the cameras, the sources, and the kinds listed; or, where a whole source keeps kinds no one
    /// knows, the known kinds not ticked left out (exact: the kinds of the sources do not overlap, and the other sources' lists are closed).
    /// </summary>
    private static FilterConditions Conditions(Pick<string> cameras, List<Unit> units)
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
            return new FilterConditions(all);
        }

        string[] leaveOut =
        [
            .. sources.SelectMany(source => KnownKinds(source).Kinds.Where(kind => !units.Contains(new Unit(source, kind)))).Distinct().Order(StringComparer.Ordinal),
        ];
        if (leaveOut.Length > 0)
        {
            all.Add(new KindCondition(new Pick<string>([], leaveOut)));
        }

        return new FilterConditions(all);
    }

    private static string? Trigger(Unit unit) => NotificationTriggers.ForCameraEvent(unit.Source, unit.Kind);

    private static string[] Of(string source) =>
        [.. NotificationTriggers.All.Where(trigger => trigger.StartsWith(source + ".", StringComparison.Ordinal)).Select(trigger => trigger[(source.Length + 1)..])];

    private static string Key(IReadOnlyList<CountedEvent> list) =>
        string.Join(",", list.Distinct().Select(entry => EventSourceNames.Name(entry.Source) + ":" + entry.Kind).Order(StringComparer.Ordinal));

    /// <summary>A known kind of a source, or (kind null) the rest of a source whose kinds are not all known.</summary>
    private readonly record struct Unit(string Source, string? Kind);
}
