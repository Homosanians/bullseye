namespace Bullseye.Media.Domain;

/// <summary>
/// The range of a number of retention days, shared by the control plane's settings validator and the
/// media core's retention planner, so that a value the settings accept is never one the planner turns
/// into an invalid policy (which deletes nothing and lets the disk fill).
/// </summary>
public static class RetentionLimits
{
    public const int MinDays = 1;

    /// <summary>About 274 years: far beyond any disk, and well inside the arithmetic the planner does with days.</summary>
    public const int MaxDays = 100_000;
}
