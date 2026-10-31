namespace Bullseye.Media.Audio;

/// <summary>
/// Converts mono 16-bit samples from one rate to another with a windowed-sinc polyphase filter, which also low-passes
/// below the lower rate's Nyquist frequency when going down. One instance is one stream: it keeps the last input
/// samples and the output phase across calls, so a stream fed in pieces comes out as if fed whole. The output lags the
/// input by half the filter's length. Nothing is allocated per call.
/// </summary>
public sealed class Resampler
{
    /// <summary>Zero crossings of the sinc on each side of the centre, at the lower rate.</summary>
    private const int ZeroCrossings = 8;

    /// <summary>The passband edge, as a fraction of the lower rate's Nyquist frequency.</summary>
    private const double Passband = 0.9;

    private readonly int up;
    private readonly int down;
    private readonly int half;
    private readonly int taps;

    /// <summary>One filter per output phase, <see cref="taps"/> coefficients each, phase after phase.</summary>
    private readonly float[] filters;

    /// <summary>The last <see cref="taps"/> input samples, oldest first.</summary>
    private readonly short[] history;

    /// <summary>The next output's left input sample, relative to the start of the next call's input (negative: history).</summary>
    private long position;

    /// <summary>The next output's offset past <see cref="position"/>, in 1/<see cref="up"/> of an input sample.</summary>
    private int phase;

    /// <summary>A resampler from <paramref name="fromRate"/> to <paramref name="toRate"/> hertz.</summary>
    public Resampler(int fromRate, int toRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fromRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(toRate);

        int divisor = GreatestCommonDivisor(fromRate, toRate);
        up = toRate / divisor;
        down = fromRate / divisor;
        if (up > 1000)
        {
            throw new ArgumentException($"{fromRate} to {toRate} Hz needs {up} filter phases; the rates are too far from a simple ratio.", nameof(toRate));
        }

        FromRate = fromRate;
        ToRate = toRate;

        // The cutoff, as a fraction of the input's Nyquist: the input's own when going up, the output's when going down.
        double scale = Math.Min(1.0, (double)toRate / fromRate) * Passband;
        half = (int)Math.Ceiling(ZeroCrossings / scale);
        taps = 2 * half;
        filters = new float[up * taps];
        for (int p = 0; p < up; p++)
        {
            double fraction = (double)p / up;
            double sum = 0;
            for (int k = 0; k < taps; k++)
            {
                double distance = k - half + 1 - fraction;
                double value = scale * Sinc(scale * distance) * Blackman(distance / half);
                filters[(p * taps) + k] = (float)value;
                sum += value;
            }

            // Unit gain at DC for every phase.
            for (int k = 0; k < taps; k++)
            {
                filters[(p * taps) + k] = (float)(filters[(p * taps) + k] / sum);
            }
        }

        history = new short[taps];
        position = 0;
    }

    /// <summary>The input rate in hertz.</summary>
    public int FromRate { get; }

    /// <summary>The output rate in hertz.</summary>
    public int ToRate { get; }

    /// <summary>
    /// The most samples one <see cref="Process"/> call can give for <paramref name="inputLength"/> samples in: the
    /// output span must hold this many.
    /// </summary>
    public int MaxOutputFor(int inputLength) => (int)(((long)inputLength * up / down) + 1);

    /// <summary>
    /// Takes all of <paramref name="input"/> and writes the samples it completes into <paramref name="output"/>,
    /// which must hold <see cref="MaxOutputFor"/> of the input's length. Returns how many it wrote.
    /// </summary>
    public int Process(ReadOnlySpan<short> input, Span<short> output)
    {
        int count = OutputsFor(input.Length);
        if (output.Length < count)
        {
            throw new ArgumentException($"{input.Length} samples in give {count} out; the output holds {output.Length}.", nameof(output));
        }

        ReadOnlySpan<float> allFilters = filters;
        for (int n = 0; n < count; n++)
        {
            ReadOnlySpan<float> filter = allFilters.Slice(phase * taps, taps);
            long first = position - half + 1;
            double sum = 0;
            for (int k = 0; k < taps; k++)
            {
                long index = first + k;
                short sample = index < 0 ? history[taps + (int)index] : input[(int)index];
                sum += filter[k] * sample;
            }

            output[n] = (short)Math.Clamp(Math.Round(sum), short.MinValue, short.MaxValue);
            phase += down;
            position += phase / up;
            phase %= up;
        }

        // Carry the position and the last samples into the next call.
        position -= input.Length;
        if (input.Length >= taps)
        {
            input[^taps..].CopyTo(history);
        }
        else
        {
            history.AsSpan(input.Length).CopyTo(history);
            input.CopyTo(history.AsSpan(taps - input.Length));
        }

        return count;
    }

    /// <summary>The outputs whose filter reaches no further than the last of <paramref name="inputLength"/> new samples.</summary>
    private int OutputsFor(int inputLength)
    {
        // Output n sits at (position·up + phase + n·down)/up and needs input up to position + half.
        long last = (long)inputLength - 1 - half;
        long limit = (last * up) + up - 1;
        long start = (position * up) + phase;
        return limit < start ? 0 : (int)(((limit - start) / down) + 1);
    }

    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    /// <summary>The Blackman window over -1..1.</summary>
    private static double Blackman(double x)
    {
        if (Math.Abs(x) >= 1)
        {
            return 0;
        }

        double t = Math.PI * (x + 1);
        return 0.42 - (0.5 * Math.Cos(t)) + (0.08 * Math.Cos(2 * t));
    }

    private static int GreatestCommonDivisor(int x, int y)
    {
        while (y != 0)
        {
            (x, y) = (y, x % y);
        }

        return x;
    }
}
