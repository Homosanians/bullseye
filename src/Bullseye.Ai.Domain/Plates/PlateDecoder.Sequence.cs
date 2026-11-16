namespace Bullseye.Ai.Domain.Plates;

/// <summary>
/// The CTC path (the plate scripts spike, 2026-11-14: <c>constrained.py::viterbi</c>), beside the fixed-slot one, which it leaves as it
/// was. A CTC reader gives one row of class probabilities per frame, its blank first, so a format is fitted by an exact CTC Viterbi through
/// each of its templates:
/// <list type="bullet">
/// <item>One state per (position, allowed character), and a blank state before the first position and after each. A position keeps one
/// character over all of its frames, and two equal neighbours need a blank between them, as CTC reads them. (One state per position, the
/// best of its set on each frame, could switch characters within a position and silently drop one between templates of different
/// lengths: the spike's first correction.)</item>
/// <item>The reader's characters that fold onto one count for it, each upper-cased first (<see cref="PlateReaders.Characters"/>): a
/// lower-case <c>а</c> counts for a Cyrillic format's Latin <c>A</c>.</item>
/// <item>The blank state also takes every class in none of the template's sets: a separator dot or dash, or a border read as <c>|</c>, is
/// no character of the plate (the spike's second correction).</item>
/// <item>The template's score is its best path's log-probability; the format's is its best template's. Its gap is the reader's own best
/// path (each frame's likeliest class) less the format's, over the frames. The least gap through the reader's own gate wins, the admin's
/// order breaking a tie within <see cref="TieMargin"/>, as on the fixed-slot path.</item>
/// <item>A character's confidence is the highest probability its position gave it on one of its frames (folded): the reader's surest
/// look at it. The read is padded with <see cref="SequencePad"/> to at least <see cref="PlateMask.MaxPositions"/> slots, so the job's vote
/// takes it as it takes a fixed-slot read.</item>
/// </list>
/// A read that fits no format through the gate is the reader's own: each frame's likeliest class, repeats and blanks collapsed, letters
/// and digits only, upper-cased. Pure.
/// </summary>
public static partial class PlateDecoder
{
    /// <summary>The pad after a CTC read's characters: never a plate's character.</summary>
    public const char SequencePad = '_';

    /// <summary>A path that cannot be taken.</summary>
    private const double Impossible = -1e18;

    /// <summary>Decodes a CTC read into the best-fitting of <paramref name="formats"/>, given in the admin's order, through the reader's <paramref name="gate"/>.</summary>
    public static PlateDecoded DecodeSequence(PlateSequence sequence, IReadOnlyList<PlateFormat> formats, double gate)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(formats);
        int frames = sequence.Frames, classes = sequence.Classes;
        double[] probabilities = new double[frames * classes];
        double free = 0;
        for (int t = 0; t < frames; t++)
        {
            double best = double.NegativeInfinity;
            for (int c = 0; c < classes; c++)
            {
                double log = sequence.LogProbability(t, c);
                probabilities[(t * classes) + c] = Math.Exp(log);
                best = Math.Max(best, log);
            }

            free += best;
        }

        PlateRead own = Collapsed(sequence, probabilities);
        if (frames < 2)
        {
            return new PlateDecoded(own, null, double.PositiveInfinity);
        }

        string characters = PlateReaders.Characters(sequence.Alphabet);
        var fits = new List<(PlateFormat Format, PlateRead Read, double Gap)>();
        foreach (PlateFormat format in formats)
        {
            if (format.Unreadable(characters).Length == 0 && SequenceFit(probabilities, frames, classes, characters, format) is { } fit)
            {
                // The raw gap ranks the formats: pooling can score a format above the reader's own best path, and that difference counts.
                fits.Add((format, fit.Read, (free - fit.Score) / frames));
            }
        }

        // Floored at 0 only for the gate and as the gap reported.
        double least = fits.Count == 0 ? double.PositiveInfinity : fits.Min(fit => fit.Gap);
        if (!(Math.Max(0, least) <= gate))
        {
            return new PlateDecoded(own, null, Math.Max(0, least));
        }

