using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// A group of unknown faces as the screen shows it: how many tracks, first and last seen, the cameras and its best face, and
/// <paramref name="LinkedPerson"/>, the person it looks like when the manager is shown them (PR 532: the faces a naming left out
/// say so on their card, never in a status line); null for none.
/// </summary>
public sealed record UnknownFaceGroupModel(string Id, int Count, DateTimeOffset FirstAt, DateTimeOffset LastAt, IReadOnlyList<string> Cameras, string CropUrl,
    Modules.ModuleNamedRef? LinkedPerson = null);

/// <summary>
/// The groups, the most recently seen first. <paramref name="Truncated"/> is true when the bounds cut them short (the newest faces only
/// were grouped): the screen says so.
/// </summary>
public sealed record UnknownFaceGroupsResponse(IReadOnlyList<UnknownFaceGroupModel> Items, bool Truncated);

/// <summary>
/// The bounds of the unknown face groups: the most face vectors read, newest first (<paramref name="Scan"/>), and the most faces grouped
/// (<paramref name="MostFaces"/>). A test may register its own.
/// </summary>
public sealed record UnknownFaceGroupLimits(int Scan, int MostFaces)
{
    /// <summary>What Bullseye uses: 4000 vectors read, 600 faces grouped (brute force).</summary>
    public static UnknownFaceGroupLimits Default { get; } = new(4000, 600);
}

/// <summary>One sighting of a group of unknown faces: its track (<paramref name="Id"/>), camera, start and its best face's picture.</summary>
public sealed record UnknownGroupSightingModel(string Id, string Camera, DateTimeOffset At, string CropUrl);

/// <summary>A page of a group's sightings, newest first, and the cursor of the next page (null at the end).</summary>
public sealed record UnknownGroupSightingsPage(IReadOnlyList<UnknownGroupSightingModel> Items, string? Next);

/// <summary>Split off: the sightings (tracks) of a group to move into a group of their own.</summary>
public sealed record SplitFaceGroupRequest(IReadOnlyList<string>? SightingIds);

/// <summary>
/// What a split did: <paramref name="GroupId"/>, the group the sightings left behind are in now (its id moves when its best face was split
/// off), and <paramref name="SplitGroupId"/>, the group the sightings split off are in; null for one no longer shown.
/// </summary>
public sealed record FaceGroupSplitModel(string? GroupId, string? SplitGroupId);

/// <summary>Groups of unknown faces, and whether the bounds cut them short.</summary>
public sealed record UnknownGroups(IReadOnlyList<UnknownGroup> Groups, bool Truncated);

/// <summary>
/// What a group would give one person: the tracks to enrol (they agree with each other), the tracks with a usable face that did not agree
/// and stay unknown (never decided again with the group), how many had a usable face at all, and how many usable faces were left aside
/// because they are already that person's samples.
/// </summary>
public sealed record GroupEnrolment(IReadOnlyList<string> Tracks, IReadOnlyList<string> LeftOutTracks, int Usable, int Theirs = 0, bool Incomparable = false)
{
    /// <summary>How many usable faces were left out.</summary>
    public int LeftOut => LeftOutTracks.Count;
}

/// <summary>
/// The person a group of unknown faces was named as or added to, with <paramref name="Enrolled"/>, how many of its faces became their
/// samples, and <paramref name="LeftOut"/>, how many usable faces did not agree with those and stay unknown.
/// </summary>
public sealed record FaceGroupEnrolledModel(string Id, string Name, IReadOnlyList<Modules.ModuleNamedRef> Lists, IReadOnlyList<FaceSampleModel> Samples,
    DateTimeOffset CreatedAt, int Enrolled, int LeftOut)
{
    /// <summary>The person as every faces answer shows them, with the group's counts.</summary>
    public static FaceGroupEnrolledModel Of(FaceIdentityModel person, int enrolled, int leftOut)
    {
        ArgumentNullException.ThrowIfNull(person);
        return new(person.Id, person.Name, person.Lists, person.Samples, person.CreatedAt, enrolled, leftOut);
    }
}

/// <summary>
/// Names a group once: its best faces become a new person's samples, on these lists. <paramref name="Resolve"/> answers a group linked to a
/// person already enrolled (409 <c>face-group-linked</c>): <see cref="AddToExisting"/> adds its faces to that person, <see cref="NewPerson"/>
/// makes a new one anyway; left out, a link is asked about first.
/// </summary>
public sealed record NameFaceGroupRequest(string? Name, IReadOnlyList<string>? ListIds, string? Resolve = null, string? IdentityId = null)
{
    /// <summary>Add the group's faces to the person it is linked to.</summary>
    public const string AddToExisting = "addToExisting";

