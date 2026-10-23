namespace Bullseye.Media.Retention;

/// <summary>
/// What <c>retention.high_quality_share</c> divides within a camera (<c>retention.quality_split</c>).
/// </summary>
public enum QualitySplit
{
    /// <summary>The share is the part of the history in which the main stream is kept (30%: main for 30% of the days sub covers).</summary>
    Time,

    /// <summary>The share is the part of the camera's space that holds the main stream.</summary>
    Space,
}
