namespace Bullseye.Control.Domain.Faces;

/// <summary>One large face that named nobody, as the grouping sees it: its track, camera, time, quality and vector.</summary>
public sealed record UnknownFace(string Id, string ObjectId, string CameraId, DateTimeOffset At, double Quality, IReadOnlyList<float> Vector, string Model,
    string ModelVersion);

/// <summary>
/// A group of unknown faces alike: a computed view, never a person (1h D9). Known by its best face (<see cref="Id"/>, the highest quality,
/// a tie to the lower id), counted by its tracks.
/// </summary>
public sealed record UnknownGroup(IReadOnlyList<UnknownFace> Faces)
{
    /// <summary>The group's best face: what it is shown by and known by.</summary>
    public UnknownFace Best { get; } = Faces.OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal).First();

    /// <summary>The group's id: its best face's id.</summary>
    public string Id => Best.Id;

    /// <summary>How many tracks (sightings) the group holds: a track's crops count once.</summary>
    public int Tracks => Faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal).Count();
}

/// <summary>
/// Unknown faces grouped by likeness (1h D9), so a person seen many times is named once: single link at the match threshold (two faces
/// whose cosine is at or above it are in one group, and so is everything linked to either), and the crops of one track always together.
/// Only vectors of one model and version are compared. The callers give only large faces (a small face only links a track) of cameras the
/// user may watch, so a face they may not see never joins two groups. Brute force over a bounded set. Pure.
/// </summary>
public static class UnknownGrouping
{
    /// <summary>The groups, the most recently seen first; a tie to the lower id.</summary>
    public static IReadOnlyList<UnknownGroup> Group(IReadOnlyList<UnknownFace> faces, double threshold)
    {
        ArgumentNullException.ThrowIfNull(faces);
        int[] parent = [.. Enumerable.Range(0, faces.Count)];
        var firstOfTrack = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < faces.Count; i++)
        {
            if (firstOfTrack.TryGetValue(faces[i].ObjectId, out int first))
            {
                Join(parent, i, first);
            }
            else
            {
                firstOfTrack[faces[i].ObjectId] = i;
            }

            for (int j = 0; j < i; j++)
            {
                if (Alike(faces[i], faces[j], threshold))
                {
                    Join(parent, i, j);
                }
            }
        }

        return [.. Enumerable.Range(0, faces.Count)
            .GroupBy(i => Root(parent, i))
            .Select(members => new UnknownGroup([.. members.Select(i => faces[i])]))
            .OrderByDescending(group => group.Faces.Max(face => face.At))
            .ThenBy(group => group.Id, StringComparer.Ordinal)];
    }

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