    /// <summary>Make a new person even though the group is linked to one.</summary>
    public const string NewPerson = "newPerson";
}

/// <summary>
/// The Faces screen's Unknown faces: faces that named nobody, grouped by likeness (<see cref="UnknownGrouping"/>) at the
/// global match threshold, computed when asked and never stored as people. Only large faces (a small face only links a track), still
/// kept, within their camera's <c>analysis.unknown_face_days</c>, and of cameras the user may watch: a face the user may not see is left
/// out before grouping, so it neither shows nor joins two of their faces into one group (the safe rule). Bounded: the newest
/// <see cref="UnknownFaceGroupLimits.Scan"/> face vectors are read (<c>embeddings_by_module_time</c>), at most
/// <see cref="UnknownFaceGroupLimits.MostFaces"/> of them are grouped, and the answer says when either cut it short.
/// </summary>
public sealed class UnknownFaceGroups(ModuleManifest module, FaceSightingStore store, SettingsStore settings, TimeProvider time,
    UnknownFaceGroupLimits? limits = null, FaceSampleStore? samples = null)
{
    private readonly UnknownFaceGroupLimits _limits = limits ?? UnknownFaceGroupLimits.Default;

    /// <summary>The most faces of a group that become the new person's samples.</summary>
    public const int SamplesFromGroup = 5;

    /// <summary>The most sightings of a group a page holds.</summary>
    public const int SightingsPage = 50;

    /// <summary>The groups <paramref name="who"/> may see.</summary>
    public UnknownGroups Groups(Principal? who, FaceReaders readers)
    {
        ArgumentNullException.ThrowIfNull(readers);
        DateTimeOffset now = time.GetUtcNow();
        var cutoffs = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        var faces = new List<UnknownFace>();
        (IReadOnlyList<FaceSightingStore.UnknownFaceRow> rows, bool scanFull) = store.Unknown(module.Id, _limits.Scan);
        // A track a sample was enrolled from is its person's, whether or not its faces were matched again since.
        Dictionary<string, string> enrolledFrom = (samples?.All() ?? [])
            .Where(sample => sample.SourceObjectId is not null)
            .GroupBy(sample => sample.SourceObjectId!, StringComparer.Ordinal)
            .ToDictionary(each => each.Key, each => each.First().IdentityId, StringComparer.Ordinal);
        bool truncated = scanFull;
        int unknown = 0, linking = 0;
        foreach (FaceSightingStore.UnknownFaceRow row in rows)
        {
            // An unclear face is in no group (the grouping's rule): it is left out here too, so junk never spends the cap.
            StoredFace face = StoredFace.Of(row.Value);
            if (face.Small || !face.Clear || !readers.MayRead(who, row.CameraId))
            {
                continue;
            }

            if (!cutoffs.TryGetValue(row.CameraId, out DateTimeOffset? cutoff))
            {
                cutoff = FaceRetentionSweep.UnknownCutoff(settings.Resolve(row.CameraId).Settings.UnknownFaceRetention, now);
                cutoffs[row.CameraId] = cutoff;
            }

            string? named = row.NamedAs ?? enrolledFrom.GetValueOrDefault(row.ObjectId);
            // Unknown faces past their camera's retention are in no group; a named face is kept with its person and only links.
            if (named is null && cutoff is { } before && row.Created < before)
            {
                continue;
            }

            // The cap counts the unknown faces shown; the named faces that only link have a cap of their own, never counted against it.
            if (named is null)
            {
                if (unknown == _limits.MostFaces)
                {
                    truncated = true;
                    continue;
                }

                unknown++;
            }
            else
            {
                if (linking == _limits.MostFaces)
                {
                    continue;
                }

                linking++;
            }

            faces.Add(new UnknownFace(row.Id, row.ObjectId, row.CameraId, row.At, face.Quality, row.Vector, row.Model, row.ModelVersion)
            {
                NamedAs = named,
                Seen = row.Seen,
            });
        }

        // The splits of these faces' tracks: cannot-links the grouping keeps (Split off).
        FaceSplit[] splits = [.. store.Splits([.. faces.Select(face => face.ObjectId).Distinct(StringComparer.Ordinal)])
            .GroupBy(row => row.SplitId, StringComparer.Ordinal)
            .Select(split => new FaceSplit(split.Key,
                split.Where(row => !row.Apart).Select(row => row.ObjectId).ToHashSet(StringComparer.Ordinal),
                split.Where(row => row.Apart).Select(row => row.ObjectId).ToHashSet(StringComparer.Ordinal)))];

        // A side's tracks past the newest faces grouped still hold it (PR 548): their faces are read whatever their age, only to
        // anchor the side, never grouped or shown; still only large faces of cameras the user may watch.
        HashSet<string> read = [.. faces.Select(face => face.ObjectId)];
        string[] missing = [.. splits.SelectMany(split => split.Kept.Concat(split.Apart)).Where(track => !read.Contains(track)).Distinct(StringComparer.Ordinal)];
        UnknownFace[] beyond = [.. store.FacesOf(module.Id, missing)
            .Where(row => readers.MayRead(who, row.CameraId) && !StoredFace.Of(row.Value).Small)
            .Select(row => new UnknownFace(row.Id, row.ObjectId, row.CameraId, row.At, StoredFace.Of(row.Value).Quality, row.Vector, row.Model,
                row.ModelVersion)
            {
                NamedAs = row.NamedAs ?? enrolledFrom.GetValueOrDefault(row.ObjectId),
                Seen = row.Seen,
            })];
        return new UnknownGroups(UnknownGrouping.Group(faces, settings.ResolveGlobal().Settings.FaceMatchThreshold, splits, beyond), truncated);
    }

    /// <summary>A group as the screen shows it.</summary>
    public UnknownFaceGroupModel Model(UnknownGroup group, Modules.ModuleNamedRef? linked = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        return new UnknownFaceGroupModel(group.Id, group.Tracks, group.Faces.Min(face => face.At), group.Faces.Max(face => face.At),
            [.. group.Faces.Select(face => face.CameraId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            CropUrl(group.Id), linked);
    }

    /// <summary>The picture of one unknown face: a group's best, or a sighting's.</summary>
    private string CropUrl(string faceId) => $"{module.ApiPrefix.TrimStart('/')}/unknown-groups/{Uri.EscapeDataString(faceId)}/crop";

    /// <summary>
    /// A page of <paramref name="group"/>'s sightings (every time a face was seen): one per track, newest first (a tie to
    /// the higher id), each with its best face's picture, at most <paramref name="limit"/>, after <paramref name="cursor"/> (the last one of
    /// the page before). Null when the cursor is not one.
    /// </summary>
    public UnknownGroupSightingsPage? Sightings(UnknownGroup group, string? cursor, int limit)
    {
        ArgumentNullException.ThrowIfNull(group);
        (long AtMs, string Id)? after = null;
        if (cursor is not null)
        {
            if (Parse(cursor) is not { } last)
            {
                return null;
            }

            after = last;
        }

        UnknownGroupSightingModel[] tracks = [.. group.Faces
            .GroupBy(face => face.ObjectId, StringComparer.Ordinal)
            .Select(track => track.OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal).First())
            .OrderByDescending(face => face.At).ThenByDescending(face => face.ObjectId, StringComparer.Ordinal)
            .Where(face => after is not { } last || face.At.ToUnixTimeMilliseconds() < last.AtMs
                || (face.At.ToUnixTimeMilliseconds() == last.AtMs && string.CompareOrdinal(face.ObjectId, last.Id) < 0))
            .Take(limit + 1)
            .Select(face => new UnknownGroupSightingModel(face.ObjectId, face.CameraId, face.At, CropUrl(face.Id)))];
        return tracks.Length > limit
            ? new UnknownGroupSightingsPage(tracks[..limit], CursorOf(tracks[limit - 1]))
            : new UnknownGroupSightingsPage(tracks, null);
    }

    /// <summary>
    /// The track a cursor goes on after: Show more finds its group by it, so a page goes on when the group's id changed meanwhile (its best
    /// face split off). Null when the cursor is not one.
    /// </summary>
    public static string? TrackOf(string? cursor) => cursor is null ? null : Parse(cursor)?.Id;

    /// <summary>A cursor's track start (milliseconds) and track; null when it is not one.</summary>
    private static (long AtMs, string Id)? Parse(string cursor)
    {
        int cut = cursor.IndexOf('_', StringComparison.Ordinal);
        return cut <= 0 || cut == cursor.Length - 1
            || !long.TryParse(cursor.AsSpan(0, cut), NumberStyles.None, CultureInfo.InvariantCulture, out long atMs)
            ? null
            : (atMs, cursor[(cut + 1)..]);
    }

    /// <summary>The cursor that goes on after <paramref name="sighting"/>: its track's start and the track.</summary>
    private static string CursorOf(UnknownGroupSightingModel sighting) =>
        string.Create(CultureInfo.InvariantCulture, $"{sighting.At.ToUnixTimeMilliseconds()}_{sighting.Id}");

    /// <summary>
    /// The split the tracks <paramref name="tracks"/> go into when they are split off together: the same tracks always the same split, so
    /// the same request again changes nothing, and any other set of tracks another.
    /// </summary>
    public static string SplitOf(IEnumerable<string> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join('\n', tracks.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))));
        return Convert.ToHexStringLower(hash.AsSpan(0, 12));
    }

    /// <summary>The tracks whose faces would be enrolled, best face first: each track once.</summary>
    public static IReadOnlyList<string> TracksByBestFace(UnknownGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return [.. group.Faces.OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal)
            .Select(face => face.ObjectId).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Whether <paramref name="group"/> has a track the manager may read with a face fit to be a sample (<see cref="FaceGallery.Enrolable"/>:
    /// <see cref="FaceEnrolment"/>'s rule at the track's camera's <see cref="Domain.Settings.SettingPaths.FaceMinSize"/>). The Unknown faces
    /// tab shows only such groups, and naming one without is refused by this same rule, so the two never disagree. Asked of whole groups,
    /// after grouping: the unfit faces still group, and the counts, cameras and times shown describe all of a group.
    /// </summary>
    public static bool HasFaceFitToEnrol(UnknownGroup group, FaceGallery gallery, Func<string, bool> mayRead)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(mayRead);
        return TracksByBestFace(group).Where(mayRead).Any(track => gallery.Enrolable(track) is not null);
    }

    /// <summary>
    /// The tracks of <paramref name="group"/> to enrol into one person: of its tracks the manager may read and that have
    /// a face fit to enrol, those that agree with each other (<see cref="FaceAgreement"/>) at the global match threshold plus
    /// the module's high margin setting, and, adding to someone, each at least its camera's match threshold to one of <paramref name="person"/>'s
    /// samples, the most alike the anchor, at most
    /// <see cref="SamplesFromGroup"/>. <see cref="GroupEnrolment.Usable"/> is how many tracks had a face fit to enrol at all.
    /// </summary>
    public GroupEnrolment Enrolment(UnknownGroup group, FaceGallery gallery, Func<string, bool> mayRead, IReadOnlyList<FaceSample>? person = null,
        IReadOnlySet<string>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(mayRead);
        AgreeingCandidate[] all = [.. TracksByBestFace(group)
            .Where(mayRead)
            .Select(gallery.Enrolable)
            .OfType<AgreeingCandidate>()];
        AgreeingCandidate[] usable = [.. all.Where(face => skip?.Contains(face.Track) != true)];
        Domain.Settings.EffectiveSettings global = settings.ResolveGlobal().Settings;
        GalleryFace[] theirs = [.. (person ?? []).Select(sample => new GalleryFace(sample.IdentityId, sample.Model, sample.ModelVersion, sample.Vector))];
        Agreement agreed = FaceAgreement.Agree(usable, global.FaceMatchThreshold + global.FaceHighMargin, SamplesFromGroup, theirs, global.FaceMatchThreshold);
        return new GroupEnrolment(agreed.Tracks, agreed.LeftOut, usable.Length, all.Length - usable.Length, agreed.Incomparable);
    }

    /// <summary>
    /// Whom <paramref name="group"/> looks like (a junk group said "Looks like" someone, and both adds Identify then
    /// offered were refused): of the people it links to (<see cref="UnknownGroup.LinkedPeople"/>, the most recent first), the first one
    /// <paramref name="shown"/> to the manager, not split off from it, to whom adding the group would add a face by the add's own rule
    /// (<see cref="Enrolment"/> against their samples). So the group's "Looks like", the question asked before naming it and the add it
    /// offers all agree with what the add does. Null when none.
    /// </summary>
    public string? LooksLike(UnknownGroup group, FaceGallery gallery, Func<string, bool> mayRead, Func<string, bool> shown)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(mayRead);
        ArgumentNullException.ThrowIfNull(shown);
        foreach (string person in group.LinkedPeople)
        {
            if (group.SplitFrom.Contains(person) || !shown(person))
            {
                continue;
            }

            if (AddTo(group, gallery, mayRead, person).Tracks.Count > 0)
            {
                return person;
            }
        }

        return null;
    }

    /// <summary>
    /// What adding <paramref name="group"/> to <paramref name="identityId"/> would enrol, by the add's rule: the person's own sample tracks
    /// left aside (<see cref="GroupEnrolment.Theirs"/>).
    /// </summary>
    public GroupEnrolment AddTo(UnknownGroup group, FaceGallery gallery, Func<string, bool> mayRead, string identityId)
    {
        ArgumentNullException.ThrowIfNull(identityId);
        IReadOnlyList<FaceSample> theirs = samples?.Samples(identityId) ?? [];
        HashSet<string> sources = [.. theirs.Select(sample => sample.SourceObjectId).OfType<string>()];
        return Enrolment(group, gallery, NotSaidOtherwise(mayRead, identityId), theirs, sources);
    }

    /// <summary>
    /// The tracks that may be given to <paramref name="identityId"/>: those <paramref name="mayRead"/> allows that were never said not to be
    /// them (Not &lt;name&gt;), so a group's Identify never gives such a track to that person.
    /// </summary>
    public Func<string, bool> NotSaidOtherwise(Func<string, bool> mayRead, string identityId)
    {
        ArgumentNullException.ThrowIfNull(mayRead);
        ArgumentNullException.ThrowIfNull(identityId);
        IReadOnlySet<string> not = store.NotTracks(identityId);
        return not.Count == 0 ? mayRead : track => !not.Contains(track) && mayRead(track);
    }
}

