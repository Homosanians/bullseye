namespace Bullseye.Control.Domain.Filters;

/// <summary>What re-checking one condition against one stored event can say of it.</summary>
public enum ConditionCheck
{
    Matched,
    NotMatched,

    /// <summary>A stateful condition (dwell, moving, first step, count, line): it read facts a track gathered as it went, so it is not re-checked.</summary>
    CountedAtTheTime,
}

/// <summary>
/// One condition of a filter as re-checked: its place in the filter, its kind, what the check says, and what the event's object had where the
/// condition reads it (the label's score, the zones entered by id).
/// </summary>
public sealed record ConditionExplained(int Index, string Kind, ConditionCheck State, double? Score = null, IReadOnlyList<string>? ZonesEntered = null);

/// <summary>
/// "Why is this here?" worked out on demand (no new storage per event): each condition of a filter re-checked against one
/// stored event by the condition's own in-memory form, the one subscriptions and rules use. A stateful condition is never guessed from the one
/// event: it is <see cref="ConditionCheck.CountedAtTheTime"/>.
/// </summary>
public static class FilterExplain
{
    /// <summary>The kinds that read facts a track gathered as it went (the web's <c>FACT_KINDS</c>).</summary>
    public static bool IsStateful(FilterCondition condition) =>
        condition is DwellCondition or MovingCondition or FirstStepCondition or CountCondition or LineCrossedCondition;

    /// <summary>Each condition of the filter, in its order.</summary>
    public static IReadOnlyList<ConditionExplained> Check(FilterConditions conditions, FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        FilterObject? first = e.Objects.Count > 0 ? e.Objects[0] : null;
        return
        [
            .. conditions.All.Select((condition, index) => condition switch
            {
                LabelCondition => new ConditionExplained(index, condition.Kind, One(condition, e, context), Score: first?.Score),
                ZoneCondition => new ConditionExplained(index, condition.Kind, One(condition, e, context), ZonesEntered: first?.ZonesEntered ?? []),
                _ => new ConditionExplained(index, condition.Kind, One(condition, e, context)),
            }),
        ];
    }

    private static ConditionCheck One(FilterCondition condition, FilterEvent e, FilterContext context) => condition switch
    {
        _ when IsStateful(condition) => ConditionCheck.CountedAtTheTime,
        AnyOfCondition anyOf => AnyOf(anyOf, e, context),
        EventCondition onEvent => Of(onEvent.Passes(e, context)),
        ObjectCondition onObject => Of(e.Objects.Any(o => onObject.Passes(o, context))),
        _ => ConditionCheck.NotMatched,
    };

    /// <summary>
    /// Matched when some group passes whole; else counted at the time when some group passes all but its stateful conditions; else not matched.
    /// </summary>
    private static ConditionCheck AnyOf(AnyOfCondition anyOf, FilterEvent e, FilterContext context)
    {
        var counted = false;
        foreach (IReadOnlyList<FilterCondition> group in anyOf.Groups)
        {
            FilterCondition[] stateless = [.. group.Where(condition => !IsStateful(condition))];
            if (!FilterGroup.Passes(stateless, e, context))
            {
                continue;
            }

            if (stateless.Length == group.Count)
            {
                return ConditionCheck.Matched;
            }

            counted = true;
        }

        return counted ? ConditionCheck.CountedAtTheTime : ConditionCheck.NotMatched;
    }

    private static ConditionCheck Of(bool passes) => passes ? ConditionCheck.Matched : ConditionCheck.NotMatched;
}
