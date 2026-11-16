namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The one rule of a read's alerting (an uncalibrated reader's reads are recorded and searchable, but alert no one): a
/// read condition (<see cref="TextMatchCondition"/>, <see cref="ListMatchCondition"/>) refuses an event whose data marks it uncalibrated
/// (<see cref="FilterEvent.UncalibratedKey"/>) when the reading can alert (<see cref="FilterContext.Alerting"/>): notices, rules and
/// autotrack. Search, the feed and the explain view still match it. Pure.
/// </summary>
public static class ReadAlerting
{
    /// <summary>Whether a read condition must refuse <paramref name="e"/> in this reading.</summary>
    public static bool Refuses(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return context.Alerting && e.Data.TryGetValue(FilterEvent.UncalibratedKey, out string? flag) && flag == "true";
    }
}
