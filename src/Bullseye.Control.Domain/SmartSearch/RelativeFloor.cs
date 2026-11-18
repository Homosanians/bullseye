using System.Runtime.InteropServices;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// Where a query's scores of one kind lie, read from a bounded sample of them (<see cref="ScopedRanking"/>): about how many owners there are,
/// their median, and their median absolute deviation scaled to a normal's sigma.
/// </summary>
public sealed record ScoreSpread(int Count, double Median, double Deviation)
{
    /// <summary>The scale that makes a median absolute deviation comparable with a standard deviation.</summary>
    private const double NormalScale = 1.4826;

    private float[] _sorted = [];

    /// <summary>The spread of these scores (the array is reordered); <paramref name="count"/> is how many they stand for, when they are a sample.</summary>
    public static ScoreSpread Of(float[] scores, int? count = null)
    {
        ArgumentNullException.ThrowIfNull(scores);
        if (scores.Length == 0)
        {
            return new ScoreSpread(0, 0, 0);
        }

        Array.Sort(scores);
        double median = Middle(scores);
        float[] deviations = [.. scores.Select(score => (float)Math.Abs(score - median))];
        Array.Sort(deviations);
        return new ScoreSpread(count ?? scores.Length, median, NormalScale * Middle(deviations)) { _sorted = scores };
    }

    /// <summary>The share of the scores at or above <paramref name="least"/>, from 0 to 1.</summary>
    public double ShareFrom(double least)
    {
        if (_sorted.Length == 0)
        {
            return 0;
        }

        int low = 0, high = _sorted.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_sorted[middle] < least)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return (_sorted.Length - low) / (double)_sorted.Length;
    }

    private static double Middle(float[] sorted)
    {
        int half = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[half] : (sorted[half - 1] + (double)sorted[half]) / 2;
    }
}

/// <summary>
/// One kind's answer to a query: <paramref name="Best"/>, its best owners that pass the other conditions, best first;
/// <paramref name="Top"/>, its very best in the cameras and time whatever those conditions say; and the spread of what it scored there.
/// </summary>
public sealed record KindAnswer(string Kind, ScoreSpread Spread, IReadOnlyList<RankedOwner> Best, IReadOnlyList<RankedOwner> Top);

/// <summary>A ranked owner with the word its score earns.</summary>
public sealed record WordedOwner(RankedOwner Owner, string Word);

/// <summary>The scores of one model that <see cref="RelativeFloor"/> reads, all below its lowest good.</summary>
/// <param name="Plausible">Under it a result is answered only as part of a broad query's class.</param>
/// <param name="Confident">The best score from which results may be answered for rising above the query's usual score.</param>
/// <param name="BroadBest">The best score from which a query may be broad.</param>
/// <param name="BroadBand">How near the best a score counts towards <see cref="RelativeFloor.BroadShare"/>.</param>
/// <param name="BroadMargin">How far under the best a broad query reaches.</param>
public sealed record FloorScores(double Plausible, double Confident, double BroadBest, double BroadBand, double BroadMargin);

