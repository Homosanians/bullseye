namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// A track seen while its PTZ camera was turned away from its home view (D26; where it points not known counts as turned): the zones were
/// not checked, and a filter's zone stood for the whole picture unless the filter stays silent while the camera is turned.
/// Its event says so in its data, so the event card and its details can show it. Pure.
/// </summary>
public static class PtzTurned
{
    /// <summary>The event data fact that marks it, with the value <see cref="Yes"/>.</summary>
    public const string Data = "ptzAway";

    public const string Yes = "true";

    /// <summary>Whether an event's data says the camera was turned.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) =>
        data is not null && data.TryGetValue(Data, out string? value) && string.Equals(value, Yes, StringComparison.Ordinal);
}