        (PlateFormat won, PlateRead read, double gap) = fits.First(fit => fit.Gap <= least + TieMargin && Math.Max(0, fit.Gap) <= gate);
        return new PlateDecoded(read, won, Math.Max(0, gap));
    }

    /// <summary>The format's best template on these frames: its read and score; null when no template can be read from them.</summary>
    private static (PlateRead Read, double Score)? SequenceFit(double[] probabilities, int frames, int classes, string characters, PlateFormat format)
    {
        // The reader's classes that stand for each of the format's characters.
        var pool = new Dictionary<char, List<int>>();
        for (int c = 1; c < classes; c++)
        {
            char folded = format.Folded(characters[c - 1]);
            if (!pool.TryGetValue(folded, out List<int>? members))
            {
                pool[folded] = members = [];
            }

            members.Add(c);
        }

        (PlateRead Read, double Score)? best = null;
        foreach (IReadOnlyList<string> template in format.Templates)
        {
            if (template.Count == 0 || Viterbi(probabilities, frames, classes, pool, template) is not { } path)
            {
                continue;
            }

            if (best is null || path.Score > best.Value.Score)
            {
                best = path;
            }
        }

        return best;
    }

    /// <summary>The exact CTC Viterbi through one template (the spike's <c>viterbi</c>): the best path's read and score, null when there is none.</summary>
    private static (PlateRead Read, double Score)? Viterbi(double[] p, int frames, int classes, Dictionary<char, List<int>> pool, IReadOnlyList<string> template)
    {
        int positions = template.Count;

        // The blank's log-probability per frame, every class outside the template's sets added to it.
        var used = new HashSet<int>();
        foreach (char allowed in template.SelectMany(set => set))
        {
            if (pool.TryGetValue(allowed, out List<int>? members))
            {
                used.UnionWith(members);
            }
        }

        double[] blank = new double[frames];
        for (int t = 0; t < frames; t++)
        {
            double sum = 0;
            foreach (int c in used)
            {
                sum += p[(t * classes) + c];
            }

            blank[t] = Clipped(1 - sum);
        }

        // Each position's allowed characters' log-probabilities per frame, [t * set length + j].
        double[][] emit = new double[positions][];
        for (int k = 0; k < positions; k++)
        {
            string set = template[k];
            emit[k] = new double[frames * set.Length];
            for (int j = 0; j < set.Length; j++)
            {
                List<int>? members = pool.GetValueOrDefault(set[j]);
                for (int t = 0; t < frames; t++)
                {
                    double sum = 0;
                    if (members is not null)
                    {
                        foreach (int c in members)
                        {
                            sum += p[(t * classes) + c];
                        }
                    }

                    emit[k][(t * set.Length) + j] = Clipped(sum);
                }
            }
        }

        // after[k]: in the blank after k positions; within[k][j]: in position k, at its character j.
        double[] after = new double[positions + 1], nextAfter = new double[positions + 1];
        double[][] within = new double[positions][], nextWithin = new double[positions][];
        Array.Fill(after, Impossible);
        after[0] = blank[0];
        for (int k = 0; k < positions; k++)
        {
            within[k] = new double[template[k].Length];
            nextWithin[k] = new double[template[k].Length];
            Array.Fill(within[k], Impossible);
        }

        for (int j = 0; j < template[0].Length; j++)
        {
            within[0][j] = emit[0][j];
        }

        // Back-pointers per frame: into a blank, whether from the position before (and its character); into a character, from where.
        int[] afterFrom = new int[frames * (positions + 1)];
        int[][] withinHow = new int[positions][], withinJump = new int[positions][];
        for (int k = 0; k < positions; k++)
        {
            withinHow[k] = new int[frames * template[k].Length];
            withinJump[k] = new int[frames * template[k].Length];
        }

        for (int t = 1; t < frames; t++)
        {
            for (int k = 0; k <= positions; k++)
            {
                (double came, int from) = k >= 1 ? Best(within[k - 1]) : (Impossible, 0);
                if (came > after[k])
                {
                    nextAfter[k] = came + blank[t];
                    afterFrom[(t * (positions + 1)) + k] = from;
                }
                else
                {
                    nextAfter[k] = after[k] + blank[t];
                    afterFrom[(t * (positions + 1)) + k] = -1;
                }
            }

            for (int k = 0; k < positions; k++)
            {
                string set = template[k];
                double[] previous = k >= 1 ? within[k - 1] : [];
                (double first, int firstAt) = k >= 1 ? Best(previous) : (Impossible, 0);
                (double second, int secondAt) = k >= 1 ? BestBut(previous, firstAt) : (Impossible, 0);
                for (int j = 0; j < set.Length; j++)
                {
                    // From the position before: its best character, or its second best when the best is this same character.
                    double jump = Impossible;
                    int jumpFrom = 0;
                    if (k >= 1)
                    {
                        bool same = template[k - 1][firstAt] == set[j];
                        (jump, jumpFrom) = same ? (second, secondAt) : (first, firstAt);
                    }

                    double stay = within[k][j], fromBlank = after[k];
                    int how = 0;
                    double top = stay;
                    if (fromBlank > top)
                    {
                        (how, top) = (1, fromBlank);
                    }

                    if (jump > top)
                    {
                        (how, top) = (2, jump);
                    }

                    nextWithin[k][j] = top + emit[k][(t * set.Length) + j];
                    withinHow[k][(t * set.Length) + j] = how;
                    withinJump[k][(t * set.Length) + j] = jumpFrom;
                }
            }

            (after, nextAfter) = (nextAfter, after);
            (within, nextWithin) = (nextWithin, within);
        }

        (double ended, int endedAt) = Best(within[positions - 1]);
        bool inBlank = after[positions] >= ended;
        double score = inBlank ? after[positions] : ended;
        if (score < Impossible / 10)
        {
            return null;
        }

        // Back from the last frame: each position's character and its surest frame.
        int[] chosen = new int[positions];
        double[] sure = new double[positions];
        int at = inBlank ? positions : positions - 1, character = inBlank ? 0 : endedAt;
        for (int t = frames - 1; ; t--)
        {
            if (!inBlank)
            {
                string set = template[at];
                chosen[at] = character;
                sure[at] = Math.Max(sure[at], Math.Exp(emit[at][(t * set.Length) + character]));
            }

            if (t == 0)
            {
                break;
            }

            if (inBlank)
            {
                int from = afterFrom[(t * (positions + 1)) + at];
                if (from >= 0)
                {
                    (inBlank, at, character) = (false, at - 1, from);
                }
            }
            else
            {
                int cell = (t * template[at].Length) + character;
                switch (withinHow[at][cell])
                {
                    case 1:
                        inBlank = true;
                        break;
                    case 2:
                        (at, character) = (at - 1, withinJump[at][cell]);
                        break;
                }
            }
        }

        int slots = Math.Max(PlateMask.MaxPositions, positions);
        var read = new PlateSlot[slots];
        for (int s = 0; s < slots; s++)
        {
            read[s] = s < positions ? new PlateSlot(template[s][chosen[s]], Math.Min(1, sure[s])) : new PlateSlot(SequencePad, 1);
        }

        return (new PlateRead(read, SequencePad), score);
    }

    /// <summary>The reader's own read: each frame's likeliest class, repeats and blanks collapsed, letters and digits only, upper-cased.</summary>
    private static PlateRead Collapsed(PlateSequence sequence, double[] probabilities)
    {
        int classes = sequence.Classes;
        var read = new List<PlateSlot>();
        int last = 0;
        for (int t = 0; t < sequence.Frames; t++)
        {
            int best = 0;
            for (int c = 1; c < classes; c++)
            {
                if (probabilities[(t * classes) + c] > probabilities[(t * classes) + best])
                {
                    best = c;
                }
            }

            double probability = probabilities[(t * classes) + best];
            char character = best == 0 ? SequencePad : char.ToUpperInvariant(sequence.Alphabet[best - 1]);
            if (best != 0 && best == last && read.Count > 0 && read[^1].Character == character)
            {
                read[^1] = read[^1] with { Confidence = Math.Max(read[^1].Confidence, probability) };
            }
            else if (best != 0 && best != last && char.IsLetterOrDigit(character))
            {
                read.Add(new PlateSlot(character, Math.Min(1, probability)));
            }

            last = best;
        }

        while (read.Count < PlateMask.MaxPositions)
        {
            read.Add(new PlateSlot(SequencePad, 1));
        }

        return new PlateRead(read, SequencePad);
    }

    private static (double Value, int At) Best(double[] values)
    {
        int at = 0;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] > values[at])
            {
                at = i;
            }
        }

        return values.Length == 0 ? (Impossible, 0) : (values[at], at);
    }

    /// <summary>The best of <paramref name="values"/> but the one at <paramref name="but"/>; impossible when it is the only one.</summary>
    private static (double Value, int At) BestBut(double[] values, int but)
    {
        int at = -1;
        for (int i = 0; i < values.Length; i++)
        {
            if (i != but && (at < 0 || values[i] > values[at]))
            {
                at = i;
            }
        }

        return at < 0 ? (Impossible, but) : (values[at], at);
    }

    private static double Clipped(double probability) => Math.Log(Math.Clamp(double.IsFinite(probability) ? probability : 0, PlateSequence.Floor, 1));
}
