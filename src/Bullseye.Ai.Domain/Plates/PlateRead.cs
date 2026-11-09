namespace Bullseye.Ai.Domain.Plates;

/// <summary>One slot of a fixed-slot plate read: the character it holds (the pad for none) and the reader's confidence in it, 0 to 1.</summary>
public readonly record struct PlateSlot(char Character, double Confidence);

/// <summary>
/// One read of one plate (D19): the reader's fixed slots, each with its character and confidence, the pad marking an empty slot.
/// <see cref="Text"/> is the characters without the pad; <see cref="Confidence"/> the lowest of their confidences, so one doubtful
/// character makes the whole read doubtful.
/// </summary>
public sealed record PlateRead(IReadOnlyList<PlateSlot> Slots, char Pad)
{
    /// <summary>The characters of the slots that are not the pad, in order.</summary>
    public string Text => string.Concat(Slots.Where(slot => slot.Character != Pad).Select(slot => slot.Character));

    /// <summary>The lowest confidence of a character that is not the pad; 0 when there is none.</summary>
    public double Confidence => Slots.Where(slot => slot.Character != Pad).Select(slot => slot.Confidence).DefaultIfEmpty(0).Min();
}
