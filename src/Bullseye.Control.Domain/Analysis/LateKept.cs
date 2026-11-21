namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// A detection the AI host reported only as its track ended, short of D23's moved test (<c>late_kept</c>): a track autotrack followed, or a person a PTZ move
/// ended. It is an event like any other, kept and found by search as any other, and its footage is kept as any event's. Its path was never read live and
/// holds autotrack's own moves, so it tells no one, takes no critical urgency and starts no autotrack. Pure.
/// </summary>
public static class LateKept
{
    /// <summary>The event data fact that marks it, with the value <see cref="Yes"/>.</summary>
    public const string Data = "lateKept";

    public const string Yes = "true";

    /// <summary>Whether an event's data marks it kept late.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) =>
        data is not null && data.TryGetValue(Data, out string? value) && string.Equals(value, Yes, StringComparison.Ordinal);
}
