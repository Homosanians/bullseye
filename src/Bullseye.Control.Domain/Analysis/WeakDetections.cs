namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// Weaker detections (filters rework F7; <c>detection.keep_weak</c>, off by default). With the setting on, the detector keeps
/// tracks down to <c>detection.weak_floor</c>, and a track that never passed the camera's threshold is weak for its whole life: its event
/// says so in its data and in <c>events.weak</c>, its object in <c>objects.weak</c>. A weak detection has no review item, so it makes no
/// timeline span and no alert. Every screen of today shows only what passes the camera's threshold; only a filter whose label condition asks
/// for a least confidence of its own (which may go down to the floor) finds weak detections.
/// </summary>
public static class WeakDetections
{
    /// <summary>The event data fact that marks a weak detection's event, with the value <see cref="Yes"/>.</summary>
    public const string Data = "weak";

    public const string Yes = "true";

    /// <summary>Whether an event's data marks it weak.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) =>
        data is not null && data.TryGetValue(Data, out string? value) && string.Equals(value, Yes, StringComparison.Ordinal);
}
