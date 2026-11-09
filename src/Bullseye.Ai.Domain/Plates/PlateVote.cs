namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The vote across a job's frames (1f Task 11, D19): for each slot, each character's weight is the sum of the confidences of the reads
/// that put it there; the heaviest wins. Its confidence is its share of the slot's whole weight times the confidence-weighted mean
/// confidence of the reads that chose it (together: the sum of their squared confidences over the sum of all the slot's). One read, or reads that all agree, keep exactly the reader's own confidence, so the per-read calibration of
/// <c>plates.min_confidence</c> (Task 1) carries over; a dissenting frame lowers it by its weight only, so a doubtful frame costs little
/// and a sure one that disagrees costs much. The voted text's confidence is the lowest of its characters' (<see cref="PlateRead.Confidence"/>).
/// Slots are voted as they are, the pad included, so reads of one fixed-slot reader line up without aligning them. Pure.
/// </summary>
public static class PlateVote
{
    /// <summary>
    /// The voted read, or null for no reads. Only reads with the slot count most reads have are counted (one reader per job gives one
    /// count); a tie of characters goes to the one met first.
    /// </summary>
    public static PlateRead? Of(IReadOnlyList<PlateRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Count == 0)
        {
            return null;
        }

        int slots = reads.GroupBy(read => read.Slots.Count).OrderByDescending(group => group.Count()).First().Key;
        PlateRead[] counted = [.. reads.Where(read => read.Slots.Count == slots)];
        var voted = new PlateSlot[slots];
        for (int i = 0; i < slots; i++)
        {
            var weights = new List<(char Character, double Weight, double Squares)>();
            double total = 0;
            foreach (PlateRead read in counted)
            {
                PlateSlot slot = read.Slots[i];
                total += slot.Confidence;
                int at = weights.FindIndex(each => each.Character == slot.Character);
                if (at < 0)
                {
                    weights.Add((slot.Character, slot.Confidence, slot.Confidence * slot.Confidence));
                }
                else
                {
                    weights[at] = (slot.Character, weights[at].Weight + slot.Confidence, weights[at].Squares + (slot.Confidence * slot.Confidence));
                }
            }

            (char character, double weight, double squares) = weights[0];
            foreach ((char c, double w, double q) in weights)
            {
                if (w > weight)
                {
                    (character, weight, squares) = (c, w, q);
                }
            }

            // weight / total (the share) times squares / weight (the weighted mean of the reads that chose it).
            voted[i] = new PlateSlot(character, total > 0 ? squares / total : 0);
        }

        return new PlateRead(voted, counted[0].Pad);
    }
}
