namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// What wakes a camera's detector (<c>detection.wake</c>): <see cref="Always"/> alone, or a set of <see cref="Motion"/> (the box's own
/// motion), <see cref="CameraEvents"/> (the camera's motion and object events) and <see cref="Sound"/> (the camera's audio alarm), with at
/// least one.
/// </summary>
public static class DetectorWake
{
    public const string Always = "always";
    public const string Motion = "motion";
    public const string CameraEvents = "camera_events";
    public const string Sound = "sound";

    /// <summary>Every value, in the order the settings list them.</summary>
    public static IReadOnlyList<string> All { get; } = [Always, Motion, CameraEvents, Sound];

    /// <summary>The starting value: the box's own motion. Sound is never in a starting value.</summary>
    public static IReadOnlyList<string> Default { get; } = [Motion];

    /// <summary>The values in plain words, for a message.</summary>
    public const string Words = "always, motion, camera_events or sound";

    /// <summary>True for one of <see cref="All"/>, spelled exactly.</summary>
    public static bool IsKnown(string? value) => value is Always or Motion or CameraEvents or Sound;

    /// <summary>Whether <paramref name="wake"/> holds <paramref name="value"/>.</summary>
    public static bool Has(IReadOnlyList<string> wake, string value)
    {
        ArgumentNullException.ThrowIfNull(wake);
        return wake.Contains(value, StringComparer.Ordinal);
    }

    /// <summary>
    /// The <c>motion_source</c> an AI host from before <c>detection.wake</c> understands: the box's motion alone is server, the camera's
    /// word alone (its events or its sound) is camera, both is both, and always is server, the nearest it has.
    /// </summary>
    public static string LegacyMotionSource(IReadOnlyList<string> wake)
    {
        ArgumentNullException.ThrowIfNull(wake);
        bool motion = Has(wake, Motion) || Has(wake, Always);
        bool camera = !Has(wake, Always) && (Has(wake, CameraEvents) || Has(wake, Sound));
        return motion && camera ? "both" : camera ? "camera" : "server";
    }
}
