namespace Bullseye.Media.Audio;

/// <summary>The Goertzel algorithm: the power of one frequency in a block of samples.</summary>
public static class Goertzel
{
    /// <summary>
    /// The mean-square power of <paramref name="frequency"/> in <paramref name="pcm"/>, in squared sample units: a sine
    /// of amplitude A at that frequency gives A²/2 over a whole number of its cycles. Zero for an empty block.
    /// </summary>
    public static double Power(ReadOnlySpan<short> pcm, int sampleRate, double frequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        if (pcm.IsEmpty)
        {
            return 0;
        }

        double coefficient = 2 * Math.Cos(2 * Math.PI * frequency / sampleRate);
        double previous = 0;
        double beforePrevious = 0;
        foreach (short sample in pcm)
        {
            double current = sample + (coefficient * previous) - beforePrevious;
            beforePrevious = previous;
            previous = current;
        }

        double squared = (previous * previous) + (beforePrevious * beforePrevious) - (coefficient * previous * beforePrevious);

        // |X(f)|² for a sine of amplitude A over N samples is (A·N/2)²; scaled by 2/N² it is A²/2, its mean square.
        return 2 * Math.Max(0, squared) / ((double)pcm.Length * pcm.Length);
    }
}
