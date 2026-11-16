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
/// condition reads it (the label's score, the zones entered by id; an attribute's value, its probability and word; a sentence's best score and
/// word, 1g D13).
/// </summary>
public sealed record ConditionExplained(int Index, string Kind, ConditionCheck State, double? Score = null, IReadOnlyList<string>? ZonesEntered = null,
    string? Value = null, string? Word = null);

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
        // A read event's object stands for its objects where the filter binds it (1g D4).
        FilterObject[] objects = [.. FilterGroup.ObjectsOf(conditions.All, e)];
        FilterObject? first = objects.Length > 0 ? objects[0] : null;
        bool inherited = FilterGroup.InheritedBy(conditions.All, bound: false);
        return
        [
            .. conditions.All.Select((condition, index) => condition switch
            {
                LabelCondition => new ConditionExplained(index, condition.Kind, One(condition, e, objects, context, inherited), Score: first?.Score),
                ZoneCondition => new ConditionExplained(index, condition.Kind, One(condition, e, objects, context, inherited), ZonesEntered: first?.ZonesEntered ?? []),
                AttributeCondition attribute => Attribute(index, attribute, e, context),
                DescribesCondition describes => describes.Best(e, context) is { } best
                    ? new ConditionExplained(index, condition.Kind, One(condition, e, objects, context, inherited), Score: best.Score, Word: best.Word)
                    : new ConditionExplained(index, condition.Kind, One(condition, e, objects, context, inherited)),
                _ => new ConditionExplained(index, condition.Kind, One(condition, e, objects, context, inherited)),
            }),
        ];
    }

    /// <summary>An attribute's condition with the event's value of it, that value's probability and its word; none when the event names no value.</summary>
    private static ConditionExplained Attribute(int index, AttributeCondition attribute, FilterEvent e, FilterContext context)
    {
        ConditionCheck state = Of(attribute.Passes(e, context));
        if (AttributeCondition.ValueOf(e.Data, attribute.Attribute) is not { } value)
        {
            return new ConditionExplained(index, attribute.Kind, state);
        }

        double? score = AttributeCondition.ConfidenceOf(e.Data, attribute.Attribute);
        return new ConditionExplained(index, attribute.Kind, state, Score: score, Value: value, Word: score is { } p ? AttributeCondition.WordOf(p) : null);
    }

    private static ConditionCheck One(FilterCondition condition, FilterEvent e, FilterObject[] objects, FilterContext context, bool inherited) => condition switch
    {
        _ when IsStateful(condition) => ConditionCheck.CountedAtTheTime,
        // Its OR groups inherit only a read the top group holds itself (1g D4).
        AnyOfCondition anyOf => AnyOf(anyOf, e, context, inherited),
        EventCondition onEvent => Of(onEvent.Passes(e, context)),
        ObjectCondition onObject => Of(objects.Any(o => onObject.Passes(o, context))),
        _ => ConditionCheck.NotMatched,
    };

    /// <summary>
    /// Matched when some group passes whole; else counted at the time when some group passes all but its stateful conditions; else not matched.
    /// </summary>
    private static ConditionCheck AnyOf(AnyOfCondition anyOf, FilterEvent e, FilterContext context, bool bound)
    {
        var counted = false;
        foreach (IReadOnlyList<FilterCondition> group in anyOf.Groups)
        {
            FilterCondition[] stateless = [.. group.Where(condition => !IsStateful(condition))];
            if (!FilterGroup.Passes(stateless, e, context, FilterGroup.AdmitsWeak(stateless), bound))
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
