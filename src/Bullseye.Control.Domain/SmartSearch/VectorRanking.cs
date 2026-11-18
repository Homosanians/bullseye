namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// An owner of vectors (an object or a scene) as a ranked answer holds it: its best row's score, and that row's camera and moment, so the
/// result's reason names the crop that scored (1g D3).
/// </summary>
/// <param name="OwnerKind"><c>object</c> or <c>scene</c>.</param>
public sealed record RankedOwner(string OwnerKind, string OwnerId, string CameraId, float Score, DateTimeOffset At);

/// <summary>What the scored rows of a query are offered to, from the index and from the database alike.</summary>
public interface IScoreSink
{
    /// <summary>Offers one scored row of an owner.</summary>
    void Offer(string ownerKind, string ownerId, string cameraId, float score, long atMs);
}

/// <summary>
/// The ranking of scored rows by owner (1g D3, D12): an owner scores by its <b>best</b> row, never by an average of its rows (an average
/// hides what shows on one crop only), so top-k counts owners, not crops. Of an owner's rows that score the same, the earliest names it.
/// <para>
/// Only the best <see cref="Capacity"/> owners are held, in a bounded set: an owner pushed out has a best below every owner held, and the
/// lowest held only rises, so if a later row of it scores above that lowest, that row is its best so far. Rows may be offered from several
/// sources (the resident index and the older hours read from the database) and in any order. Ties between owners are ordered by owner
/// kind, then id, so an answer never shuffles. Not for use from several threads at once.
/// </para>
/// </summary>
/// <param name="capacity">How many owners to hold: the most an answer can name.</param>
/// <param name="owners">When given, only the owners it admits are ranked (the filter's other conditions, D15); asked once per owner held
/// or refused, not per row.</param>
public sealed class VectorRanking(int capacity, Func<string, string, bool>? owners = null) : IScoreSink
{
    private readonly SortedSet<Entry> _held = new(Order.Instance);
    private readonly Dictionary<(string Kind, string Id), Entry> _byOwner = [];
    private readonly Dictionary<(string Kind, string Id), bool> _admitted = [];

    /// <summary>How many owners are held at most.</summary>
    public int Capacity { get; } = capacity >= 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    /// <summary>Offers one scored row of an owner; kept when it beats the owner's best so far and the owner is among the best held.</summary>
    public void Offer(string ownerKind, string ownerId, string cameraId, float score, long atMs)
    {
        if (Capacity == 0 || float.IsNaN(score))
        {
            return;
        }

        // Under the lowest held nothing can change: a held owner's best is above it, and any other owner does not get in.
        if (_held.Count == Capacity && score < _held.Min!.Score)
        {
            return;
        }

        (string, string) key = (ownerKind, ownerId);
        if (_byOwner.TryGetValue(key, out Entry? best))
        {
            if (score > best.Score || (score == best.Score && atMs < best.AtMs))
            {
                _held.Remove(best);
                Hold(new Entry(ownerKind, ownerId, cameraId, score, atMs));
            }

            return;
        }

        if (_held.Count == Capacity && !Beats(score, ownerKind, ownerId, _held.Min!))
        {
            return;
        }

        if (owners is not null)
        {
            if (!_admitted.TryGetValue(key, out bool admitted))
            {
                admitted = owners(ownerKind, ownerId);
                _admitted[key] = admitted;
            }

            if (!admitted)
            {
                return;
            }
        }

        if (_held.Count == Capacity)
        {
            Entry lowest = _held.Min!;
            _held.Remove(lowest);
            _byOwner.Remove((lowest.Kind, lowest.Id));
        }

        Hold(new Entry(ownerKind, ownerId, cameraId, score, atMs));
    }

    /// <summary>The owners held, best first; at most <paramref name="k"/> when it is given.</summary>
    public IReadOnlyList<RankedOwner> Top(int? k = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(k ?? 0);
        return
        [
            .. _held.Reverse().Take(k ?? Capacity)
                .Select(entry => new RankedOwner(entry.Kind, entry.Id, entry.Camera, entry.Score, DateTimeOffset.FromUnixTimeMilliseconds(entry.AtMs))),
        ];
    }

    private void Hold(Entry entry)
    {
        _held.Add(entry);
        _byOwner[(entry.Kind, entry.Id)] = entry;
    }

    private static bool Beats(float score, string kind, string id, Entry other) =>
        Order.Instance.Compare(new Entry(kind, id, string.Empty, score, 0), other) > 0;

    private sealed record Entry(string Kind, string Id, string Camera, float Score, long AtMs);

    /// <summary>Worst first: lower score, then a later kind and id (so among equal scores the earlier kind and id rank higher).</summary>
    private sealed class Order : IComparer<Entry>
    {
        public static readonly Order Instance = new();

        public int Compare(Entry? x, Entry? y)
        {
            int byScore = x!.Score.CompareTo(y!.Score);
            if (byScore != 0)
            {
                return byScore;
            }

            int byKind = string.CompareOrdinal(y.Kind, x.Kind);
            return byKind != 0 ? byKind : string.CompareOrdinal(y.Id, x.Id);
        }
    }
}