/// <summary>
/// Naming a group of unknown faces is done once. One naming runs at a time, and the same request for the group just named
/// answers with the same result for <see cref="Remembered"/>: a fast path for a double submit, whose second request finds the group gone. What holds across a
/// restart is read from the data, not kept here: a group linked to a person's named or enrolled tracks is that person
/// (<see cref="UnknownGroup.NamedAs"/>).
/// </summary>
public sealed class FaceGroupNaming : IDisposable
{
    /// <summary>How long the group just named answers with its person.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromMinutes(10);

    private const int MostRemembered = 256;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Dictionary<string, (string IdentityId, bool Created, DateTimeOffset At, int Enrolled, int LeftOut)> _named = new(StringComparer.Ordinal);

    public void Dispose() => _one.Dispose();

    /// <summary>Runs <paramref name="work"/> alone.</summary>
    public async Task<T> AloneAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await _one.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return work();
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The person the same request just named (whether it made them, and a group's counts), while remembered.</summary>
    public (string IdentityId, bool Created, int Enrolled, int LeftOut)? NamedAs(string requestKey, DateTimeOffset now) =>
        _named.TryGetValue(requestKey, out (string IdentityId, bool Created, DateTimeOffset At, int Enrolled, int LeftOut) held) && now - held.At < Remembered
            ? (held.IdentityId, held.Created, held.Enrolled, held.LeftOut)
            : null;

    /// <summary>Remembers what a request naming a group did.</summary>
    public void Remember(string requestKey, string identityId, bool created, DateTimeOffset now, int enrolled = 0, int leftOut = 0)
    {
        foreach (string old in _named.Where(each => now - each.Value.At >= Remembered).Select(each => each.Key).ToList())
        {
            _named.Remove(old);
        }

        if (_named.Count >= MostRemembered)
        {
            _named.Remove(_named.MinBy(each => each.Value.At).Key);
        }

        _named[requestKey] = (identityId, created, now, enrolled, leftOut);
    }

    /// <summary>
    /// The audit words of a group added to the person it was linked to. The person is <see cref="Audit.AuditTargets.Placeholder"/>, named
    /// when the row is read (the row's target refers to them).
    /// </summary>
    public static string AddedWords(string user, string module, int samples, int leftOut = 0) =>
        string.Create(CultureInfo.InvariantCulture, $"{user} added a group of unknown faces to {Audit.AuditTargets.Placeholder} of {module}, {samples} of its faces{LeftOutWords(leftOut)}.");

    /// <summary>The audit words of a naming; the person as in <see cref="AddedWords"/>.</summary>
    public static string AuditWords(string user, string module, int samples, int leftOut = 0) =>
        string.Create(CultureInfo.InvariantCulture, $"{user} named a group of unknown faces {Audit.AuditTargets.Placeholder} of {module}, from {samples} of its faces{LeftOutWords(leftOut)}.");

    private static string LeftOutWords(int leftOut) => leftOut == 0 ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"; {leftOut} that did not look alike were left unknown");
}
