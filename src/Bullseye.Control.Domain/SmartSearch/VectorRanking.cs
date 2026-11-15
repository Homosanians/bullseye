namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// An owner of vectors (an object or a scene) as a ranked answer holds it: its best row's score, and that row's camera and moment, so the
/// result's reason names the crop that scored (1g D3).
/// </summary>
/// <param name="OwnerKind"><c>object</c> or <c>scene</c>.</param>
public sealed record RankedOwner(string OwnerKind, string OwnerId, string CameraId, float Score, DateTimeOffset At);

/// <summary>
/// The ranking of scored rows by owner (1g D3, D12): an owner scores by its <b>best</b> row, never by an average of its rows (an average
/// hides what shows on one crop only), so top-k counts owners, not crops. Rows may be offered from several sources (the resident index and
/// the older hours read from the database) and in any order: an owner whose rows come from both still scores once. Ties are ordered by
/// owner kind, then id, so an answer never shuffles. Not for use from several threads at once.
/// </summary>
public sealed class VectorRanking
{
    private readonly Dictionary<(string Kind, string Id), (string Camera, float Score, long AtMs)> _best = [];

    /// <summary>How many owners have been offered.</summary>
    public int Owners => _best.Count;

    /// <summary>Offers one scored row of an owner; it is kept only when it beats the owner's best so far.</summary>
    public void Offer(string ownerKind, string ownerId, string cameraId, float score, long atMs)
    {
        (string, string) key = (ownerKind, ownerId);
        if (!_best.TryGetValue(key, out (string Camera, float Score, long AtMs) best) || score > best.Score)
        {
            _best[key] = (cameraId, score, atMs);
        }
    }

    /// <summary>The <paramref name="k"/> best owners, best first; only those <paramref name="owners"/> admits when it is given.</summary>
    public IReadOnlyList<RankedOwner> Top(int k, Func<string, string, bool>? owners = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(k);
        return
        [
            .. _best
                .Where(pair => owners is null || owners(pair.Key.Kind, pair.Key.Id))
                .OrderByDescending(pair => pair.Value.Score)
                .ThenBy(pair => pair.Key.Kind, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Id, StringComparer.Ordinal)
                .Take(k)
                .Select(pair => new RankedOwner(pair.Key.Kind, pair.Key.Id, pair.Value.Camera, pair.Value.Score,
                    DateTimeOffset.FromUnixTimeMilliseconds(pair.Value.AtMs))),
        ];
    }
}
