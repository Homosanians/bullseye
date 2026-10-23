namespace Bullseye.Media.Domain;

/// <summary>
/// When a camera's clock is taken to run at the wrong rate. The defaults are meant for the cameras that are really broken
/// (cheap firmware that stamps a minute as half a minute: a rate near 0.5), and keep well away from what a loaded
/// receiver or a bursty network does to the arrival times, which can ramp a measured rate by a few percent.
/// </summary>
public sealed record ClockRateOptions
{
    /// <summary>Correction starts when the measured rate is at least this far from 1 (a share: 0.10 is 10 %), in the window and in both its halves.</summary>
    public double OffShare { get; init; } = 0.10;

    /// <summary>A corrected clock is let go when its measured rate has been within this share of 1 for a minute.</summary>
    public double BackToNormalShare { get; init; } = 0.03;

    /// <summary>The two halves of the window must agree within this share for the rate to count as steady.</summary>
    public double SteadyShare { get; init; } = 0.03;

    /// <summary>...or within this share of how far the rate is from 1 (12 %), whichever is more.</summary>
    public double SteadyOfDifference { get; init; } = 0.12;

    /// <summary>The window the rate is measured over must span at least this long. At most the estimator's window (160 s).</summary>
    public TimeSpan MinimumWindow { get; init; } = TimeSpan.FromSeconds(120);

    public static ClockRateOptions Default { get; } = new();
}
