namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// What made a scene (1g D7): the interval timer, an event (a review item's start or a newly confirmed track), the end of a motion
/// episode, or a picture change at an interval tick. The scene scheduler queues a scene job for one of them, and its module's ingest
/// stores the scene with it.
/// </summary>
public static class SceneTriggers
{
    public const string Interval = "interval";
    public const string Event = "event";
    public const string Motion = "motion";
    public const string Change = "change";

    /// <summary>Every trigger a scene may carry.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal) { Interval, Event, Motion, Change };
}
