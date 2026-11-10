namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The vote across a job's frames (1f Task 11, D19). A fixed-slot reader puts a plate's characters left-aligned in its slots, so a frame
/// that misses or adds one character shifts every slot after it: reads are not voted slot by slot but by character, each aligned to an
/// anchor first.
/// <list type="bullet">
/// <item>Only reads with the slot count most reads have are counted (one reader per job gives one count; a tie goes to the larger
/// count), and of those only the ones with a character.</item>
/// <item>The anchor is the read closest to all the others: the least sum of edit distances to them, each weighted by that read's own
/// confidence (a sure read pulls harder). A tie goes to the longer text, then the surer read, then the text first in ordinal order,
/// so the order the frames came in never changes the answer.</item>
/// <item>Each read is aligned to the anchor by the least edits. At each of the anchor's characters it shows a character (the same or
/// another) or none (it missed it). A character it has that the anchor lacks is dissent: its confidence is added to the whole weight
/// of the anchor's character before it (the first, at the start), so it lowers that character's share.</item>
/// <item>At each of the anchor's characters each character's weight is the sum of the confidences of the reads that show it there; "none"
/// weighs the read's own confidence (<see cref="PlateRead.Confidence"/>). The heaviest wins (a tie goes to a character over none, then
/// to the lower character); when "none" wins, the character is dropped. Its confidence is its share of the whole weight there times
/// the confidence-weighted mean confidence of the reads that chose it (together: the sum of their squared confidences over the sum of
/// all the weight there).</item>
/// </list>
/// One read, or reads that all agree, keep exactly the reader's own confidence, so the per-read calibration of
/// <c>plates.min_confidence</c> (Task 1) carries over; a dissenting frame lowers it by its weight only, so a doubtful frame costs little
/// and a sure one that disagrees costs much. The voted text's confidence is the lowest of its characters' (<see cref="PlateRead.Confidence"/>).
/// Pure.
/// </summary>
public static class PlateVote
{
    /// <summary>Costs and weights closer than this are a tie.</summary>
    private const double Tie = 1e-9;

    /// <summary>The voted read, or null for no reads. When no counted read has a character, the first counted read is the answer.</summary>
    public static PlateRead? Of(IReadOnlyList<PlateRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Count == 0)
        {
            return null;
        }

        int slots = reads.GroupBy(read => read.Slots.Count).OrderByDescending(group => group.Count()).ThenByDescending(group => group.Key).First().Key;
        PlateRead[] counted = [.. reads.Where(read => read.Slots.Count == slots)];
        PlateRead[] read = [.. counted.Where(each => each.Text.Length > 0)];
        if (read.Length == 0)
        {
            return counted[0];
        }

        char pad = read[0].Pad;
        PlateSlot[][] texts = [.. read.Select(each => each.Slots.Where(slot => slot.Character != each.Pad).ToArray())];
        double[] weights = [.. read.Select(each => each.Confidence)];
        PlateSlot[] anchor = texts[Anchor(texts, weights)];
        var tallies = new List<(char Character, double Weight, double Squares)>[anchor.Length];
        for (int i = 0; i < anchor.Length; i++)
        {
            tallies[i] = [];
        }

        double[] totals = new double[anchor.Length];
        for (int r = 0; r < texts.Length; r++)
        {
            (PlateSlot?[] aligned, List<(int Column, PlateSlot Slot)> added) = Align(texts[r], anchor);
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

            foreach ((int column, PlateSlot slot) in added)
            {
                totals[column] += slot.Confidence;
            }
        }

        var voted = new List<PlateSlot>(Math.Max(anchor.Length, slots));
        for (int i = 0; i < anchor.Length; i++)
        {
            (char character, double _, double squares) = Winner(tallies[i], pad);

            // weight / total (the share) times squares / weight (the weighted mean of the reads that chose it).
            if (character != pad)
            {
                voted.Add(new PlateSlot(character, totals[i] > 0 ? squares / totals[i] : 0));
            }
        }

        while (voted.Count < slots)
        {
            voted.Add(new PlateSlot(pad, 1));
        }

        return new PlateRead(voted, pad);
    }

    /// <summary>The heaviest of a tally; a tie goes to a character over none (the pad), then to the lower character.</summary>
    private static (char Character, double Weight, double Squares) Winner(List<(char Character, double Weight, double Squares)> tally, char pad)
    {
        (char Character, double Weight, double Squares) best = tally[0];
        foreach ((char Character, double Weight, double Squares) each in tally.Skip(1))
        {
            bool heavier = each.Weight > best.Weight + Tie;
            bool tied = Math.Abs(each.Weight - best.Weight) <= Tie;
            bool before = best.Character == pad ? each.Character != pad || each.Character < best.Character
                : each.Character != pad && each.Character < best.Character;
            if (heavier || (tied && before))
            {
                best = each;
            }
        }

        return best;
    }

    /// <summary>The index of the text with the least confidence-weighted sum of edit distances to the others; ties as the summary says.</summary>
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

            if (cost < bestCost - Tie || (Math.Abs(cost - bestCost) <= Tie && Before(i, best, texts, weights)))
            {
                (best, bestCost) = (i, cost);
            }
        }

        return best;
    }

    /// <summary>Whether text <paramref name="i"/> wins a tie of cost over text <paramref name="j"/>: longer, then surer, then first in ordinal order.</summary>
    private static bool Before(int i, int j, PlateSlot[][] texts, double[] weights)
    {
        if (texts[i].Length != texts[j].Length)
        {
            return texts[i].Length > texts[j].Length;
        }

        if (Math.Abs(weights[i] - weights[j]) > Tie)
        {
            return weights[i] > weights[j];
        }

        return string.CompareOrdinal(new string([.. texts[i].Select(slot => slot.Character)]), new string([.. texts[j].Select(slot => slot.Character)])) < 0;
    }

    /// <summary>
    /// The read aligned to the anchor by the least edits: for each of the anchor's characters, the read's character there, or null where
    /// the read has none; and the read's characters the anchor lacks, each with the anchor's character before it (0 at the start). Of
    /// equal alignments the one that keeps characters paired (a substitution) is taken before a miss and an addition.
    /// </summary>
    private static (PlateSlot?[] Aligned, List<(int Column, PlateSlot Slot)> Added) Align(PlateSlot[] read, PlateSlot[] anchor)
    {
        int[,] d = Distances(read, anchor);
        var aligned = new PlateSlot?[anchor.Length];
        var added = new List<(int Column, PlateSlot Slot)>();
        int r = read.Length, a = anchor.Length;
        while (r > 0 || a > 0)
        {
            if (r > 0 && a > 0 && d[r, a] == d[r - 1, a - 1] + (read[r - 1].Character == anchor[a - 1].Character ? 0 : 1))
            {
                aligned[a - 1] = read[r - 1];
                r--;
                a--;
            }
            else if (a > 0 && d[r, a] == d[r, a - 1] + 1)
            {
                a--;
            }
            else
            {
                added.Add((Math.Max(0, a - 1), read[r - 1]));
                r--;
            }
        }

        return (aligned, added);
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
