using System.Globalization;
using System.Text;
using Bullseye.Control.Domain.Alerts;
using AlertRule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Domain.Filters;

/// <summary>A camera's live filters, the distinct dwells they ask for (<see cref="LiveFilters.Thresholds"/>), and the distinct least scores (F3, <see cref="LiveFilters.LeastScores"/>).</summary>
public sealed record LiveSet(IReadOnlyList<LiveFilter> Filters, IReadOnlyList<DwellThreshold> Thresholds, IReadOnlyList<double>? LeastScores = null);

/// <summary>
/// The live filters of each camera, mapped once while its rules and zones stay the same, so that a track change or a pass of the sweep does
/// not map them again (F2 review). The rules and zones carry no revision of their own, so the key is their content, read field by field.
/// Not thread-safe: the ingest uses it under its lock.
/// </summary>
public sealed class LiveFilterCache
{
    private readonly Dictionary<string, (string Key, LiveSet Set)> _cameras = new(StringComparer.Ordinal);

    /// <summary>The camera's live set for these rules and zones: the one held when nothing changed, else mapped anew.</summary>
    public LiveSet For(string cameraId, IReadOnlyList<AlertRule> rules, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(context);
        string key = Key(rules, context);
        if (_cameras.TryGetValue(cameraId, out (string Key, LiveSet Set) held) && held.Key == key)
        {
            return held.Set;
        }

        IReadOnlyList<LiveFilter> filters = LiveFilters.FromRules(rules);
        var set = new LiveSet(filters, LiveFilters.Thresholds(filters, context), LiveFilters.LeastScores(filters));
        _cameras[cameraId] = (key, set);
        return set;
    }

    private static string Key(IReadOnlyList<AlertRule> rules, FilterContext context)
    {
        var key = new StringBuilder();
        foreach (AlertRule rule in rules)
        {
            key.Append(rule.Id).Append('|').Append(rule.Enabled).Append('|').Append(rule.Builtin).Append('|').Append(rule.Trigger.Kind).Append('|')
                .Append(rule.Trigger.StaysSeconds?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(rule.MinScore?.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(rule.PtzAwayWholeFrame).Append('|');
            if (rule.Schedule is { } schedule)
            {
                key.AppendJoin(',', schedule.Days);
            }

            RuleConditions conditions = rule.Conditions;
            foreach (Pick<string> pick in new[] { conditions.Cameras, conditions.Labels, conditions.Sources, conditions.Kinds })
            {
                key.Append('|').AppendJoin(',', pick.Include).Append('/').AppendJoin(',', pick.LeaveOut);
            }

            key.Append('|').AppendJoin(',', conditions.Zones.Include.Select(Zone)).Append('/').AppendJoin(',', conditions.Zones.LeaveOut.Select(Zone)).Append('\n');
        }

        key.Append(context.BoxZone.Id);
        foreach (FilterZone zone in context.Zones)
        {
            key.Append('|').Append(zone.CameraId).Append(':').Append(zone.ZoneId).Append(':').Append(zone.Name);
        }

        return key.ToString();
    }

    private static string Zone(ZonePick pick) => pick.Id is { } id ? "#" + id : "@" + pick.Name;
}
