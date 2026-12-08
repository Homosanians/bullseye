namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// A read decoded into a format: the read (its slots, the pad after its characters), the format it fits, null for unknown format,
/// and its gap, how far the reader had to be pushed to fit it (per slot, in log-probability; 0 is the reader's own read).
/// </summary>
public sealed record PlateDecoded(PlateRead Read, PlateFormat? Format, double Gap)
{
    /// <summary>The format's id, or <see cref="PlateFormat.Unknown"/>.</summary>
    public string FormatId => Format?.Id ?? PlateFormat.Unknown;
}

/// <summary>
/// Format-constrained decoding of a fixed-slot read, chosen after a comparison of the readers. Not a replacement of characters
/// after the fact: each enabled format is decoded from the reader's own probabilities.
/// <list type="bullet">
/// <item>For each of the format's templates (its fields put together, each optional position in or out) no longer than the slots, each
/// position takes its likeliest allowed character, the reader's characters that fold onto one counting for it, and the slots after it the
/// pad. The template's score is the sum of the log-probabilities taken (each at least 1e-9); the format's is its best template's.</item>
/// <item>Its gap is the reader's own score (each slot's likeliest character) less the format's, over the slots, pad slots included: how
/// far the read had to be pushed to fit. The reader's confidence is in it, since a sure character costs much to change and a doubtful one
/// little.</item>
/// <item>A format with a letter the reader can never give, directly or by its fold (<see cref="PlateFormat.Unreadable"/>: a Mongolian Ө
/// to a Latin reader), is passed over: it needs a reader of its script.</item>
/// <item>The format with the least gap wins: a foreign plate is never forced into the first format. Priority is a mild prior: a format
/// within <see cref="TieMargin"/> of the least gap wins over one later in the admin's order.</item>
/// <item>A read whose best gap is above <see cref="Gate"/> fits no format: it is kept as the reader's own read, of unknown format.</item>
/// </list>
/// The read's confidence is, as before, its lowest character's probability (folded), so <c>plates.min_confidence</c> keeps its
/// calibration. Pure.
/// </summary>
public static partial class PlateDecoder
{
    /// <summary>
    /// The largest gap a format may have to be the read's (log-probability per slot). Measured in the reader comparison (2026-11-10): with cct-xs-v2 and the
    /// Russian format, 0.1 kept 146 of 212 frames of the owner's two clips, 138 of them exact and none false, at both plate heights; tuned
    /// on the same frames it was scored on. Not a setting: it is the reader's calibration, which means nothing to an admin, and it changes
    /// with the reader.
    /// </summary>
    public const double Gate = 0.1;

    /// <summary>Gaps this close are a tie, which the admin's order breaks (the comparison's choice: 0.02).</summary>
    public const double TieMargin = 0.02;

    /// <summary>The least probability counted, so a character the reader gives none costs a finite amount (the comparison's clip).</summary>
    private const double Floor = 1e-9;

    /// <summary>Decodes a read into the best-fitting of <paramref name="formats"/>, given in the admin's order; unknown format when none fits.</summary>
    public static PlateDecoded Decode(PlateOutput output, IReadOnlyList<PlateFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(formats);
        int slots = output.Slots;
        PlateRead own = output.Greedy();
        if (slots == 0)
        {
            return new PlateDecoded(own, null, 0);
        }

        double free = own.Slots.Sum(slot => Log(slot.Confidence));
        int pad = output.Alphabet.IndexOf(output.Pad, StringComparison.Ordinal);
        var fits = new List<(PlateFormat Format, PlateRead Read, double Gap)>();
        foreach (PlateFormat format in formats)
        {
            // A format with letters this reader can never give (a script it does not read) needs a reader of its own: never decoded with it.
            if (format.Unreadable(output.Alphabet).Length == 0 && Fit(output, format, pad) is { } fit)
            {
                fits.Add((format, fit.Read, Math.Max(0, (free - fit.Score) / slots)));
            }
        }

        double least = fits.Count == 0 ? double.PositiveInfinity : fits.Min(fit => fit.Gap);
        if (!(least <= Gate))
        {
            return new PlateDecoded(own, null, least);
        }

        // The first in the admin's order of those within the tie margin of the least gap (and through the gate).
        (PlateFormat won, PlateRead read, double gap) = fits.First(fit => fit.Gap <= Math.Min(Gate, least + TieMargin));
        return new PlateDecoded(read, won, gap);
    }

    /// <summary>
    /// The characters counted alike by <see cref="DecodeLookAlike"/>, in pairs: 0 and O. Measured on real plate crops, a Russian plate's
    /// first letter O was read as 0 at 0.88 (O at 0.035), too sure a digit for the <see cref="Gate"/>, so the read fitted nothing. Counting
    /// 8 and B alike as well recovered no more plates there.
    /// </summary>
    public const string LookAlikes = "0O";

