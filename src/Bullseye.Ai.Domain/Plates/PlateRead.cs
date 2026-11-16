namespace Bullseye.Ai.Domain.Plates;

/// <summary>One slot of a fixed-slot plate read: the character it holds (the pad for none) and the reader's confidence in it, 0 to 1.</summary>
public readonly record struct PlateSlot(char Character, double Confidence);

/// <summary>
/// One read of one plate (D19): the reader's fixed slots, each with its character and confidence, the pad marking an empty slot.
/// <see cref="Text"/> is the characters without the pad; <see cref="Confidence"/> the lowest of their confidences and of the slot right
/// after the last of them, so one doubtful character makes the whole read doubtful, and so does a doubtful end.
/// </summary>
public sealed record PlateRead(IReadOnlyList<PlateSlot> Slots, char Pad)
{
    /// <summary>The characters of the slots that are not the pad, in order.</summary>
    public string Text => string.Concat(Slots.Where(slot => slot.Character != Pad).Select(slot => slot.Character));

    /// <summary>
    /// The lowest confidence of a character that is not the pad, and of the slot right after the last of them (the pad that ends the read),
    /// when there is one; 0 when there is no character. The end counts since the plate consensus spike (2026-11-16): a read that dropped
    /// its region's last digit holds the pad there at 0.6 to 1.0 while each of its characters is sure, and counting it cut the sure-wrong
    /// reads of its invented set by 27 %. A CTC read and a voted read pad at 1, so theirs is their characters' alone.
    /// </summary>
    public double Confidence
    {
        get
        {
            int last = -1;
            double least = double.PositiveInfinity;
            for (int i = 0; i < Slots.Count; i++)
            {
                if (Slots[i].Character != Pad)
                {
                    last = i;
                    least = Math.Min(least, Slots[i].Confidence);
                }
            }

            if (last < 0)
            {
                return 0;
            }

            return last + 1 < Slots.Count ? Math.Min(least, Slots[last + 1].Confidence) : least;
        }
    }
}

/// <summary>
/// What a fixed-slot reader gives for one plate (D19): for each of its <see cref="Slots"/>, a probability for every character of its
/// <see cref="Alphabet"/>, slot after slot; its <see cref="Pad"/> marks an empty slot. The formats are decoded from these
/// (<see cref="PlateDecoder"/>), never from the likeliest characters alone.
/// </summary>
public sealed class PlateOutput
{
    private readonly float[] _probabilities;

    /// <exception cref="ArgumentException">The probabilities are not <paramref name="slots"/> × the alphabet's length, or the pad is not in it.</exception>
    public PlateOutput(string alphabet, char pad, int slots, ReadOnlySpan<float> probabilities)
    {
        ArgumentNullException.ThrowIfNull(alphabet);
        if (slots < 0 || probabilities.Length != slots * alphabet.Length)
        {
            throw new ArgumentException($"The output has {probabilities.Length} values, not {slots} slots of {alphabet.Length}.", nameof(probabilities));
        }

        if (!alphabet.Contains(pad, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The pad {pad} is not in the alphabet.", nameof(pad));
        }

        Alphabet = alphabet;
        Pad = pad;
        Slots = slots;
        _probabilities = probabilities.ToArray();
    }

    public string Alphabet { get; }

    public char Pad { get; }

    public int Slots { get; }

    /// <summary>
    /// The probability of the alphabet's <paramref name="character"/>th character in slot <paramref name="slot"/>, 0 to 1. A value that is
    /// not a number or is infinite (a model fault) counts as 0, so one bad value costs its read, never the job.
    /// </summary>
    public double Probability(int slot, int character)
    {
        float probability = _probabilities[(slot * Alphabet.Length) + character];
        return float.IsFinite(probability) ? Math.Clamp(probability, 0f, 1f) : 0;
    }

    /// <summary>The likeliest character of each slot with its probability: the read with no format.</summary>
    public PlateRead Greedy()
    {
        var read = new PlateSlot[Slots];
        for (int s = 0; s < Slots; s++)
        {
            int best = 0;
            for (int c = 1; c < Alphabet.Length; c++)
            {
                if (Probability(s, c) > Probability(s, best))
                {
                    best = c;
                }
            }

            read[s] = new PlateSlot(Alphabet[best], Probability(s, best));
        }

        return new PlateRead(read, Pad);
    }
}
