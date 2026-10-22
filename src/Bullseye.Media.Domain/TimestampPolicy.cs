namespace Bullseye.Media.Domain;

/// <summary>Whose timestamps a stream's frames are given: <c>cameras.timestamps</c>.</summary>
public enum TimestampPolicy
{
    /// <summary>The camera's own, until its clock is found to run at the wrong rate; then corrected, and last of all the time of arrival.</summary>
    Auto = 0,

    /// <summary>Always the camera's own RTP timestamps, however fast or slow its clock runs.</summary>
    Camera = 1,

    /// <summary>Always the time the frames arrived, smoothed.</summary>
    Arrival = 2,
}

/// <summary>How a stream's times are made at this moment.</summary>
public enum ClockCorrectionMode
{
    /// <summary>The camera's timestamps as they are.</summary>
    None = 0,

    /// <summary>The camera's timestamps, scaled by the rate its clock was measured to run at.</summary>
    RateCorrected = 1,

    /// <summary>The camera's timestamps are of no use: frames are stamped by their arrival, smoothed.</summary>
    ArrivalStamped = 2,
}

/// <summary>
/// What a timeline is doing about its camera's clock, for the log and the health alert.
/// <paramref name="MediaRate"/> is how much media time passes per second of real time (0.52 for a clock that runs
/// at about half the speed); 1 when nothing is corrected.
/// </summary>
public readonly record struct ClockCorrection(ClockCorrectionMode Mode, double MediaRate)
{
    public static ClockCorrection None { get; } = new(ClockCorrectionMode.None, 1);

    public bool IsActive => Mode != ClockCorrectionMode.None;
}
