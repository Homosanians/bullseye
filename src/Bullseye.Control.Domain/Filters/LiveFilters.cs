using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using AlertRule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Domain.Filters;

/// <summary>A filter checked as events arrive (R7): one that carries a subscription or a rule. Until F3 and F4, the migrated rule filters.</summary>
public sealed record LiveFilter(string Id, FilterConditions Conditions);

/// <summary>A dwell the box must write when a track comes of age (F2): in this zone (null: anywhere in the picture), at this many milliseconds.</summary>
public sealed record DwellThreshold(string? ZoneId, long Ms);

/// <summary>
/// What the live filters ask of the box at event time (R3, R7). The facts are written per zone and track, never per filter: the
/// filters only tell which dwells are worth an event update (<see cref="Thresholds"/>, each distinct one once, however many filters ask for it)
/// and how long the detector must stay awake (<see cref="WakeUntil"/>). Pure.
/// </summary>
public static class LiveFilters
{
    /// <summary>
    /// The live filters until F3 and F4 make subscriptions and rules: every enabled alert rule, as the backfill maps it
    /// (<see cref="FilterMigrationMap.WithFacts"/>), of the rule's id. Mapped from the rules of the moment, never read from the
    /// <c>filters</c> table, which the old routes leave behind until F5's sync: so today's behaviour holds exactly.
    /// </summary>
    public static IReadOnlyList<LiveFilter> FromRules(IReadOnlyList<AlertRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return [.. rules.Where(rule => rule.Enabled).Select(rule => new LiveFilter(rule.Id, FilterMigrationMap.WithFacts(rule)))];
    }

    /// <summary>The distinct dwells the live filters ask for, on one camera's zones (their names read against <paramref name="context"/>).</summary>
    public static IReadOnlyList<DwellThreshold> Thresholds(IReadOnlyList<LiveFilter> filters, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(context);
        var thresholds = new HashSet<DwellThreshold>();
        foreach (DwellCondition dwell in filters.SelectMany(filter => Groups(filter.Conditions.All)).SelectMany(group => group.OfType<DwellCondition>()))
        {
            long ms = dwell.Seconds * 1000L;
            if (dwell.Zones.Count == 0)
            {
                thresholds.Add(new DwellThreshold(null, ms));
                continue;
            }

            foreach (string zone in context.ZoneIds(dwell.Zones))
            {
                thresholds.Add(new DwellThreshold(zone, ms));
            }
        }

        return [.. thresholds.OrderBy(threshold => threshold.ZoneId, StringComparer.Ordinal).ThenBy(threshold => threshold.Ms)];
    }

    /// <summary>
    /// Until when the detector must run on the track's camera so that a live filter's dwell can come of age (a person standing
    /// still is not lost; F2: a zone is kept awake while some live filter has a dwell condition on it): for each AND group with a dwell, when the
    /// group's other conditions on the event and its object pass now (the fact conditions and the zones aside), the earliest open visit of the
    /// dwell's zones not left out, its in time, N and <see cref="AlertRules.StaysWakeMargin"/>, if that moment falls within the dwell's hours;
    /// for a dwell anywhere, from the track's start, for a label the detector looks for and while inside no zone left out. Away from home the
    /// zones pause (D26). Null when nothing asks, or every such moment has passed. Today's <see cref="AlertRules.StaysWakeUntil"/>, re-keyed.
    /// </summary>
    public static DateTimeOffset? WakeUntil(IReadOnlyList<LiveFilter> filters, FilterEvent e, IReadOnlyList<ZoneStay> inside, bool ptzAway, CameraZones camera,
        FilterContext context, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(filters);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(inside);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(context);
        DateTimeOffset? until = null;
        foreach (IReadOnlyList<FilterCondition> group in filters.SelectMany(filter => Groups(filter.Conditions.All)))
        {
            if (!group.OfType<DwellCondition>().Any() || !OthersPass(group, e, context))
            {
                continue;
            }

            string[] leftOut = [.. group.OfType<ZoneCondition>().SelectMany(zone => context.ZoneIds(zone.Zones.LeaveOut))];
            foreach (DwellCondition dwell in group.OfType<DwellCondition>())
            {
                TimeSpan stay = TimeSpan.FromSeconds(dwell.Seconds);
                DateTimeOffset? from;
                if (dwell.Zones.Count == 0)
                {
                    string? label = e.Objects.Count > 0 ? e.Objects[0].Label : null;
                    from = camera.DetectorOn && label is not null && camera.DetectorLabels.Contains(label, StringComparer.Ordinal)
                        && !inside.Any(visit => leftOut.Contains(visit.ZoneId, StringComparer.Ordinal))
                        ? e.Start
                        : null;
                }
                else if (ptzAway)
                {
                    from = null;
                }
                else
                {
                    IReadOnlyList<string> zones = context.ZoneIds(dwell.Zones);
                    from = inside.Where(visit => zones.Contains(visit.ZoneId, StringComparer.Ordinal) && !leftOut.Contains(visit.ZoneId, StringComparer.Ordinal))
                        .OrderBy(visit => visit.In).Select(visit => (DateTimeOffset?)visit.In).FirstOrDefault();
                }

                if (from is { } start && start + stay + AlertRules.StaysWakeMargin is var end && end > at
                    && (dwell.Hours is not { } hours || hours.IsOn(start + stay, context.BoxZone)) && (until is not { } latest || end > latest))
                {
                    until = end;
                }
            }
        }

        return until;
    }

    /// <summary>
    /// The distinct least scores the live filters' fact conditions ask for (F3): a track's better score is worth an event update only when it
    /// reaches one of them, so the score facts follow these, never the number of filters or every rise of the score.
    /// </summary>
    public static IReadOnlyList<double> LeastScores(IReadOnlyList<LiveFilter> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return
        [
            .. filters.SelectMany(filter => Groups(filter.Conditions.All)).SelectMany(group => group).Select(condition => condition switch
            {
                DwellCondition dwell => dwell.MinScore,
                MovingCondition moving => moving.MinScore,
                FirstStepCondition first => first.MinScore,
                _ => null,
            }).OfType<double>().Distinct().Order(),
        ];
    }

    /// <summary>The AND groups of a filter: its top level, and each group of its OR groups.</summary>
    public static IEnumerable<IReadOnlyList<FilterCondition>> Groups(IReadOnlyList<FilterCondition> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        yield return all;
        foreach (AnyOfCondition anyOf in all.OfType<AnyOfCondition>())
        {
            foreach (IReadOnlyList<FilterCondition> group in anyOf.Groups)
            {
                yield return group;
            }
        }
    }

    /// <summary>The group's conditions on the event and its object, the fact conditions, the zones and the time aside, pass now.</summary>
    private static bool OthersPass(IReadOnlyList<FilterCondition> group, FilterEvent e, FilterContext context)
    {
        FilterCondition[] others =
        [
            .. group.Where(condition => condition is CameraCondition or SourceCondition or KindCondition or LabelCondition),
        ];
        return FilterGroup.Passes(others, e, context, FilterGroup.AdmitsWeak(group));
    }
}