/// <summary>
/// Scored rows taken per owner kind: each kind's best owners that pass the other conditions (<see cref="VectorRanking"/>), its very best
/// whatever they say, and a sample of its owners' best scores for <see cref="Spread"/>. All but the first are taken before the other
/// conditions, so a filter only ever narrows what the same sentence answers without it.
/// <para>
/// <b>Bounded.</b> The sample holds at most <see cref="SampleSize"/> owners of a kind, however many are in scope: those whose id hashes
/// under a threshold, which halves whenever they grow past the size. An owner is in or out by its id alone, so all its rows count, and the
/// same owners give the same sample in any order. Not for use from several threads at once.
/// </para>
/// </summary>
/// <param name="capacity">How many owners of each kind to hold.</param>
/// <param name="owners">When given, only the owners it admits are ranked.</param>
public sealed class ScopedRanking(int capacity, Func<string, string, bool>? owners = null) : IScoreSink
{
    /// <summary>The most owners of a kind sampled: the median of this many is within about 2% of a sigma of the whole's.</summary>
    public const int SampleSize = 4096;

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
            kind = new Kind(new VectorRanking(capacity, owners), new VectorRanking(RelativeFloor.BestFew));
            _kinds[ownerKind] = kind;
        }

        kind.Sample(ownerId, score);
        kind.Admitted.Offer(ownerKind, ownerId, cameraId, score, atMs);
        kind.Whole.Offer(ownerKind, ownerId, cameraId, score, atMs);
    }

    /// <summary>The kind's best owners that pass the other conditions, best first.</summary>
    public IReadOnlyList<RankedOwner> Best(string ownerKind) => _kinds.TryGetValue(ownerKind, out Kind? kind) ? kind.Admitted.Top() : [];

    /// <summary>The kind's very best owners (<see cref="RelativeFloor.BestFew"/>), whatever the other conditions say.</summary>
    public IReadOnlyList<RankedOwner> Top(string ownerKind) => _kinds.TryGetValue(ownerKind, out Kind? kind) ? kind.Whole.Top() : [];

    /// <summary>How many of the kind's owners the sample holds.</summary>
    public int Sampled(string ownerKind) => _kinds.TryGetValue(ownerKind, out Kind? kind) ? kind.Scores.Count : 0;

    /// <summary>The spread of the kind's owners, each by its best score, from the sample.</summary>
    public ScoreSpread Spread(string ownerKind)
    {
        if (!_kinds.TryGetValue(ownerKind, out Kind? kind))
        {
            return ScoreSpread.Of([]);
        }

        return ScoreSpread.Of([.. kind.Scores.Values], (int)Math.Min(int.MaxValue, (long)kind.Scores.Count << kind.Halvings));
    }

    /// <summary>FNV-1a over the id, its bits mixed: ids that begin alike (a time prefix) spread evenly.</summary>
    private static uint Hash(string id)
    {
        uint hash = 2166136261;
        foreach (char letter in id)
        {
            hash = (hash ^ letter) * 16777619;
        }

        hash = (hash ^ (hash >> 16)) * 0x85EBCA6B;
        hash = (hash ^ (hash >> 13)) * 0xC2B2AE35;
        return hash ^ (hash >> 16);
    }

    private sealed record Kind(VectorRanking Admitted, VectorRanking Whole)
    {
        public Dictionary<string, float> Scores { get; } = new(StringComparer.Ordinal);

        public int Halvings { get; private set; }

        public void Sample(string id, float score)
        {
            if (!Within(Hash(id), Halvings))
            {
                return;
            }

            ref float best = ref CollectionsMarshal.GetValueRefOrAddDefault(Scores, id, out bool seen);
            best = seen ? Math.Max(best, score) : score;
            while (Scores.Count > SampleSize)
            {
                Halvings++;
                foreach (string held in Scores.Keys.Where(key => !Within(Hash(key), Halvings)).ToList())
                {
                    Scores.Remove(held);
                }
            }
        }

        private static bool Within(uint hash, int halvings) => halvings == 0 || (halvings < 32 && hash >> (32 - halvings) == 0);
    }
}

/// <summary>
/// Which ranked results a query answers. The fixed bands were measured on another set and leave real footage with nothing, while the order
/// is sound, so the floor is read from what the same query scored in the same cameras and time, per model version and owner kind. A result
/// is answered when any of these holds:
/// <list type="number">
/// <item>it is at least good by its band;</item>
/// <item>it is plausible and among the kind's very best (<see cref="BestFew"/>), or the scope holds too few owners to have a distribution;</item>
/// <item>it is plausible, the query's best is confident, and it rises <see cref="LeastZ"/> deviations above the query's median;</item>
/// <item>the query is <b>broad</b> and it is within <see cref="FloorScores.BroadMargin"/> of the best, plausible or not: when a class is much
/// of what the cameras saw ("person"), the median and the deviation describe that class, and only its top would rise above them. An object query
/// is broad when its best reaches <see cref="FloorScores.BroadBest"/>, <see cref="BroadShare"/> of the owners lie within
/// <see cref="FloorScores.BroadBand"/> of it, and <see cref="BroadPlausibleShare"/> of them are plausible, so one outlier over a crowd of
/// poor scores is no class. Objects only: a scene is a whole picture, of no class.</item>
/// </list>
/// Every input is taken before the filter's other conditions, so a filter only narrows. Constants, measured on the owner's box (2026-11-18,
/// SigLIP 2, 2,029 objects and 868 scenes), not settings. Saved conditions, notices and rules do not come here: a floor over a query's
/// results means nothing for one event.
/// </summary>
public static class RelativeFloor
{
    /// <summary>How many deviations above the median rule 3 asks: at 2 "white car" kept 6 objects, at 1.5 it keeps 115, all vehicles in the first 50.</summary>
    public const double LeastZ = 1.5;

    /// <summary>The least deviation counted, so that a flat distribution does not make every hair above it count.</summary>
    public const double LeastDeviation = 0.005;

    /// <summary>Below about this many owners of a kind there is no distribution to read: plausible is enough.</summary>
    public const int LeastCandidates = 30;

