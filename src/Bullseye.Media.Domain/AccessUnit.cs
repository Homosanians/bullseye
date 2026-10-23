namespace Bullseye.Media.Domain;

/// <summary>Which of a camera's streams a packet or segment belongs to.</summary>
public enum StreamRole
{
    Main,
    Sub,
}

/// <summary>
/// One encoded frame, already placed on the unified timeline. This is the normalized
/// form every ingest driver produces. <paramref name="Data"/> must not be changed
/// after the unit is handed over.
/// </summary>
public sealed record AccessUnit(MediaTime Time, bool IsKeyframe, ReadOnlyMemory<byte> Data)
{
    /// <summary>
    /// True when the timeline gave this frame its time by setting it from the clock, not by counting on from the frame
    /// before it: a re-anchor after a jump of the camera's timestamps, or the start of a clock-rate correction. The
    /// step from the frame before it is then a step of the timeline, not a length the camera's picture had. A recording
    /// ignores this (it keeps the time as it is); live view puts the frame right after the one before it.
    /// </summary>
    public bool TimelineBroke { get; init; }
}
