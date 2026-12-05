namespace Bullseye.Control.Domain.Faces;

/// <summary>A person track as the body matching measurement sees it.</summary>
/// <param name="Key">Opaque; it tells tracks apart within one run and never leaves it.</param>
/// <param name="Person">Opaque; who the track is, null when not known. It never leaves the run.</param>
/// <param name="Vectors">The track's image vectors of the arm's one model, one per stored crop, each of unit length. Never averaged into one.</param>
public sealed record MatchTrack(string Key, string CameraId, DateTimeOffset Start, DateTimeOffset End, string? Person, IReadOnlyList<float[]> Vectors);

/// <summary>Two tracks set side by side; <paramref name="Same"/> whether they are one person.</summary>
public sealed record MatchPair(MatchTrack A, MatchTrack B, bool Same);

/// <summary>How far apart two tracks are, in camera and time.</summary>
public enum MatchBucket
{
    /// <summary>One camera, under a day apart.</summary>
    SameCameraSameDay,

    /// <summary>Two cameras, the second starting at most an hour after the first ends.</summary>
    OtherCameraWithinHour,

    /// <summary>Two cameras, more than an hour and under a day apart.</summary>
    OtherCameraSameDay,

    /// <summary>1 to 7 whole days apart, either camera.</summary>
    Days1To7,

    /// <summary>8 to 30 whole days apart, either camera.</summary>
    Days8To30,
}

/// <summary>
/// The spread of a set of pair scores: how many pairs there were, how many could be scored (both tracks with vectors), and the
/// scored ones' percentiles by the nearest rank (null under <see cref="BodyMatching.LeastScoredForSpread"/> scored, so a handful of
/// pairs, a person's few tracks, are never read off one by one).
/// </summary>
public sealed record ScoreSpread(int Pairs, int Scored, double? P10, double? P50, double? P90, double? P99);

/// <summary>
/// One bucket's true pairs: their spread by the <see cref="BodyMatching.Best"/> and <see cref="BodyMatching.Top3"/> rules, the share
/// of the scored ones at or above each threshold, and the share of queries whose best answer was the same person. A share is null
/// under <see cref="BodyMatching.LeastPairs"/>.
/// </summary>
public sealed record BucketResult(string Bucket, ScoreSpread Best, ScoreSpread Top3, double? AcceptedAt1, double? AcceptedAt5, double? RightFirst);

/// <summary>
/// One arm's numbers: the thresholds at which 1 % and 5 % of the false pairs pass, each bucket's true pairs, and the false pairs'
/// spreads (two named persons; one picture's pairs, a sample of <paramref name="OnePictureFound"/>). Numbers only: no track key, no person.
/// </summary>
public sealed record ArmResult(string Arm, double? ThresholdAt1, double? ThresholdAt5, IReadOnlyList<BucketResult> Buckets, ScoreSpread NamedApart, ScoreSpread OnePicture,
    int OnePictureFound);

/// <summary>
/// How well image vectors of person tracks tell one person from another across cameras and days: scores every pair of truth tracks,
/// sets thresholds from the pairs known to be two persons and counts how many pairs of one person pass them, bucket by bucket. Pure.
/// </summary>
public static class BodyMatching
{
    /// <summary>The fewest scored pairs (or queries) a share is given for.</summary>
    public const int LeastPairs = 20;

    /// <summary>The fewest scored pairs a spread's percentiles are given for: under it, the percentiles would be single pairs' scores.</summary>
    public const int LeastScoredForSpread = 5;

    /// <summary>The most tracks of one person on one camera in one UTC day that count, so one long visit does not weigh for many.</summary>
    public const int MostPerPersonCameraDay = 3;

    /// <summary>The most pairs of two named persons scored; more are sampled (seed 0).</summary>
    public const int MostFalsePairs = 20_000;

    /// <summary>The number of best cosines <see cref="Top3"/> averages.</summary>
    private const int TopK = 3;

    /// <summary>
    /// The bucket of two tracks, in either order: whole days apart from the first's end to the second's start (0 for under a day; an
    /// overlap is 0); under a day, by camera and whether the second starts within an hour. Null for the same key or over 30 days apart.
    /// </summary>
    public static MatchBucket? BucketOf(MatchTrack a, MatchTrack b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (string.Equals(a.Key, b.Key, StringComparison.Ordinal))
        {
            return null;
        }

        (MatchTrack first, MatchTrack second) = a.Start <= b.Start ? (a, b) : (b, a);
        TimeSpan gap = second.Start - first.End;
        double days = Math.Floor(Math.Max(0, gap.TotalDays));
        return days switch
        {
            > 30 => null,
            >= 8 => MatchBucket.Days8To30,
            >= 1 => MatchBucket.Days1To7,
            _ when string.Equals(a.CameraId, b.CameraId, StringComparison.Ordinal) => MatchBucket.SameCameraSameDay,
            _ when gap <= TimeSpan.FromHours(1) => MatchBucket.OtherCameraWithinHour,
            _ => MatchBucket.OtherCameraSameDay,
        };
    }

