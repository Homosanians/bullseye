namespace Bullseye.Control.Domain.Search;

/// <summary>Merges lanes that are each sorted by id, newest first.</summary>
public static class LaneMerge
{
    /// <summary>Merges lanes each sorted by id descending; returns the first <paramref name="limit"/> and whether more exist.</summary>
    public static (IReadOnlyList<T> Page, bool More) Take<T>(IReadOnlyList<IReadOnlyList<T>> lanes, int limit, Func<T, string> id)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        int[] heads = new int[lanes.Count];
        List<T> page = [];
        string? last = null;
        while (true)
        {
            int best = -1;
            string? bestId = null;
            for (int lane = 0; lane < lanes.Count; lane++)
            {
                if (heads[lane] < lanes[lane].Count)
                {
                    string candidate = id(lanes[lane][heads[lane]]);
                    if (bestId is null || string.CompareOrdinal(candidate, bestId) > 0)
                    {
                        best = lane;
                        bestId = candidate;
                    }
                }
            }

            if (best < 0)
            {
                return (page, false);
            }

            T row = lanes[best][heads[best]++];

            // A row can be in one lane only, but a repeated id is never listed twice.
            if (last is not null && string.Equals(last, bestId, StringComparison.Ordinal))
            {
                continue;
            }

            if (page.Count == limit)
            {
                return (page, true);
            }

            page.Add(row);
            last = bestId;
        }
    }
}
