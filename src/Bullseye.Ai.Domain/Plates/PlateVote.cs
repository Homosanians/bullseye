namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The vote across a job's frames (1f Task 11, D19): for each slot, each character's weight is the sum of the confidences of the reads
/// that put it there; the heaviest wins. Its confidence is its weight over the number of reads, so a character every read agrees on keeps
/// their mean confidence and one the reads disagree on loses the dissenters' share. The voted text's confidence is the lowest of its
/// characters' (<see cref="PlateRead.Confidence"/>). Slots are voted as they are, the pad included, so reads of one fixed-slot reader
/// line up without aligning them. Pure.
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
            var weights = new List<(char Character, double Weight)>();
            foreach (PlateRead read in counted)
            {
                PlateSlot slot = read.Slots[i];
                int at = weights.FindIndex(each => each.Character == slot.Character);
                if (at < 0)
                {
                    weights.Add((slot.Character, slot.Confidence));
                }
                else
                {
                    weights[at] = (slot.Character, weights[at].Weight + slot.Confidence);
                }
            }

            (char character, double weight) = weights[0];
            foreach ((char c, double w) in weights)
            {
                if (w > weight)
                {
                    (character, weight) = (c, w);
                }
            }

            voted[i] = new PlateSlot(character, weight / counted.Length);
        }

        return new PlateRead(voted, counted[0].Pad);
    }
}
