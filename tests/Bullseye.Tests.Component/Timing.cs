namespace Bullseye.Tests.Component;

/// <summary>
/// How these tests judge timing: by the middle of many frames, never by the earliest or the
/// latest one. A single frame that the runner's scheduler or the simulator's ffmpeg held up
/// says nothing about the receiver; a middle value that is off says the timeline is.
/// </summary>
internal static class Timing
{
    public static double Median(IEnumerable<double> values) => Percentile([.. values], 50);

    /// <summary>The value below which the given share of the values lie.</summary>
    public static double Percentile(double[] values, int percent)
    {
        Assert.NotEmpty(values);
        double[] sorted = [.. values.Order()];
        return sorted[Math.Min(sorted.Length - 1, sorted.Length * percent / 100)];
    }
}