    /// <summary>The largest cosine over every pair of crops, one of each track; null when either has none.</summary>
    public static double? Best(IReadOnlyList<float[]> a, IReadOnlyList<float[]> b) => Scores(a, b).Best;

    /// <summary>
    /// The mean of the 3 largest cosines over every pair of crops, or the largest while there are 3 or fewer pairs (the rule a live
    /// track's gallery is scored by); null when either track has none.
    /// </summary>
    public static double? Top3(IReadOnlyList<float[]> a, IReadOnlyList<float[]> b) => Scores(a, b).Top3;

    /// <summary>At most <see cref="MostPerPersonCameraDay"/> tracks per person, camera and UTC day of their start, the earliest kept; in start order.</summary>
    public static IReadOnlyList<MatchTrack> Capped(IEnumerable<MatchTrack> truth)
    {
        ArgumentNullException.ThrowIfNull(truth);
        return
        [
            .. truth
                .GroupBy(track => (track.Person, track.CameraId, Day: track.Start.UtcDateTime.Date))
                .SelectMany(group => group.OrderBy(track => track.Start).ThenBy(track => track.Key, StringComparer.Ordinal).Take(MostPerPersonCameraDay))
                .OrderBy(track => track.Start)
                .ThenBy(track => track.Key, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// One arm's numbers over the truth (capped first) and the one-picture pairs given. True pairs are the truth's unordered pairs of one
    /// person, by bucket; false pairs are its pairs of two persons (sampled to <see cref="MostFalsePairs"/>) and the given pairs.
    /// </summary>
    /// <param name="onePictureFound">How many one-picture pairs there were, the given ones a sample of them; their number unless said.</param>
    public static ArmResult Of(string arm, IReadOnlyList<MatchTrack> truth, IReadOnlyList<MatchPair> onePicture, int? onePictureFound = null)
    {
        ArgumentNullException.ThrowIfNull(arm);
        ArgumentNullException.ThrowIfNull(truth);
        ArgumentNullException.ThrowIfNull(onePicture);

        IReadOnlyList<MatchTrack> tracks = Capped(truth);
        MatchBucket[] buckets = Enum.GetValues<MatchBucket>();
        var truePairs = buckets.ToDictionary(bucket => bucket, _ => new List<(double? Best, double? Top3)>());
        var answers = new Answer?[tracks.Count, buckets.Length];
        var hasSame = new bool[tracks.Count, buckets.Length];
        var namedApart = new List<double?>();
        int namedApartPairs = 0;
        var random = new Random(0);

        for (int i = 0; i < tracks.Count; i++)
        {
            for (int j = i + 1; j < tracks.Count; j++)
            {
                MatchTrack a = tracks[i];
                MatchTrack b = tracks[j];
                if (a.Person is null || b.Person is null)
                {
                    continue;
                }

                bool same = string.Equals(a.Person, b.Person, StringComparison.Ordinal);
                MatchBucket? bucket = BucketOf(a, b);

                // Scored once, and only when needed: a pair of one person within a bucket for both rules, any other pair within a bucket
                // or entering the sample for its best.
                double? best = null;
                bool scored = false;
                double? Best()
                {
                    if (!scored)
                    {
                        (best, _) = Scores(a.Vectors, b.Vectors);
                        scored = true;
                    }

                    return best;
                }

                if (same && bucket is { } kind)
                {
                    (best, double? top3) = Scores(a.Vectors, b.Vectors);
                    scored = true;
                    truePairs[kind].Add((best, top3));
                }
                else if (bucket is not null)
                {
                    Best();
                }

                if (!same)
                {
                    // Reservoir sample of the pairs of two persons, so the sample is fixed whatever their number.
                    if (namedApart.Count < MostFalsePairs)
                    {
                        namedApart.Add(Best());
                    }
                    else
                    {
                        int slot = random.Next(namedApartPairs + 1);
                        if (slot < MostFalsePairs)
                        {
                            namedApart[slot] = Best();
                        }
                    }

                    namedApartPairs++;
                }

                if (bucket is not { } found)
                {
                    continue;
                }

                if (best is { } score)
                {
                    int column = (int)found;
                    hasSame[i, column] |= same;
                    hasSame[j, column] |= same;
                    answers[i, column] = Answer.Better(answers[i, column], score, same);
                    answers[j, column] = Answer.Better(answers[j, column], score, same);
                }
            }
        }

        double?[] onePictureScores = [.. onePicture.Select(pair => Best(pair.A.Vectors, pair.B.Vectors))];
        double?[] namedApartScores = [.. namedApart];
        double[] falseScores = [.. namedApartScores.Concat(onePictureScores).OfType<double>()];
        double? at1 = Threshold(falseScores, 1);
        double? at5 = Threshold(falseScores, 5);

        return new ArmResult(
            arm,
            at1,
            at5,
            [
                .. buckets.Select(bucket =>
                {
                    List<(double? Best, double? Top3)> pairs = truePairs[bucket];
                    double[] scored = [.. pairs.Select(pair => pair.Best).OfType<double>()];
                    bool[] queries = [.. Enumerable.Range(0, tracks.Count)
                        .Where(q => hasSame[q, (int)bucket])
                        .Select(q => answers[q, (int)bucket]!.Same)];
                    return new BucketResult(
                        bucket.ToString(),
                        Spread(pairs.Count, [.. pairs.Select(pair => pair.Best)]),
                        Spread(pairs.Count, [.. pairs.Select(pair => pair.Top3)]),
                        Accepted(scored, at1),
                        Accepted(scored, at5),
                        queries.Length < LeastPairs ? null : (double)queries.Count(right => right) / queries.Length);
                }),
            ],
            Spread(namedApartPairs, namedApartScores),
            Spread(onePicture.Count, onePictureScores),
            onePictureFound ?? onePicture.Count);
    }

    /// <summary>
    /// The smallest score that at most <paramref name="percent"/> % of the false scores reach; null when even the highest is reached by
    /// more (too few false pairs to show that share, or none).
    /// </summary>
    private static double? Threshold(double[] falseScores, int percent)
    {
        int allowed = falseScores.Length * percent / 100;
        double[] descending = [.. falseScores.OrderDescending()];
        double? threshold = null;
        for (int reached = 1; reached <= Math.Min(allowed, descending.Length); reached++)
        {
            // Every score down to here is reached by `reached` false pairs, unless the next one ties it.
            if (reached == descending.Length || descending[reached] < descending[reached - 1])
            {
                threshold = descending[reached - 1];
            }
        }

        return threshold;
    }

    /// <summary>The share of the scored true pairs at or above the threshold; null without one or under <see cref="LeastPairs"/>.</summary>
    private static double? Accepted(double[] scored, double? threshold) =>
        threshold is not { } at || scored.Length < LeastPairs ? null : (double)scored.Count(score => score >= at) / scored.Length;

    private static ScoreSpread Spread(int pairs, IReadOnlyList<double?> scores)
    {
        double[] sorted = [.. scores.OfType<double>().Order()];
        return sorted.Length < LeastScoredForSpread
            ? new ScoreSpread(pairs, sorted.Length, null, null, null, null)
            : new ScoreSpread(pairs, sorted.Length, Rank(sorted, 10), Rank(sorted, 50), Rank(sorted, 90), Rank(sorted, 99));
    }

    /// <summary>The nearest-rank percentile of sorted values, at least one.</summary>
    private static double Rank(double[] sorted, int percent) =>
        sorted[Math.Max(1, (int)Math.Ceiling(percent / 100.0 * sorted.Length)) - 1];

    /// <summary>
    /// <see cref="Best"/> and <see cref="Top3"/> in one pass over the crop pairs, keeping the three largest cosines only; nulls when either
    /// track has no crop.
    /// </summary>
    private static (double? Best, double? Top3) Scores(IReadOnlyList<float[]> a, IReadOnlyList<float[]> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int count = 0;
        double first = double.NegativeInfinity, second = double.NegativeInfinity, third = double.NegativeInfinity;
        for (int i = 0; i < a.Count; i++)
        {
            for (int j = 0; j < b.Count; j++)
            {
                double cosine = Dot(a[i], b[j]);
                count++;
                if (cosine > first)
                {
                    (first, second, third) = (cosine, first, second);
                }
                else if (cosine > second)
                {
                    (second, third) = (cosine, second);
                }
                else if (cosine > third)
                {
                    third = cosine;
                }
            }
        }

        // The mean sums the three from the largest down, as a mean over them in that order does.
        return count == 0 ? (null, null) : (first, count <= TopK ? first : (first + second + third) / TopK);
    }

    /// <exception cref="ArgumentException">The two are of unequal length: two models' vectors, which are never compared.</exception>
    private static double Dot(float[] x, float[] y)
    {
        if (x.Length != y.Length)
        {
            throw new ArgumentException("Two vectors of unequal length are never compared.", nameof(y));
        }

        double sum = 0;
        for (int i = 0; i < x.Length; i++)
        {
            sum += (double)x[i] * y[i];
        }

        return sum;
    }

    /// <summary>A query's best answer so far in one bucket: its score and whether it is the same person.</summary>
    private sealed record Answer(double Score, bool Same)
    {
        /// <summary>The better of the two; on a tie the other person's answer wins, so a tie never counts as right.</summary>
        public static Answer Better(Answer? current, double score, bool same) =>
            current is null || score > current.Score || (score == current.Score && !same) ? new Answer(score, same) : current;
    }
}
