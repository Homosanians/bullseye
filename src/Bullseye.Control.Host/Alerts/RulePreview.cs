using System.Diagnostics;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Host.Alerts;

/// <summary>One match the preview found: on which camera, when, how (<see cref="MatchTriggers"/>), and in which zones (ids).</summary>
public sealed record PreviewRow(string CameraId, DateTimeOffset At, string Trigger, string Label, IReadOnlyList<string> Zones, string? ObjectId, string EventId);

/// <summary>
/// What a drafted rule would have matched: how many times (about, when <paramref name="Estimated"/>), and the newest rows.
/// <paramref name="StaysApproximate"/>: a Stays rule's count is of the objects that entered its zones, an upper bound; how long they stayed
/// is not stored.
/// </summary>
public sealed record PreviewResult(int Count, bool Estimated, IReadOnlyList<PreviewRow> Rows, bool StaysApproximate = false);

/// <summary>
/// "This rule would have matched 37 times in the last 24 h" (1d Task 15b): a rule as drafted, asked of what is stored, never of
/// the detector. Our detector's objects of the last <see cref="Window"/> are asked of the alert engine (<see cref="AlertRules.Match"/>) once
/// each, with the zones they were in, at their start. The built-in camera events rule is asked of the camera events of the window. The rule
/// is asked as if on.
/// <list type="bullet">
/// <item>Only cameras the asker may see are read, counted and shown (<c>sees</c>).</item>
/// <item>Time-boxed (<see cref="TimeBox"/>) and capped (<see cref="MaxObjects"/>): past either, the count is "about N", scaled from what was read.</item>
/// <item>Read as things are now: the camera's zones, detector switch and labels. The score is the object's highest, not the score at its
/// step; every zone counts as entered at the object's start; a no-zone rule does not see the zones it leaves out; whether the object moved
/// (15c's Enters) and how long it stayed are not stored. The live engine may differ there.</item>
/// </list>
/// </summary>
public sealed class RulePreview(ObjectStore objects, EventStore events, ZoneStore zones, SettingsStore settings, TimeProvider time, CameraAlarmsState? alarms = null)
{
    /// <summary>How far back the preview looks.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>The longest the preview reads before it estimates.</summary>
    public static readonly TimeSpan TimeBox = TimeSpan.FromSeconds(1);

    /// <summary>The most objects, and the most camera events, read.</summary>
    public const int MaxObjects = 20_000;

    /// <summary>The most rows answered.</summary>
    public const int MaxRows = 50;

    /// <summary>What <paramref name="draft"/> would have matched in the last <see cref="Window"/>, on cameras <paramref name="sees"/> allows.</summary>
    public PreviewResult Run(Rule draft, Func<string, bool> sees)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(sees);
        Stopwatch watch = Stopwatch.StartNew();
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset from = now - Window;
        Rule rule = draft with { Enabled = true };
        TimeZoneInfo boxZone = settings.ResolveGlobal().Settings.TimeZone;
        var cameras = new Dictionary<string, (EffectiveSettings Settings, CameraZones Zones)?>(StringComparer.Ordinal);
        (EffectiveSettings Settings, CameraZones Zones)? Camera(string id)
        {
            if (!cameras.TryGetValue(id, out (EffectiveSettings, CameraZones)? camera))
            {
                EffectiveSettings resolved = settings.Resolve(id).Settings;
                camera = sees(id) ? (resolved, new CameraZones(zones.List(id), resolved.DetectionEnabled, resolved.DetectionLabels)) : null;
                cameras[id] = camera;
            }

            return camera;
        }

        var rows = new List<PreviewRow>();
        int matched = 0;
        int read = 0;
        bool cut = false;
        if (rule.Builtin == BuiltinRules.CameraEvents)
        {
            List<BoxEvent> stored = [.. CameraEventSources.All.SelectMany(source => events.List(new EventQuery(from, now, source, null, null, null, MaxObjects + 1)))
                .OrderByDescending(e => e.Id, StringComparer.Ordinal)];
            cut = stored.Count > MaxObjects;
            foreach (BoxEvent e in stored.Take(MaxObjects))
            {
                if (watch.Elapsed > TimeBox)
                {
                    cut = true;
                    break;
                }

                read++;
                if (e.CameraId is { } id && Camera(id) is { } camera && AlertRules.MatchesCameraEvent(e.Source, e.Kind, camera.Settings, (alarms?.Lists ?? Domain.Filters.CountedLists.None).Counts(id, e.Source, e.Kind)))
                {
                    matched++;
                    Keep(rows, new PreviewRow(id, e.StartUtc, MatchTriggers.Event, e.Kind, [], null, e.Id));
                }
            }

            return Result(matched, read, cut, stored.Count, rows);
        }

        IReadOnlyList<ObjectRow> found = objects.DetectorBetween(from, now, MaxObjects + 1);
        cut = found.Count > MaxObjects;
        foreach (ObjectRow row in found.Take(MaxObjects))
        {
            if (watch.Elapsed > TimeBox)
            {
                cut = true;
                break;
            }

            read++;
            if (Camera(row.CameraId) is not { } camera)
            {
                continue;
            }

            if (Match(rule, row, camera.Zones, boxZone) is { } match)
            {
                matched++;
                Keep(rows, match);
            }
        }

        bool stays = rule.Trigger.Kind == RuleTriggerKind.Stays;
        return cut ? Result(matched, read, true, objects.CountDetectorBetween(from, now), rows, stays) : Result(matched, read, false, read, rows, stays);
    }

    /// <summary>
    /// The match of one stored object, at most one per rule. Only the zones an object was in are stored, not when it entered them or how long
    /// it stayed (15c keeps the visits' times in memory): the zones count as entered at the object's start, and a Stays rule is asked as an
    /// Enters rule, an upper bound (<see cref="PreviewResult.StaysApproximate"/>).
    /// </summary>
    internal static PreviewRow? Match(Rule rule, ObjectRow row, CameraZones camera, TimeZoneInfo boxZone)
    {
        bool stays = rule.Trigger.Kind == RuleTriggerKind.Stays;
        Rule enters = rule with { Trigger = RuleTrigger.Enters };

        // A rule without zones matches the object's first step; the zones it entered later are not known by step, so none are passed.
        IReadOnlyList<ZoneEntry> entered = rule.Conditions.Zones.Include.Count == 0
            ? []
            : [.. (row.ZonesEntered ?? []).Select(zone => new ZoneEntry(zone, row.Start))];
        var facts = new ObjectFacts(row.CameraId, row.Source, row.Label, row.MaxScore ?? 0, entered, true, row.PtzAway);
        if (AlertRules.Match(facts, [enters], camera, row.Start, boxZone) is not [var match, ..])
        {
            return null;
        }

        return new PreviewRow(row.CameraId, match.At, stays ? MatchTriggers.Stays : match.Trigger, row.Label, [.. match.Zones.Select(zone => zone.Id)], row.Id, row.EventId ?? string.Empty);
    }

    private static void Keep(List<PreviewRow> rows, PreviewRow row)
    {
        if (rows.Count < MaxRows)
        {
            rows.Add(row);
        }
    }

    private static PreviewResult Result(int matched, int read, bool cut, int total, List<PreviewRow> rows, bool staysApproximate = false) =>
        new(cut ? read == 0 ? 0 : (int)Math.Round((double)matched * total / read) : matched, cut, [.. rows.OrderByDescending(row => row.At)], staysApproximate);
}
