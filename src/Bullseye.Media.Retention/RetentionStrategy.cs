namespace Bullseye.Media.Retention;

/// <summary>
/// How footage ages out (<c>retention.strategy</c>). A policy that does not say is <see cref="Days"/>:
/// the strategy that deletes by a number of days is the one an older sender means.
/// </summary>
public enum RetentionStrategy
{
    /// <summary>Footage is kept for a number of days; space pressure takes the oldest first across cameras.</summary>
    Days,

    /// <summary>
    /// The space limit is shared between cameras by their measured bytes per day, and within a camera between the
    /// main and the sub stream by <c>retention.high_quality_share</c>.
    /// </summary>
    Space,
}
