namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The joint decoding of one plate's frames (the plate consensus comparison, 2026-11-16; owner's approval of the same day). The frames' reads
/// of one reader are pooled before the formats are decoded, not voted after:
/// <list type="bullet">
/// <item>Each slot takes the weighted mean of the frames' log-probabilities, renormalised: a
/// tempered product of the frames. A frame that dropped a character in a short burst still gives it much of its slot, which a vote of
/// the likeliest characters throws away; so the frame that saw it outvotes the burst.</item>
/// <item>Each frame weighs <c>exp(-gap / </c><see cref="Temperature"/><c>)</c>, its gap measured from the least of the frames': a frame
/// the formats fit counts fully, one they fit badly counts little. Not by confidence: the comparison's wrong reads were surer than its right
/// ones, and weighting by confidence lost a third of the exact reads. A frame no format was tried on (an infinite gap) counts for nothing,
/// unless no frame was.</item>
/// <item>Only frames of one shape are pooled (the fixed-slot reader's alphabet, pad and slots), those of the shape most frames have.</item>
/// <item>The pooled read is decoded once, as a frame's read is (<see cref="PlateDecoder"/>).</item>
/// <item>Fixed-slot reads only: a CTC reader's reads stay on the vote (<see cref="PlateVote"/>) until a CTC pooling is measured.</item>
/// </list>
/// Pure.
/// </summary>
public static class PlateConsensus
{
    /// <summary>
    /// The gap that cuts a frame's weight by e (log-probability per slot). Set before the comparison measured it: 0.02 and 0.1 gave the same
    /// reads within a point. Not a setting: like <see cref="PlateDecoder.Gate"/> it is the reader's calibration.
    /// </summary>
    public const double Temperature = 0.05;

    /// <summary>The least probability counted, as the decoder's.</summary>
    private const double Floor = 1e-9;

    /// <summary>The frames' fixed-slot reads decoded jointly into the best-fitting of <paramref name="formats"/>; null for no frames.</summary>
    public static PlateDecoded? Of(IReadOnlyList<(PlateOutput Output, double Gap)> frames, IReadOnlyList<PlateFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        return Pool(frames) is { } pooled ? PlateDecoder.Decode(pooled.Output, formats) : null;
    }

    /// <summary>The pooled fixed-slot read and how many frames went into it; null for no frames.</summary>
    public static (PlateOutput Output, int Frames)? Pool(IReadOnlyList<(PlateOutput Output, double Gap)> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            return null;
        }

        (PlateOutput Output, double Gap)[] pooled = [.. frames
            .GroupBy(frame => (frame.Output.Alphabet, frame.Output.Pad, frame.Output.Slots))
            .OrderByDescending(group => group.Count())
            .First()];
        PlateOutput like = pooled[0].Output;
        int classes = like.Alphabet.Length;
        double[] weights = Weights([.. pooled.Select(frame => frame.Gap)]);
        double whole = weights.Sum();
        float[] probabilities = new float[like.Slots * classes];
        double[] logs = new double[classes];
        for (int s = 0; s < like.Slots; s++)
        {
            for (int c = 0; c < classes; c++)
            {
                double sum = 0;
                for (int f = 0; f < pooled.Length; f++)
                {
                    sum += weights[f] * Math.Log(Math.Max(Floor, pooled[f].Output.Probability(s, c)));
                }

                logs[c] = sum / whole;
            }

            double most = logs.Max(), total = logs.Sum(log => Math.Exp(log - most));
            for (int c = 0; c < classes; c++)
            {
                probabilities[(s * classes) + c] = (float)(Math.Exp(logs[c] - most) / total);
            }
        }

        return (new PlateOutput(like.Alphabet, like.Pad, like.Slots, probabilities), pooled.Length);
    }

    /// <summary>Each frame's weight by its gap (<see cref="Temperature"/>), from the least finite gap; all 1 when none is finite.</summary>
    public static double[] Weights(IReadOnlyList<double> gaps)
    {
        ArgumentNullException.ThrowIfNull(gaps);
        double least = gaps.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Min();
        return double.IsNaN(least)
            ? [.. gaps.Select(_ => 1.0)]
            : [.. gaps.Select(gap => double.IsFinite(gap) ? Math.Exp(-(Math.Max(gap, least) - least) / Temperature) : 0)];
    }
}
