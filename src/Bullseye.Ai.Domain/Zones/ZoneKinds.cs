namespace Bullseye.Ai.Domain.Zones;

/// <summary>
/// The kinds of a zone as the configuration names them: <c>zone</c>, <c>object_mask</c> and <c>motion_mask</c>. The names
/// from before it, <c>alert</c> and <c>exclude</c>, are still read as the kinds they became, so a configuration file written by an older
/// control host keeps its zones and masks.
/// </summary>
public static class ZoneKinds
{
    public const string Zone = "zone";
    public const string ObjectMask = "object_mask";
    public const string MotionMask = "motion_mask";

    /// <summary>A place: it tags the tracks that enter it.</summary>
    public static bool IsZone(string? kind) => kind is Zone or "alert";

    /// <summary>An object mask: a track of its labels is no detection while inside it.</summary>
    public static bool IsObjectMask(string? kind) => kind is ObjectMask or "exclude";

    /// <summary>A motion mask: the box's motion ignores it.</summary>
    public static bool IsMotionMask(string? kind) => kind is MotionMask;
}