    /// <summary>
    /// Decodes a read that fits no format again with each pair of <see cref="LookAlikes"/> counted as one in every slot: each takes the
    /// pair's summed probability, so a format's letter slot takes O where the reader was sure of 0, and its digit slot 0 where it was sure
    /// of O. Nothing else is bent: a letter the format never allows stays unknown format. A read fitted only so is no proof of the plate,
    /// so the family stores it unsure. Measured on a month of one camera's crops it added no wrong read that could alert. Pure.
    /// </summary>
    public static PlateDecoded DecodeLookAlike(PlateOutput output, IReadOnlyList<PlateFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(output);
        int classes = output.Alphabet.Length;
        float[] probabilities = new float[output.Slots * classes];
        for (int s = 0; s < output.Slots; s++)
        {
            for (int c = 0; c < classes; c++)
            {
                probabilities[(s * classes) + c] = (float)output.Probability(s, c);
            }

            for (int p = 0; p + 1 < LookAlikes.Length; p += 2)
            {
                int a = output.Alphabet.IndexOf(LookAlikes[p], StringComparison.Ordinal);
                int b = output.Alphabet.IndexOf(LookAlikes[p + 1], StringComparison.Ordinal);
                if (a >= 0 && b >= 0)
                {
                    float both = probabilities[(s * classes) + a] + probabilities[(s * classes) + b];
                    probabilities[(s * classes) + a] = both;
                    probabilities[(s * classes) + b] = both;
                }
            }
        }

        return Decode(new PlateOutput(output.Alphabet, output.Pad, output.Slots, probabilities), formats);
    }

    /// <summary>
    /// How sure the reader was of a character after a fitted read, where a longer template of its format would put one: 1 less the pad's
    /// probability in the slot after the read; 0 for a read of no format or of its format's longest template. A box that cut a plate's end
    /// off (a Russian region's third digit) leaves the reader part of the cut character, and the read still fits the shorter template.
    /// Measured on real plate crops: 0.00 for every exact read, up to 0.49 for cut ones. Pure.
    /// </summary>
    public static double Incomplete(PlateOutput output, PlateDecoded decoded)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(decoded);
        int length = decoded.Read.Text.Length;
        if (decoded.Format is not { } format || length >= output.Slots || !format.Templates.Any(template => template.Count > length))
        {
            return 0;
        }

        int pad = output.Alphabet.IndexOf(output.Pad, StringComparison.Ordinal);
        return Math.Clamp(1 - output.Probability(length, pad), 0, 1);
    }

    /// <summary>The format's best template on this output: its read and score; null when every template is longer than the slots.</summary>
    private static (PlateRead Read, double Score)? Fit(PlateOutput output, PlateFormat format, int pad)
    {
        // Each allowed character's probability per slot: the reader's characters that fold onto it, summed.
        int slots = output.Slots;
        (PlateRead Read, double Score)? best = null;
        foreach (IReadOnlyList<string> template in format.Templates)
        {
            if (template.Count > slots)
            {
                continue;
            }

            var read = new PlateSlot[slots];
            double score = 0;
            for (int s = 0; s < slots; s++)
            {
                if (s >= template.Count)
                {
                    double padded = output.Probability(s, pad);
                    read[s] = new PlateSlot(output.Pad, padded);
                    score += Log(padded);
                    continue;
                }

                (char character, double probability) = Likeliest(output, format, s, template[s]);
                read[s] = new PlateSlot(character, probability);
                score += Log(probability);
            }

            if (best is null || score > best.Value.Score)
            {
                best = (new PlateRead(read, output.Pad), score);
            }
        }

        return best;
    }

    /// <summary>The likeliest of <paramref name="allowed"/> in slot <paramref name="slot"/>, folding the reader's characters; the first allowed on a tie.</summary>
    private static (char Character, double Probability) Likeliest(PlateOutput output, PlateFormat format, int slot, string allowed)
    {
        Span<double> sums = allowed.Length <= 64 ? stackalloc double[allowed.Length] : new double[allowed.Length];
        sums.Clear();
        for (int c = 0; c < output.Alphabet.Length; c++)
        {
            char character = output.Alphabet[c];
            if (character == output.Pad)
            {
                continue;
            }

            int at = allowed.IndexOf(format.Folded(character), StringComparison.Ordinal);
            if (at >= 0)
            {
                sums[at] += output.Probability(slot, c);
            }
        }

        int best = 0;
        for (int i = 1; i < sums.Length; i++)
        {
            if (sums[i] > sums[best])
            {
                best = i;
            }
        }

        return (allowed[best], Math.Min(1, sums[best]));
    }

    private static double Log(double probability) => Math.Log(double.IsFinite(probability) ? Math.Max(Floor, probability) : Floor);
}