    /// <summary>How many of a kind's very best are answered, when plausible, though nothing else lets them through.</summary>
    public const int BestFew = 2;

    /// <summary>The share of owners near the best that makes a query broad: "person" measured 43%, "машина" 14%; things never filmed whose best reaches the broad score, 7% at most.</summary>
    public const double BroadShare = 0.10;

    /// <summary>The share of owners that must be plausible for a query to be broad: "человек" measured 2.8%, the lowest of the classes; things never filmed 0.5% at most.</summary>
    public const double BroadPlausibleShare = 0.02;

    /// <summary>How near the best counts towards <see cref="BroadShare"/>, as a share of the model's lowest good (SigLIP 2: about 0.03).</summary>
    public const double BroadBandShare = 0.26;

    /// <summary>
    /// How far under the best a broad query reaches, as a share of the model's lowest good (SigLIP 2: about 0.04). It goes under plausible on
    /// purpose, a trade the owner chose: most people score under it, so stopping there found 6% of them for "person", and this finds 88%. The
    /// extras read "possible", and he would rather look through them. The price: on a short scope a thing never filmed can pass the gates and
    /// answer dozens (55 once, in 25 such queries over 18 days). A least count of plausible owners removed that case but lost scoped recall
    /// ("person" per day from 57% to 43% at 5), so there is none.
    /// </summary>
    public const double BroadMarginShare = 0.35;

    /// <summary>The model's plausible score, as a share of its lowest good (SigLIP 2: 0.095).</summary>
    public const double PlausibleShare = 5.0 / 6;

    /// <summary>The model's confident best, as a share of its lowest good (SigLIP 2: 0.106).</summary>
    public const double ConfidentShare = 13.0 / 14;

    /// <summary>The best a broad query needs, as a share of the model's lowest good (SigLIP 2: 0.09975).</summary>
    public const double BroadBestShare = 7.0 / 8;

    /// <summary>The scores of a model, whatever the query's language.</summary>
    public static FloorScores Scores(ScoreBands bands)
    {
        ArgumentNullException.ThrowIfNull(bands);
        double good = bands.Lower.Good;
        return new FloorScores(good * PlausibleShare, good * ConfidentShare, good * BroadBestShare, good * BroadBandShare, good * BroadMarginShare);
    }

    /// <summary>The results of one kind that are answered, best first.</summary>
    /// <param name="classes">Whether a query may be broad for this kind (objects).</param>
    public static IReadOnlyList<RankedOwner> Keep(KindAnswer answer, ScoreBand band, FloorScores scores, bool classes)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(band);
        ArgumentNullException.ThrowIfNull(scores);
        ScoreSpread spread = answer.Spread;
        double best = answer.Top.Count > 0 ? answer.Top[0].Score : double.NegativeInfinity;
        bool few = spread.Count < LeastCandidates;
        double risen = best >= scores.Confident ? spread.Median + (LeastZ * Math.Max(spread.Deviation, LeastDeviation)) : double.PositiveInfinity;
        double reach = classes && !few && best >= scores.BroadBest
            && spread.ShareFrom(best - scores.BroadBand) >= BroadShare && spread.ShareFrom(scores.Plausible) >= BroadPlausibleShare
            ? best - scores.BroadMargin
            : double.PositiveInfinity;
        var top = new HashSet<string>(answer.Top.Take(BestFew).Select(owner => owner.OwnerId), StringComparer.Ordinal);
        return
        [
            .. answer.Best.Where(owner => owner.Score >= band.Good
                || owner.Score >= reach
                || (owner.Score >= scores.Plausible && (few || owner.Score >= risen || top.Contains(owner.OwnerId)))),
        ];
    }

    /// <summary>The kinds' results as one list, best matches first: surer words first, and within a word by score alone.</summary>
    public static IReadOnlyList<WordedOwner> Merge(IReadOnlyList<IReadOnlyList<RankedOwner>> kinds, ScoreBand band)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(band);
        return
        [
            .. kinds.SelectMany(kind => kind)
                .Select(owner => new WordedOwner(owner, StrengthWords.OfRanked(owner.Score, band)))
                .OrderBy(one => one.Word switch { StrengthWords.Strong => 0, StrengthWords.Good => 1, _ => 2 })
                .ThenByDescending(one => one.Owner.Score)
                .ThenBy(one => one.Owner.OwnerKind, StringComparer.Ordinal)
                .ThenBy(one => one.Owner.OwnerId, StringComparer.Ordinal),
        ];
    }
}
