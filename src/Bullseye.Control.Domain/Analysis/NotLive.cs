namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// Events that were never live: one found by a second look at the recording (<see cref="FoundLater"/>), or one reported only as its track
/// ended (<see cref="LateKept"/>). They are kept and listed like any other, and no one is told of them as they happen: no notice, and
/// nothing to a program that follows live. Pure.
/// </summary>
public static class NotLive
{
    /// <summary>Whether an event's data marks it as one that was never live.</summary>
    public static bool Of(IReadOnlyDictionary<string, string>? data) => FoundLater.Of(data) || LateKept.Of(data);
}
