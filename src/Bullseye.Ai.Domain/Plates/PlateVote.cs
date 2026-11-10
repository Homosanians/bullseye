namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The vote across a job's frames (1f Task 11, D19). A fixed-slot reader puts a plate's characters left-aligned in its slots, so a frame
/// that misses or adds one character shifts every slot after it: reads are not voted slot by slot but by character, each aligned to an
/// anchor first.
/// <list type="bullet">
/// <item>The anchor is the read closest to all the others: the least sum of edit distances to them, each weighted by that read's own
/// confidence (a sure read pulls harder); a tie goes to the surer read, then to the one met first.</item>
/// <item>Each read is aligned to the anchor by the least edits. At each of the anchor's characters it shows a character (the same or
/// another) or none (it missed it); a character it has that the anchor lacks is left out.</item>
/// <item>At each of the anchor's characters each character's weight is the sum of the confidences of the reads that show it there; "none"
/// weighs the read's own confidence (<see cref="PlateRead.Confidence"/>). The heaviest wins; when "none" wins, the character is dropped.
/// Its confidence is its share of the whole weight there times the confidence-weighted mean confidence of the reads that chose it
/// (together: the sum of their squared confidences over the sum of all the weight there).</item>
/// </list>
/// One read, or reads that all agree, keep exactly the reader's own confidence, so the per-read calibration of
/// <c>plates.min_confidence</c> (Task 1) carries over; a dissenting frame lowers it by its weight only, so a doubtful frame costs little
/// and a sure one that disagrees costs much. The voted text's confidence is the lowest of its characters' (<see cref="PlateRead.Confidence"/>).
/// Pure.
/// </summary>
public static class PlateVote
{
    /// <summary>Anchor costs closer than this are a tie.</summary>
    private const double Tie = 1e-9;

    /// <summary>The voted read, or null for no reads. Reads without a character take no part; when none has one, the first read is the answer.</summary>
    public static PlateRead? Of(IReadOnlyList<PlateRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Count == 0)
        {
            return null;
        }

        char pad = reads[0].Pad;
        PlateSlot[][] texts = [.. reads.Select(read => read.Slots.Where(slot => slot.Character != read.Pad).ToArray()).Where(text => text.Length > 0)];
        if (texts.Length == 0)
        {
            return reads[0];
        }

        double[] weights = [.. texts.Select(text => text.Min(slot => slot.Confidence))];
        PlateSlot[] anchor = texts[Anchor(texts, weights)];
        var tallies = new List<(char Character, double Weight, double Squares)>[anchor.Length];
        for (int i = 0; i < anchor.Length; i++)
        {
            tallies[i] = [];
        }

        double[] totals = new double[anchor.Length];
        for (int r = 0; r < texts.Length; r++)
        {
            PlateSlot?[] aligned = Align(texts[r], anchor);
            for (int i = 0; i < anchor.Length; i++)
            {
                // A character the read missed is a vote for none (the pad), weighing the read's own confidence.
                PlateSlot shown = aligned[i] ?? new PlateSlot(pad, weights[r]);
                totals[i] += shown.Confidence;
                List<(char Character, double Weight, double Squares)> tally = tallies[i];
                int at = tally.FindIndex(each => each.Character == shown.Character);
                double square = shown.Confidence * shown.Confidence;
                if (at < 0)
                {
                    tally.Add((shown.Character, shown.Confidence, square));
                }
                else
                {
                    tally[at] = (shown.Character, tally[at].Weight + shown.Confidence, tally[at].Squares + square);
                }
            }
        }

        var voted = new List<PlateSlot>(Math.Max(anchor.Length, reads[0].Slots.Count));
        for (int i = 0; i < anchor.Length; i++)
        {
            (char character, double weight, double squares) = tallies[i][0];
            foreach ((char c, double w, double q) in tallies[i])
            {
                if (w > weight)
                {
                    (character, weight, squares) = (c, w, q);
                }
            }

            // weight / total (the share) times squares / weight (the weighted mean of the reads that chose it).
            if (character != pad)
            {
                voted.Add(new PlateSlot(character, totals[i] > 0 ? squares / totals[i] : 0));
            }
        }

        while (voted.Count < reads[0].Slots.Count)
        {
            voted.Add(new PlateSlot(pad, 1));
        }

        return new PlateRead(voted, pad);
    }

    /// <summary>The index of the text with the least confidence-weighted sum of edit distances to the others; ties to the surer, then the first.</summary>
    private static int Anchor(PlateSlot[][] texts, double[] weights)
    {
        int best = 0;
        double bestCost = double.MaxValue;
        for (int i = 0; i < texts.Length; i++)
        {
            double cost = 0;
            for (int j = 0; j < texts.Length; j++)
            {
                cost += i == j ? 0 : weights[j] * Distances(texts[j], texts[i])[texts[j].Length, texts[i].Length];
            }

            if (cost < bestCost - Tie || (Math.Abs(cost - bestCost) <= Tie && weights[i] > weights[best]))
            {
                (best, bestCost) = (i, cost);
            }
        }

        return best;
    }

    /// <summary>
    /// The read aligned to the anchor by the least edits: for each of the anchor's characters, the read's character there, or null where the
    /// read has none. Of equal alignments the one that keeps characters paired (a substitution) is taken before a miss and an addition.
    /// </summary>
    private static PlateSlot?[] Align(PlateSlot[] read, PlateSlot[] anchor)
    {
        int[,] d = Distances(read, anchor);
        var aligned = new PlateSlot?[anchor.Length];
        int r = read.Length, a = anchor.Length;
        while (r > 0 && a > 0)
        {
            int pair = d[r - 1, a - 1] + (read[r - 1].Character == anchor[a - 1].Character ? 0 : 1);
            if (d[r, a] == pair)
            {
                aligned[a - 1] = read[r - 1];
                r--;
                a--;
            }
            else if (d[r, a] == d[r, a - 1] + 1)
            {
                a--;
            }
            else
            {
                r--;
            }
        }

        return aligned;
    }

    /// <summary>The edit distances (one per miss, addition or substitution) between every start of <paramref name="read"/> and of <paramref name="anchor"/>.</summary>
    private static int[,] Distances(PlateSlot[] read, PlateSlot[] anchor)
    {
        var d = new int[read.Length + 1, anchor.Length + 1];
        for (int r = 0; r <= read.Length; r++)
        {
            d[r, 0] = r;
        }

        for (int a = 0; a <= anchor.Length; a++)
        {
            d[0, a] = a;
        }

        for (int r = 1; r <= read.Length; r++)
        {
            for (int a = 1; a <= anchor.Length; a++)
            {
                int pair = d[r - 1, a - 1] + (read[r - 1].Character == anchor[a - 1].Character ? 0 : 1);
                d[r, a] = Math.Min(pair, Math.Min(d[r - 1, a], d[r, a - 1]) + 1);
            }
        }

        return d;
    }
}
