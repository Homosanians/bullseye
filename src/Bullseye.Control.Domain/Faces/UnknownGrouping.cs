namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// One large face as the grouping sees it: its track, camera, time, quality and vector. <see cref="NamedAs"/> is the person its track
/// already names (or gave a sample to); null for an unknown face.
/// </summary>
public sealed record UnknownFace(string Id, string ObjectId, string CameraId, DateTimeOffset At, double Quality, IReadOnlyList<float> Vector, string Model,
    string ModelVersion)
{
    /// <summary>The person this face's track names or was enrolled from; null while it names nobody.</summary>
    public string? NamedAs { get; init; }

    /// <summary>The split its track was moved into (Split off); null while it was never split off a group.</summary>
    public string? Split { get; init; }
}

/// <summary>
/// A group of unknown faces alike: a computed view, never a person (1h D9). <see cref="Faces"/> are its unknown faces; <see cref="Linked"/>
/// the faces of named tracks it links to, which are never shown or counted but say whom the group already is (<see cref="NamedAs"/>). Known
/// by its best unknown face (<see cref="Id"/>, the highest quality, a tie to the lower id), counted by its unknown tracks.
/// </summary>
public sealed record UnknownGroup(IReadOnlyList<UnknownFace> Faces, IReadOnlyList<UnknownFace> Linked)
{
    /// <summary>The group's best unknown face: what it is shown by and known by.</summary>
    public UnknownFace Best { get; } = Faces.OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal).First();

    /// <summary>The group's id: its best face's id.</summary>
    public string Id => Best.Id;

    /// <summary>How many unknown tracks (sightings) the group holds: a track's crops count once.</summary>
    public int Tracks => Faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal).Count();

    /// <summary>
    /// The person the group already is: of the named faces it links to, the one seen most recently (a tie to the lower id); null when it
    /// links to none. Read from the data alone, so it holds across a restart.
    /// </summary>
    public string? NamedAs { get; } = Linked.OrderByDescending(face => face.At).ThenBy(face => face.Id, StringComparer.Ordinal).FirstOrDefault()?.NamedAs;
}

/// <summary>
/// Unknown faces grouped by likeness (1h D9), so a person seen many times is named once: single link at the match threshold (two faces
/// whose cosine is at or above it are in one group, and so is everything linked to either), and the crops of one track always together.
/// Only vectors of one model and version are compared. Faces of named tracks (<see cref="UnknownFace.NamedAs"/>) are never grouped or shown: a
/// group with a face alike to one is linked to that person (<see cref="UnknownGroup.NamedAs"/>), but they never join two groups. Faces split
/// apart (<see cref="UnknownFace.Split"/>, Split off) are never in one group, however alike: each split groups on its own. The callers give only large faces (a small face only links a track) of cameras the
/// user may watch, so a face they may not see never joins two groups. Brute force over a bounded set. Pure.
/// </summary>
public static class UnknownGrouping
{
    /// <summary>The groups, the most recently seen first; a tie to the lower id.</summary>
    public static IReadOnlyList<UnknownGroup> Group(IReadOnlyList<UnknownFace> faces, double threshold)
    {
        ArgumentNullException.ThrowIfNull(faces);
        // The unknown faces are grouped among themselves; a named face never joins two groups, it only says whom a group touches.
        UnknownFace[] unknown = [.. faces.Where(face => face.NamedAs is null)];
        UnknownFace[] named = [.. faces.Where(face => face.NamedAs is not null)];
        int[] parent = [.. Enumerable.Range(0, unknown.Length)];
        var firstOfTrack = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < unknown.Length; i++)
        {
            if (firstOfTrack.TryGetValue(unknown[i].ObjectId, out int first))
            {
                if (SameSide(unknown[i], unknown[first]))
                {
                    Join(parent, i, first);
                }
            }
            else
            {
                firstOfTrack[unknown[i].ObjectId] = i;
            }

            for (int j = 0; j < i; j++)
            {
                if (SameSide(unknown[i], unknown[j]) && Alike(unknown[i], unknown[j], threshold))
                {
                    Join(parent, i, j);
                }
            }
        }

        return [.. Enumerable.Range(0, unknown.Length)
            .GroupBy(i => Root(parent, i))
            .Select(members => members.Select(i => unknown[i]).ToList())
            .Select(members => new UnknownGroup(members, [.. named.Where(face => members.Any(member => Alike(member, face, threshold)))]))
            .OrderByDescending(group => group.Faces.Max(face => face.At))
            .ThenBy(group => group.Id, StringComparer.Ordinal)];
    }

    /// <summary>Whether two unknown faces may be in one group: never across a split (Split off), however alike.</summary>
    private static bool SameSide(UnknownFace a, UnknownFace b) => string.Equals(a.Split, b.Split, StringComparison.Ordinal);

    private static bool Alike(UnknownFace a, UnknownFace b, double threshold) =>
        string.Equals(a.Model, b.Model, StringComparison.Ordinal) && string.Equals(a.ModelVersion, b.ModelVersion, StringComparison.Ordinal)
        && a.Vector.Count == b.Vector.Count && FaceMatcher.Cosine(a.Vector, b.Vector) >= threshold;

    private static int Root(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }

        return i;
    }

    private static void Join(int[] parent, int a, int b)
    {
        int ra = Root(parent, a), rb = Root(parent, b);
        if (ra != rb)
        {
            parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
    }
}
