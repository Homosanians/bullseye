using System.Runtime.InteropServices;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>Where a query's scores of one kind lie: how many, their median, and their median absolute deviation scaled to a normal's sigma.</summary>
public sealed record ScoreSpread(int Count, double Median, double Deviation)
{
    /// <summary>The scale that makes a median absolute deviation comparable with a standard deviation.</summary>
    private const double NormalScale = 1.4826;

    /// <summary>The spread of these scores; the array is reordered.</summary>
    public static ScoreSpread Of(float[] scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Length == 0)
        {
            return new ScoreSpread(0, 0, 0);
        }

        double median = Middle(scores);
        for (int n = 0; n < scores.Length; n++)
        {
            scores[n] = (float)Math.Abs(scores[n] - median);
        }

        return new ScoreSpread(scores.Length, median, NormalScale * Middle(scores));
    }

    /// <summary>The median, found by selection: a search over every vector in scope pays for no sort.</summary>
    private static double Middle(float[] values)
    {
        int half = values.Length / 2;
        float upper = Select(values, half);
        if (values.Length % 2 == 1)
        {
            return upper;
        }

        // Selection leaves everything below the middle before it, so the lower middle is the largest of those.
        float lower = float.NegativeInfinity;
        for (int n = 0; n < half; n++)
        {
            lower = Math.Max(lower, values[n]);
        }

        return (lower + (double)upper) / 2;
    }

    /// <summary>The value that a sort would put at <paramref name="k"/>, with the smaller ones before it (Hoare's selection).</summary>
    private static float Select(float[] values, int k)
    {
        int low = 0, high = values.Length - 1;
        while (low < high)
        {
            float pivot = values[low + ((high - low) / 2)];
            int i = low, j = high;
            while (i <= j)
            {
                while (values[i] < pivot)
                {
                    i++;
                }

                while (values[j] > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    (values[i], values[j]) = (values[j], values[i]);
                    i++;
                    j--;
                }
            }

            if (k <= j)
            {
                high = j;
            }
            else if (k >= i)
            {
                low = i;
            }
            else
            {
                break;
            }
        }

        return values[k];
    }
}

/// <summary>One kind's answer to a query: its best owners, best first, and the spread of all it scored in the query's cameras and time.</summary>
public sealed record KindAnswer(string Kind, ScoreSpread Spread, IReadOnlyList<RankedOwner> Best);

/// <summary>A ranked owner with the word its score earns.</summary>
public sealed record WordedOwner(RankedOwner Owner, string Word);

/// <summary>
/// Scored rows taken per owner kind: each kind's best owners (<see cref="VectorRanking"/>, the other conditions applied), and every owner's
/// best score in the cameras and time, for <see cref="Spread"/>. The spread is taken before the other conditions, so a filter only ever
/// narrows what the same sentence answers without it. Not for use from several threads at once.
/// </summary>
/// <param name="capacity">How many owners of each kind to hold.</param>
/// <param name="owners">When given, only the owners it admits are ranked.</param>
public sealed class ScopedRanking(int capacity, Func<string, string, bool>? owners = null) : IScoreSink
{
    private readonly Dictionary<string, Kind> _kinds = new(StringComparer.Ordinal);

    /// <summary>The kinds that were offered a row.</summary>
    public IEnumerable<string> Kinds => _kinds.Keys;

    public void Offer(string ownerKind, string ownerId, string cameraId, float score, long atMs)
    {
        if (float.IsNaN(score))
        {
            return;
        }

        if (!_kinds.TryGetValue(ownerKind, out Kind? kind))
        {
            kind = new Kind(new VectorRanking(capacity, owners));
            _kinds[ownerKind] = kind;
        }

        ref float best = ref CollectionsMarshal.GetValueRefOrAddDefault(kind.Best, ownerId, out bool seen);
        best = seen ? Math.Max(best, score) : score;
        kind.Top.Offer(ownerKind, ownerId, cameraId, score, atMs);
    }

    /// <summary>The kind's best owners, best first.</summary>
    public IReadOnlyList<RankedOwner> Top(string ownerKind) => _kinds.TryGetValue(ownerKind, out Kind? kind) ? kind.Top.Top() : [];

    /// <summary>The spread of the kind's owners, each by its best score.</summary>
    public ScoreSpread Spread(string ownerKind) =>
        _kinds.TryGetValue(ownerKind, out Kind? kind) ? ScoreSpread.Of([.. kind.Best.Values]) : ScoreSpread.Of([]);

