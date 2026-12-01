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

    /// <summary>The moment the face was seen (its frame); null when it is not known.</summary>
    public DateTimeOffset? Seen { get; init; }
}

/// <summary>
/// A group of unknown faces alike: a computed view, never a person (1h D9). <see cref="Faces"/> are its unknown faces; <see cref="Linked"/>
/// the faces of named tracks it links to, which are never shown or counted but say whom the group may already be (<see cref="NamedAs"/>).
/// Known by its best unknown face (<see cref="Id"/>, the highest quality, a tie to the lower id), counted by its unknown tracks.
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
    /// The people the group links to, the one seen most recently first (a tie to the lower face id), each once. Read from the data alone,
    /// so it holds across a restart. Whom the group looks like is the first of them its faces could be added to: the faces' own likeness to
    /// that person's samples decides, never a link alone (the control host's group check).
    /// </summary>
    public IReadOnlyList<string> LinkedPeople { get; } = [.. Linked.OrderByDescending(face => face.At).ThenBy(face => face.Id, StringComparer.Ordinal)
        .Select(face => face.NamedAs).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>The person the group links to most recently; null when it links to none. A candidate only: see <see cref="LinkedPeople"/>.</summary>
    public string? NamedAs => LinkedPeople.Count > 0 ? LinkedPeople[0] : null;

    /// <summary>
    /// The people this group was split off from (PR 548 re-review): named on the other side of one of its splits. Its faces are never
    /// added to them, and it never looks like them.
    /// </summary>
    public IReadOnlySet<string> SplitFrom { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}


/// <summary>
/// One Split off (PR 548 review): the tracks moved out of a group (<paramref name="Apart"/>) and the tracks left in it
/// (<paramref name="Kept"/>). The grouping never joins the two sides: a cannot-link between them, held however alike their faces are and
/// whatever faces come later.
/// </summary>
public sealed record FaceSplit(string Id, IReadOnlySet<string> Kept, IReadOnlySet<string> Apart);

/// <summary>
/// Unknown faces grouped by likeness (1h D9), so a person seen many times is named once. Single link chained a pink blob, part of a car and
/// half-faces into one group of 57 sightings; the rule since:
/// <list type="bullet">
/// <item><b>Clear faces only.</b> A face under the recognition floor (<see cref="FaceClarity"/>) is in no group and links none: junk is alike
/// to junk.</item>
/// <item><b>Average link.</b> Two groups join only when the mean cosine over every pair of their faces is at or above the match threshold,
/// so a face alike to its neighbour alone never pulls in a third face unlike the first.</item>
/// <item><b>Core faces bridge.</b> A face alike to faces of at least <see cref="CoreNeighbours"/> other tracks (a track counted once,
/// however many of its crops) is a core face. Two groups of several tracks join only through a link between two core faces; a group of
/// one track may join through any face. So a face alike to one other sighting alone never merges two groups, and a face alike to both
/// groups merges them only when the groups are alike on average too.</item>
/// <item><b>Together and apart.</b> The crops of one track are always together. Faces of two tracks on one camera seen within
/// <see cref="SameMoment"/> of each other are two people in one picture: never one group.</item>
/// </list>
/// Only vectors of one model and version are compared; others count as unlike. Faces of named tracks (<see cref="UnknownFace.NamedAs"/>) are
/// never grouped or shown: a group with a face alike to one links to that person (<see cref="UnknownGroup.LinkedPeople"/>), but they never
/// join two groups.
/// <para>
/// The links are tried the most alike first (Kruskal's order). The pair sums are kept per pair of groups and updated at each join, so 600
/// faces cost one 600 x 600 table and a pass over a row per join. Splits (<see cref="FaceSplit"/>) are cannot-links: a link that would put
/// both sides of a split in one group is left out. So a face seen later joins the side it is most alike to, never both, and never bridges
/// them.
/// </para>
/// <para>
/// A side's faces that are not grouped still hold it (PR 548 re-review): the named faces of its tracks, and the faces given in
/// <c>beyond</c> (of its tracks past the newest faces grouped). They are anchors: a group linked to one takes its side, so it never joins
/// the other side, but an anchor never joins two groups and is never shown. A group never links to a person named on the other side of
/// one of its splits, and says whom it was split off from (<see cref="UnknownGroup.SplitFrom"/>).
/// </para>
/// The callers give only large faces (a small face only links a track) of cameras the user may watch, so a face they may not see never
/// joins two groups. Pure.
/// </summary>
public static class UnknownGrouping
{
    /// <summary>
    /// How many other tracks a face must be alike to to be a core face, one that may join two groups (after the faces
    /// research: a density rule, as clustering with a least number of points uses, with 2 neighbours besides the face itself). Tracks, not
    /// crops: two crops of one sighting are one neighbour (PR 552 review). A person seen three times has core faces; a face alike to one
    /// other sighting alone, however many of its crops, is none. A face alike to one sighting of each of two groups is core, and there the
    /// average link decides.
    /// </summary>
    public const int CoreNeighbours = 2;

    /// <summary>
    /// How close in time two faces of different tracks on one camera are seen at the same moment: one picture, so two people. A job's frames
    /// are read at least this far apart, and a face's moment is its frame's.
    /// </summary>
    public static readonly TimeSpan SameMoment = TimeSpan.FromSeconds(1);

    /// <summary>The groups, the most recently seen first; a tie to the lower id.</summary>
    public static IReadOnlyList<UnknownGroup> Group(IReadOnlyList<UnknownFace> faces, double threshold, IReadOnlyList<FaceSplit>? splits = null,
        IReadOnlyList<UnknownFace>? beyond = null)
    {
        ArgumentNullException.ThrowIfNull(faces);
        splits ??= [];
        // An unclear face (under the recognition floor) is in no group and links none, named or not.
        UnknownFace[] clear = [.. faces.Where(face => FaceClarity.IsClear(face.Quality))];
        UnknownFace[] further = [.. (beyond ?? []).Where(face => FaceClarity.IsClear(face.Quality))];

        // The unknown faces are grouped among themselves; a named face never joins two groups, it only says whom a group touches.
        UnknownFace[] unknown = [.. clear.Where(face => face.NamedAs is null)];
        UnknownFace[] named = [.. clear.Where(face => face.NamedAs is not null)];
        HashSet<(int Split, bool Apart)> SidesOf(UnknownFace face)
        {
            var found = new HashSet<(int Split, bool Apart)>();
            for (int s = 0; s < splits.Count; s++)
            {
                if (splits[s].Apart.Contains(face.ObjectId))
                {
                    found.Add((s, true));
                }
                else if (splits[s].Kept.Contains(face.ObjectId))
                {
                    found.Add((s, false));
                }
            }

            return found;
        }

        static bool Opposed(HashSet<(int Split, bool Apart)> a, HashSet<(int Split, bool Apart)> b) => a.Any(side => b.Contains((side.Split, !side.Apart)));

        // Each group's sides of the splits: (split, apart); and the anchors that hold a side without being grouped.
        HashSet<(int Split, bool Apart)>[] sides = [.. unknown.Select(SidesOf)];
        UnknownFace[] anchors = [.. named.Concat(further).Where(face => SidesOf(face).Count > 0)];
        HashSet<(int Split, bool Apart)>[] anchorSides = [.. anchors.Select(SidesOf)];
        int n = unknown.Length;
        var table = new GroupTable(n);
        bool[] core = new bool[n];

        // The crops of one track first, then every pair alike, the most alike first; a tie in the order the faces came. An anchor is
        // numbered after the unknown faces.
        var links = new List<(double Cosine, int A, int B)>();
        var firstOfTrack = new Dictionary<string, int>(StringComparer.Ordinal);
        // The other tracks each face is alike to: a track's several crops count once (PR 552 review).
        HashSet<string>[] neighbours = [.. Enumerable.Range(0, n).Select(_ => new HashSet<string>(StringComparer.Ordinal))];
        for (int i = 0; i < n; i++)
        {
            if (firstOfTrack.TryGetValue(unknown[i].ObjectId, out int first))
            {
                links.Add((double.PositiveInfinity, first, i));
            }
            else
            {
                firstOfTrack[unknown[i].ObjectId] = i;
            }

            for (int j = 0; j < i; j++)
            {
                bool sameTrack = string.Equals(unknown[i].ObjectId, unknown[j].ObjectId, StringComparison.Ordinal);
                double cosine = Cosine(unknown[i], unknown[j]) ?? -1;
                bool apart = !sameTrack && SeenTogether(unknown[i], unknown[j]);
                table.Pair(i, j, cosine, apart);
                if (!sameTrack && !apart && cosine >= threshold)
                {
                    links.Add((cosine, j, i));
                    neighbours[i].Add(unknown[j].ObjectId);
                    neighbours[j].Add(unknown[i].ObjectId);
                }
            }

            for (int k = 0; k < anchors.Length; k++)
            {
                if (Cosine(unknown[i], anchors[k]) is { } cosine && cosine >= threshold)
                {
                    links.Add((cosine, i, n + k));
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            core[i] = neighbours[i].Count >= CoreNeighbours;
        }

        foreach ((double cosine, int a, int b) in links.OrderByDescending(link => link.Cosine).ThenBy(link => link.A).ThenBy(link => link.B))
        {
            int ra = table.Root(a);
            if (b >= n)
            {
                // An anchor: the group takes its side, unless it holds the other; the anchor joins nothing.
                HashSet<(int Split, bool Apart)> held = anchorSides[b - n];
                if (!Opposed(sides[ra], held))
                {
                    sides[ra].UnionWith(held);
                }

                continue;
            }

            int rb = table.Root(b);
            if (ra == rb || Opposed(sides[ra], sides[rb]) || table.Apart(ra, rb))
            {
                continue;
            }

            // A track's own crops always join; two groups only when alike on average, and two groups of several tracks only through two
            // core faces.
            bool forced = double.IsPositiveInfinity(cosine);
            if (!forced && (table.Mean(ra, rb) < threshold || (table.ManyTracks(ra) && table.ManyTracks(rb) && !(core[a] && core[b]))))
            {
                continue;
            }

            int into = table.Join(ra, rb, sameTrack: forced);
            sides[into].UnionWith(sides[into == ra ? rb : ra]);
        }

        return [.. Enumerable.Range(0, n)
            .GroupBy(table.Root)
            .Select(members =>
            {
                List<UnknownFace> grouped = [.. members.Select(i => unknown[i])];
                HashSet<(int Split, bool Apart)> held = sides[members.Key];
                return new UnknownGroup(grouped, [.. named.Where(face => !Opposed(held, SidesOf(face)) && grouped.Any(member => Cosine(member, face) >= threshold))])
                {
                    SplitFrom = anchors.Where(anchor => anchor.NamedAs is not null && Opposed(held, SidesOf(anchor)))
                        .Select(anchor => anchor.NamedAs!).ToHashSet(StringComparer.Ordinal),
                };
            })
            .OrderByDescending(group => group.Faces.Max(face => face.At))
            .ThenBy(group => group.Id, StringComparer.Ordinal)];
    }

    /// <summary>Two faces of different tracks on one camera seen within <see cref="SameMoment"/>: two people in one picture.</summary>
    private static bool SeenTogether(UnknownFace a, UnknownFace b) =>
        a.Seen is { } at && b.Seen is { } bt && string.Equals(a.CameraId, b.CameraId, StringComparison.Ordinal) && (at - bt).Duration() <= SameMoment;

    /// <summary>The cosine of two faces of one model and version; null for faces that cannot be compared.</summary>
    private static double? Cosine(UnknownFace a, UnknownFace b) =>
        string.Equals(a.Model, b.Model, StringComparison.Ordinal) && string.Equals(a.ModelVersion, b.ModelVersion, StringComparison.Ordinal)
        && a.Vector.Count == b.Vector.Count ? FaceMatcher.Cosine(a.Vector, b.Vector) : null;

    /// <summary>
    /// The groups being built: a union-find over the faces, with, for each pair of groups by their roots, the sum of their faces' pairwise
    /// cosines and whether any two of their faces were seen together, and for each group its size and whether it holds several tracks.
    /// </summary>
    private sealed class GroupTable
    {
        private readonly int _n;
        private readonly int[] _parent;
        private readonly int[] _size;
        private readonly bool[] _manyTracks;
        private readonly double[] _sum;
        private readonly bool[] _apart;

        public GroupTable(int n)
        {
            _n = n;
            _parent = [.. Enumerable.Range(0, n)];
            _size = [.. Enumerable.Repeat(1, n)];
            _manyTracks = new bool[n];
            _sum = new double[n * n];
            _apart = new bool[n * n];
        }

        /// <summary>Two faces' cosine and whether they were seen together.</summary>
        public void Pair(int i, int j, double cosine, bool apart)
        {
            _sum[(i * _n) + j] = _sum[(j * _n) + i] = cosine;
            _apart[(i * _n) + j] = _apart[(j * _n) + i] = apart;
        }

        public int Root(int i)
        {
            while (_parent[i] != i)
            {
                _parent[i] = _parent[_parent[i]];
                i = _parent[i];
            }

            return i;
        }

        public bool Apart(int a, int b) => _apart[(a * _n) + b];

        public double Mean(int a, int b) => _sum[(a * _n) + b] / ((double)_size[a] * _size[b]);

        public bool ManyTracks(int root) => _manyTracks[root];

        /// <summary>Joins two groups by their roots; the root of the joined group.</summary>
        public int Join(int a, int b, bool sameTrack)
        {
            int into = Math.Min(a, b), from = Math.Max(a, b);
            _parent[from] = into;
            for (int k = 0; k < _n; k++)
            {
                double sum = _sum[(into * _n) + k] + _sum[(from * _n) + k];
                bool apart = _apart[(into * _n) + k] || _apart[(from * _n) + k];
                _sum[(into * _n) + k] = _sum[(k * _n) + into] = sum;
                _apart[(into * _n) + k] = _apart[(k * _n) + into] = apart;
            }

            _size[into] += _size[from];
            _manyTracks[into] = _manyTracks[into] || _manyTracks[from] || !sameTrack;
            return into;
        }
    }
}
