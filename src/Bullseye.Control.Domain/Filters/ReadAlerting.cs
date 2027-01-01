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
        return context.Alerting && Says(e, FilterEvent.UncalibratedKey);
    }

    /// <summary>
    /// Whether a condition on who a read names (<see cref="IdentityMatchCondition"/>) must refuse <paramref name="e"/> in this reading: as
    /// <see cref="Refuses"/>, and a read the module is not sure of (<see cref="FilterEvent.LowKey"/>) or one of old footage
    /// (<see cref="ListMatchCondition.QuietKey"/>), as a list's notice refuses them.
    /// </summary>
    public static bool RefusesName(FilterEvent e, FilterContext context) =>
        Refuses(e, context) || context.Alerting && (Says(e, FilterEvent.LowKey) || Says(e, ListMatchCondition.QuietKey));

    private static bool Says(FilterEvent e, string key) => e.Data.TryGetValue(key, out string? flag) && flag == "true";
}