    private sealed record Kind(VectorRanking Top)
    {
        public Dictionary<string, float> Best { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>
/// Which ranked results a query answers. The fixed bands were measured on another set and leave real footage with nothing, while the order
/// is sound, so a result counts when it <b>stands out of what the same query scored</b> in the same cameras and time, per model version and
/// per owner kind. Standing out is not enough alone: a query of something the cameras never saw has outliers too, so nothing under the
/// model's <see cref="Plausible"/> score is answered. A result that is good by its band always is. Constants, measured on the owner's box
/// (2026-11-18, SigLIP 2, 2,016 objects and 863 scenes), not settings: nobody could choose them better by hand. Saved conditions, notices
/// and rules do not come here: a floor over a query's results means nothing for one event.
/// </summary>
public static class RelativeFloor
{
    /// <summary>
    /// How many deviations above the median a result must stand. At 2 "car" kept 3 objects and "white car" 6: most objects are people, so
    /// the bulk is tight around them. At 1.5 they keep 86 and 110, 98% and 100% vehicles in the first 50.
    /// </summary>
    public const double LeastZ = 1.5;

    /// <summary>The least deviation counted, so that a flat distribution does not make every hair above it stand out.</summary>
    public const double LeastDeviation = 0.005;

    /// <summary>Below this many owners of a kind there is no distribution to stand out of: plausible is enough.</summary>
    public const int LeastCandidates = 30;

    /// <summary>How many of a kind's best are answered, when plausible, though none stands out.</summary>
    public const int BestFew = 3;

    /// <summary>
    /// The plausible score as a share of the model's lowest good. For SigLIP 2 it is 0.095: every real query measured had a best of 0.108
    /// or more, and of nine for things never filmed (in both languages) none kept more than two results.
    /// </summary>
    public const double PlausibleShare = 5.0 / 6;

    /// <summary>The score under which a model's result is no match at all, whatever the query's language.</summary>
    public static double Plausible(ScoreBands bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        return bands.Lower.Good * PlausibleShare;
    }

    /// <summary>The results of one kind that are answered, best first, of its best owners <paramref name="ranked"/> (best first).</summary>
    public static IReadOnlyList<RankedOwner> Keep(IReadOnlyList<RankedOwner> ranked, ScoreSpread spread, ScoreBand band, double plausible)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        ArgumentNullException.ThrowIfNull(spread);
        ArgumentNullException.ThrowIfNull(band);
        double floor = spread.Count < LeastCandidates
            ? double.NegativeInfinity
            : spread.Median + (LeastZ * Math.Max(spread.Deviation, LeastDeviation));
        var kept = new List<RankedOwner>();
        foreach (RankedOwner owner in ranked)
        {
            if (owner.Score >= band.Good || (owner.Score >= plausible && (owner.Score >= floor || kept.Count < BestFew)))
            {
                kept.Add(owner);
            }
            else if (owner.Score < plausible)
            {
                break;
            }
        }

        return kept;
    }

    /// <summary>
    /// The kinds' results as one list: surer words first, and within a word the kinds take turns, the one with the higher score first. A
    /// kind's scores do not compare with another's (a whole picture against a crop), so neither takes the page by its scale.
    /// </summary>
    public static IReadOnlyList<WordedOwner> Merge(IReadOnlyList<IReadOnlyList<RankedOwner>> kinds, ScoreBand band)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(band);
        var merged = new List<WordedOwner>();
        foreach (string word in (string[])[StrengthWords.Strong, StrengthWords.Good, StrengthWords.Possible])
        {
            List<RankedOwner>[] turns =
            [
                .. kinds.Select(kind => kind.Where(owner => StrengthWords.OfRanked(owner.Score, band) == word).ToList())
                    .Where(kind => kind.Count > 0)
                    .OrderByDescending(kind => kind[0].Score).ThenBy(kind => kind[0].OwnerKind, StringComparer.Ordinal),
            ];
            for (int turn = 0; turn < (turns.Length == 0 ? 0 : turns.Max(kind => kind.Count)); turn++)
            {
                merged.AddRange(turns.Where(kind => turn < kind.Count).Select(kind => new WordedOwner(kind[turn], word)));
            }
        }

        return merged;
    }
}
